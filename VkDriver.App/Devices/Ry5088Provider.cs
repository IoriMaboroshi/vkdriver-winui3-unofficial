using System.Buffers.Binary;
using VkDriver.App.Services;
using VkDriver.Core.Devices;
using VkDriver.Core.Hid;
using VkDriver.Core.Protocols;

namespace VkDriver.App.Devices;

/// <summary>
/// MAG75 Max configuration through the verified RY5088 9-byte protocol.
/// Reads and writes are serialized because the 2.4G receiver exposes one
/// shared mailbox for keyboard configuration.
/// </summary>
public sealed class Ry5088Provider :
    IDeviceProvider,
    IDeviceSummaryProvider,
    IMagneticKeyboard,
    IKeyboardProvider
{
    private const int MaxMacroSlots = 50;
    private static readonly byte[] DisabledBinding = [0, 0, 0, 0];

    private readonly HidSharpTransport _transport;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly List<Macro> _macros;
    private DeviceState? _state;
    private int _usbVersion;
    private int _rfVersion;
    private int _travelScale = 10;
    private string? _magneticReadWarning;
    private CancellationTokenSource? _magneticTestCts;
    private Task? _magneticTestTask;

    public Ry5088Provider(DeviceModel model, HidSharpTransport transport)
    {
        Model = model;
        _transport = transport;
        IsConnected = true;
        _macros = DevicePreferencesStore.Get(model.Id).Macros.ToList();
    }

    public DeviceModel Model { get; }
    public bool IsConnected { get; private set; }
    public DeviceState? CachedState => _state;
    public event EventHandler<DeviceState>? StateChanged;
    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<MagneticTestReading>? MagneticTestReading;

    public bool RapidTrigger => _state?.MagneticKeys.Any(key => key.RapidTrigger) == true;
    public int DeadZone => (int)Math.Round((_state?.MagneticKeys.FirstOrDefault()?.BottomDeadZoneMm ?? 0.3) * 100);

    public IReadOnlyList<KeyTravel> Travel =>
        (_state?.MagneticKeys ?? [])
        .Select(key => new KeyTravel(key.KeyId, key.DisplayName, key.PressMm, key.ReleaseMm))
        .ToList();

    public async Task<DeviceState> ReadStateAsync(CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            DeviceState state;
            try
            {
                state = await Task.Run(() => ReadStateCore(ct), ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                state = (_state ?? BuildFallbackState()) with { ReadError = ex.Message };
                LogRead($"error {ex}");
            }
            Publish(state);
            return state;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<DeviceState> ReadSummaryAsync(CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            var state = await Task.Run(ReadSummaryCore, ct);
            Publish(state);
            return state;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<LightState> ReadLightStateAsync(CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            var light = await Task.Run(
                () => DecodeLight(
                    QueryValidated(
                        Ry5088Protocol.ReadLight(),
                        Ry5088Protocol.Command.GetLight)),
                ct);
            if (_state != null)
            {
                var next = _state with { Light = light, ReadError = null };
                Publish(next);
            }
            return light;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private DeviceState ReadSummaryCore()
    {
        var state = _state ?? BuildFallbackState();
        if (_transport.Connection == ConnectionKind.Wireless24G)
        {
            var dongle = ReadDongleStatusCore();
            state = state with
            {
                Connection = ConnectionKind.Wireless24G,
                Battery = dongle.Keyboard.Battery,
                IsSleeping = !dongle.Keyboard.Online,
            };
            if (!dongle.Keyboard.Online)
                return state;
        }

        var profile = SafeQuery(Ry5088Protocol.ReadProfile(), Ry5088Protocol.Command.GetProfile);
        var report = SafeQuery(Ry5088Protocol.ReadReportRate(), Ry5088Protocol.Command.GetReportRate);
        var light = SafeQuery(Ry5088Protocol.ReadLight(), Ry5088Protocol.Command.GetLight);
        return state with
        {
            ReportRate = report.Length > 2
                ? Ry5088Protocol.DecodeReportRate(report[2])
                : state.ReportRate,
            Light = light.Length > 0 ? DecodeLight(light) : state.Light,
            Keyboard = profile.Length > 1
                ? state.Keyboard with { CurrentLayer = Math.Clamp((int)profile[1], 0, 3) }
                : state.Keyboard,
            IsSleeping = false,
            ReadError = null,
        };
    }

    public async Task SelectLayerAsync(int layer, CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (layer is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(layer));

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                WriteOnly(Ry5088Protocol.WriteProfile(layer));
                var reply = QueryValidated(Ry5088Protocol.ReadProfile(), Ry5088Protocol.Command.GetProfile);
                if (reply[1] != layer)
                    throw new IOException($"板载层写入后回读为 {reply[1] + 1}，预期 {layer + 1}。");
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        await ReadStateAsync(ct);
    }

    public Task SetKeyBindingAsync(string keyId, string function, CancellationToken ct = default)
    {
        var layer = _state?.Keyboard.CurrentLayer ?? 0;
        return ApplyKeyBindingAsync(keyId, function, layer, false, "win", ct);
    }

    public async Task ApplyKeyBindingAsync(
        string keyId,
        string function,
        int layer = 0,
        bool fnLayer = false,
        string system = "win",
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (!Ry5088KeyCodec.TryGetKey(keyId, out var key))
            throw new NotSupportedException($"MAG75 Max 上不存在可写入键位 {keyId}。");
        if (key.IsKnob && false)
            throw new InvalidOperationException();
        if (string.Equals(key.DefaultFunction, "Fn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Fn 键由固件锁定，不能改写。");
        if (!Ry5088KeyCodec.TryEncodeFunction(function, out var matrix))
            throw new InvalidOperationException($"无法编码按键功能“{function}”。组合键最多支持 {Ry5088KeyCodec.MaxComboKeys} 个按键。");

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                if (fnLayer)
                {
                    var systemCode = ToSystemCode(system);
                    WriteOnly(Ry5088Protocol.WriteFnMatrixSimple(systemCode, layer, key.Slot, matrix));
                    var fnCurrent = ReadFnMatrix(layer, systemCode);
                    AssertMatrix(fnCurrent, key.Slot, matrix, $"{key.DisplayName} 的 Fn 绑定");
                    return;
                }

                WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(layer, key.Slot, 0, matrix));

                // A normal binding replaces residual DKS/MT/TGL outputs.
                for (var subProfile = 1; subProfile < 4; subProfile++)
                    WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(layer, key.Slot, subProfile, DisabledBinding));

                var current = ReadKeyMatrix(layer, 0);
                AssertMatrix(current, key.Slot, matrix, $"{key.DisplayName} 的按键绑定");

                if (function is not (Ry5088KeyCodec.Dks or Ry5088KeyCodec.Mt or Ry5088KeyCodec.TglHold or Ry5088KeyCodec.TglToggle))
                {
                    var modes = ReadMultiMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
                    if (key.Slot < modes.Length)
                    {
                        var fire = (modes[key.Slot] & 0x80) != 0;
                        var normalMode = (byte)(fire ? 0x80 : 0);
                        if (modes[key.Slot] != normalMode)
                            WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                                Ry5088Protocol.MagneticOperation.Mode,
                                key.Slot,
                                true,
                                [normalMode]));
                    }
                }
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        await ReadStateAsync(ct);
    }

    public async Task<DeviceState> ApplyKeyBindingsAsync(
        IReadOnlyList<KeyBindingWrite> bindings,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (bindings.Count == 0) return _state ?? await ReadStateAsync(ct);

        var prepared = new List<(KeyBindingWrite Binding, Ry5088KeyDefinition Key, byte[] Matrix)>();
        foreach (var binding in bindings)
        {
            if (!Ry5088KeyCodec.TryGetKey(binding.KeyId, out var key))
                throw new NotSupportedException($"MAG75 Max 上不存在可写入键位 {binding.KeyId}。");
            if (string.Equals(key.DefaultFunction, "Fn", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fn 键由固件锁定，不能改写。");
            if (!Ry5088KeyCodec.TryEncodeFunction(binding.Function, out var matrix))
                throw new InvalidOperationException($"无法编码按键功能“{binding.Function}”。");
            prepared.Add((binding, key, matrix));
        }

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var modes = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
                for (var index = 0; index < prepared.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var item = prepared[index];
                    if (item.Binding.FnLayer)
                    {
                        WriteOnly(Ry5088Protocol.WriteFnMatrixSimple(
                            ToSystemCode(item.Binding.System),
                            item.Binding.Layer,
                            item.Key.Slot,
                            item.Matrix));
                    }
                    else
                    {
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(
                            item.Binding.Layer,
                            item.Key.Slot,
                            0,
                            item.Matrix));
                        for (var subProfile = 1; subProfile < 4; subProfile++)
                        {
                            WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(
                                item.Binding.Layer,
                                item.Key.Slot,
                                subProfile,
                                DisabledBinding));
                        }

                        if (item.Binding.Function is not (
                                Ry5088KeyCodec.Dks or
                                Ry5088KeyCodec.Mt or
                                Ry5088KeyCodec.TglHold or
                                Ry5088KeyCodec.TglToggle) &&
                            item.Key.Slot < modes.Length)
                        {
                            var normalizedMode = (byte)(modes[item.Key.Slot] & 0x80);
                            if (modes[item.Key.Slot] != normalizedMode)
                            {
                                WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                                    Ry5088Protocol.MagneticOperation.Mode,
                                    item.Key.Slot,
                                    true,
                                    [normalizedMode]));
                            }
                        }
                    }

                    progress?.Report(index + 1);
                }
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        return await ReadStateAsync(ct);
    }

    public async Task ResetKeyBindingAsync(
        string keyId,
        int layer = 0,
        bool fnLayer = false,
        string system = "win",
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (!Ry5088KeyCodec.TryGetKey(keyId, out var key))
            throw new NotSupportedException($"MAG75 Max 上不存在键位 {keyId}。");

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                if (fnLayer)
                {
                    var matrix = Ry5088KeyCodec.GetDefaultFnMatrix(key.Slot)
                        ?? throw new InvalidOperationException("该 Fn 键位没有可恢复的默认功能。");
                    var systemCode = ToSystemCode(system);
                    WriteOnly(Ry5088Protocol.WriteFnMatrixSimple(systemCode, layer, key.Slot, matrix));
                    AssertMatrix(ReadFnMatrix(layer, systemCode), key.Slot, matrix, $"{key.DisplayName} 的 Fn 默认值");
                    return;
                }

                var defaultMatrix = Ry5088KeyCodec.GetDefaultMatrix(key.Slot)
                    ?? throw new InvalidOperationException("该键位没有可恢复的默认功能。");

                var modes = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
                var slots = new List<int> { key.Slot };
                if (key.Slot < modes.Length && (modes[key.Slot] & 0x7F) == 7)
                {
                    var snapTargets = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.SnapTarget, 2);
                    if (key.Slot < snapTargets.Length &&
                        Ry5088KeyCodec.TryGetKeyBySlot(snapTargets[key.Slot], out var paired) &&
                        paired.Slot != key.Slot)
                    {
                        slots.Add(paired.Slot);
                    }
                }

                foreach (var slot in slots.Distinct())
                {
                    ResetMagneticSlot(slot, modes);
                }

                void ResetMagneticSlot(int slot, byte[] currentModes)
                {
                    var matrix = slot == key.Slot
                        ? defaultMatrix
                        : Ry5088KeyCodec.GetDefaultMatrix(slot) ?? DisabledBinding;
                    for (var subProfile = 0; subProfile < 4; subProfile++)
                    {
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(
                            layer,
                            slot,
                            subProfile,
                            subProfile == 0 ? matrix : DisabledBinding));
                    }

                    var currentMode = slot < currentModes.Length
                        ? currentModes[slot]
                        : (byte)(_state?.MagneticKeys.FirstOrDefault(item =>
                            Ry5088KeyCodec.TryGetKey(item.KeyId, out var itemKey) && itemKey.Slot == slot)?.RapidTrigger == true
                            ? 0x80
                            : 0);
                    var normalMode = (byte)(currentMode & 0x80);
                    WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                        Ry5088Protocol.MagneticOperation.Mode,
                        slot,
                        true,
                        [normalMode]));
                }
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

    }

    public async Task SetMagneticKeysAsync(
        IReadOnlyCollection<string> keyIds,
        MagneticKeyPatch patch,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (keyIds.Count == 0)
            throw new InvalidOperationException("没有选择要设置的按键。");

        DeviceState nextState;
        await _ioGate.WaitAsync(ct);
        try
        {
            var baseState = _state ?? BuildFallbackState();
            var updates = new Dictionary<string, MagneticKeyState>(StringComparer.Ordinal);
            await Task.Run(() =>
            {
                // Writing must not depend on canRead. The receiver reports
                // canRead=false while idle, but canSend=true is sufficient for
                // a manual save. Fall back to normal mode when the mode table
                // is temporarily unavailable.
                var modes = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
                foreach (var keyId in keyIds.Distinct(StringComparer.Ordinal))
                {
                    if (!Ry5088KeyCodec.TryGetKey(keyId, out var key))
                        continue;
                    var current = baseState.MagneticKeys.FirstOrDefault(item => item.KeyId == keyId);
                    var merged = Merge(current, key, patch);
                    WriteMagneticKey(key, merged, modes.ElementAtOrDefault(key.Slot), patch);
                    updates[keyId] = merged;
                }
                Thread.Sleep(500);
            }, ct);
            nextState = baseState with
            {
                MagneticKeys = baseState.MagneticKeys
                    .Select(key => updates.TryGetValue(key.KeyId, out var updated) ? updated : key)
                    .ToList(),
            };
        }
        finally
        {
            _ioGate.Release();
        }

        Publish(nextState);
    }

    public async Task SetMagneticConfigurationAsync(
        IReadOnlyCollection<MagneticKeyState> keys,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (keys.Count == 0)
            throw new InvalidOperationException("没有可保存的磁轴配置。");

        DeviceState nextState;
        await _ioGate.WaitAsync(ct);
        try
        {
            var baseState = _state ?? BuildFallbackState();
            var updates = keys
                .GroupBy(key => key.KeyId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
            nextState = baseState with
            {
                MagneticKeys = baseState.MagneticKeys
                    .Select(key => updates.TryGetValue(key.KeyId, out var updated)
                        ? updated with { DisplayName = key.DisplayName }
                        : key)
                    .ToList(),
            };

            await Task.Run(() => WriteMagneticConfiguration(nextState.MagneticKeys), ct);
        }
        finally
        {
            _ioGate.Release();
        }

        Publish(nextState);
    }

    private void WriteMagneticConfiguration(IReadOnlyList<MagneticKeyState> keys)
    {
        var states = keys.ToDictionary(key => key.KeyId, StringComparer.Ordinal);
        var modes = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
        var modeData = new byte[128];
        var travelData = new ushort[128];
        var liftData = new ushort[128];
        var bottomDeadData = new ushort[128];
        var rapidPressData = new ushort[128];
        var rapidReleaseData = new ushort[128];
        var topDeadData = new ushort[128];
        var axleData = new byte[128];

        foreach (var definition in Ry5088KeyCodec.Keys.Where(key => !key.IsKnob))
        {
            if (!states.TryGetValue(definition.KeyId, out var state)) continue;
            var currentMode = definition.Slot < modes.Length ? modes[definition.Slot] : (byte)0;
            var option = currentMode & 0x7F;
            var preserved = option is 2 or 3 or 4 or 5 or 7 ? option : (byte)0;
            modeData[definition.Slot] = (byte)(preserved | (state.RapidTrigger ? 0x80 : 0));
            travelData[definition.Slot] = ScaleMm(state.PressMm);
            liftData[definition.Slot] = ScaleMm(state.ReleaseMm);
            bottomDeadData[definition.Slot] = ScaleMm(state.BottomDeadZoneMm);
            rapidPressData[definition.Slot] = state.RapidTrigger ? ScaleMm(state.RapidPressMm) : (ushort)0;
            rapidReleaseData[definition.Slot] = state.RapidTrigger ? ScaleMm(state.RapidReleaseMm) : (ushort)0;
            topDeadData[definition.Slot] = ScaleMm(state.TopDeadZoneMm);
            axleData[definition.Slot] = EncodeAxleType(state.AxleType);
        }

        WriteTable(Ry5088Protocol.MagneticOperation.Mode, modeData);
        WriteTable(Ry5088Protocol.MagneticOperation.Travel, ToLittleEndian(travelData));
        WriteTable(Ry5088Protocol.MagneticOperation.LiftTravel, ToLittleEndian(liftData));
        WriteTable(Ry5088Protocol.MagneticOperation.BottomDeadZone, ToLittleEndian(bottomDeadData));
        WriteTable(Ry5088Protocol.MagneticOperation.RapidPressTravel, ToLittleEndian(rapidPressData));
        WriteTable(Ry5088Protocol.MagneticOperation.RapidReleaseTravel, ToLittleEndian(rapidReleaseData));
        if ((_rfVersion != 0 ? _rfVersion : _usbVersion) >= 1024)
            WriteTable(Ry5088Protocol.MagneticOperation.TopDeadZone, ToLittleEndian(topDeadData));
        WriteTable(Ry5088Protocol.MagneticOperation.AxleType, axleData);
        Thread.Sleep(500);

        ushort ScaleMm(double mm) =>
            (ushort)Math.Clamp((int)Math.Round(mm * _travelScale), 0, ushort.MaxValue);

        void WriteTable(byte operation, ReadOnlySpan<byte> data)
        {
            var chunkCount = Math.Max(1, (data.Length + Ry5088Protocol.DataBlockLength - 1) /
                                          Ry5088Protocol.DataBlockLength);
            for (var block = 0; block < chunkCount; block++)
            {
                var offset = block * Ry5088Protocol.DataBlockLength;
                var length = Math.Min(Ry5088Protocol.DataBlockLength, data.Length - offset);
                var frame = Ry5088Protocol.WriteMultiMagneticBlock(
                    operation,
                    block,
                    block == chunkCount - 1,
                    data.Slice(offset, Math.Max(0, length)));
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        WriteOnly(frame);
                        break;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        Thread.Sleep(250);
                    }
                }
            }
        }
    }

    private static byte[] ToLittleEndian(IReadOnlyList<ushort> values)
    {
        var data = new byte[values.Count * 2];
        for (var index = 0; index < values.Count; index++)
        {
            data[index * 2] = (byte)(values[index] & 0xFF);
            data[index * 2 + 1] = (byte)(values[index] >> 8);
        }
        return data;
    }

    public Task SetTravelAsync(string keyId, double pressMm, double releaseMm, CancellationToken ct = default) =>
        SetMagneticKeysAsync([keyId], new MagneticKeyPatch(PressMm: pressMm, ReleaseMm: releaseMm), ct);

    public Task SetRapidTriggerAsync(bool enabled, CancellationToken ct = default)
    {
        var selected = (_state?.MagneticKeys ?? []).Select(item => item.KeyId).ToList();
        return selected.Count == 0
            ? Task.CompletedTask
            : SetMagneticKeysAsync(selected, new MagneticKeyPatch(RapidTrigger: enabled), ct);
    }

    public Task SetDeadZoneAsync(double mm, CancellationToken ct = default)
    {
        var selected = (_state?.MagneticKeys ?? []).Select(item => item.KeyId).ToList();
        return selected.Count == 0
            ? Task.CompletedTask
            : SetMagneticKeysAsync(selected, new MagneticKeyPatch(BottomDeadZoneMm: mm), ct);
    }

    public async Task SetAxleTypeAsync(
        IReadOnlyCollection<string> keyIds,
        string axleType,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        var value = EncodeAxleType(axleType);
        DeviceState nextState;
        await _ioGate.WaitAsync(ct);
        try
        {
            var baseState = _state ?? BuildFallbackState();
            await Task.Run(() =>
            {
                foreach (var keyId in keyIds)
                {
                    if (!Ry5088KeyCodec.TryGetKey(keyId, out var key)) continue;
                    WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                        Ry5088Protocol.MagneticOperation.AxleType,
                        key.Slot,
                        true,
                        [value]));
                }
                Thread.Sleep(500);
            }, ct);
            nextState = baseState with
            {
                MagneticKeys = baseState.MagneticKeys
                    .Select(key => keyIds.Contains(key.KeyId, StringComparer.Ordinal)
                        ? key with { AxleType = axleType }
                        : key)
                    .ToList(),
            };
        }
        finally
        {
            _ioGate.Release();
        }

        Publish(nextState);
    }

    public async Task SetKeyboardOptionsAsync(
        bool? antiMistouch = null,
        int? rtStabPercent = null,
        bool? wasdSwap = null,
        bool? lockWin = null,
        string? system = null,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        DeviceState nextState;
        await _ioGate.WaitAsync(ct);
        try
        {
            var baseState = _state ?? BuildFallbackState();
            await Task.Run(() =>
            {
                var current = Ry5088Protocol.DecodeKeyboardOptions(
                    QueryValidated(Ry5088Protocol.ReadKeyboardOptions(), Ry5088Protocol.Command.GetKeyboardOptions));
                var next = current with
                {
                    AntiMistouch = antiMistouch ?? current.AntiMistouch,
                    RtStabPercent = Math.Clamp(rtStabPercent ?? current.RtStabPercent, 0, 100),
                    WasdSwap = wasdSwap ?? current.WasdSwap,
                    LockWin = lockWin ?? current.LockWin,
                    System = system == null ? current.System : ToSystem(system),
                };
                WriteOnly(Ry5088Protocol.WriteKeyboardOptions(next));
                Thread.Sleep(180);
                var readback = Ry5088Protocol.DecodeKeyboardOptions(
                    QueryValidated(Ry5088Protocol.ReadKeyboardOptions(), Ry5088Protocol.Command.GetKeyboardOptions));
                if (readback != next)
                    throw new IOException("键盘选项写入后回读不一致。");
            }, ct);

            nextState = baseState with
            {
                Keyboard = baseState.Keyboard with
                {
                    AntiMistouch = antiMistouch ?? baseState.Keyboard.AntiMistouch,
                    RtStabPercent = Math.Clamp(rtStabPercent ?? baseState.Keyboard.RtStabPercent, 0, 100),
                    WasdSwap = wasdSwap ?? baseState.Keyboard.WasdSwap,
                    LockWin = lockWin ?? baseState.Keyboard.LockWin,
                    System = system ?? baseState.Keyboard.System,
                },
            };
        }
        finally
        {
            _ioGate.Release();
        }

        Publish(nextState);
    }

    public async Task SetSleepTimeAsync(
        int? minutes24G,
        int? minutesBluetooth,
        int? deepMinutes24G = null,
        int? deepMinutesBluetooth = null,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var current = Ry5088Protocol.DecodeSleepTime(
                    QueryValidated(Ry5088Protocol.ReadSleepTime(), Ry5088Protocol.Command.GetSleepTime));
                var next = current with
                {
                    WirelessMinutes = Math.Clamp(minutes24G ?? current.WirelessMinutes, 0, 3600),
                    BluetoothMinutes = Math.Clamp(minutesBluetooth ?? current.BluetoothMinutes, 0, 3600),
                    DeepWirelessMinutes = Math.Clamp(deepMinutes24G ?? current.DeepWirelessMinutes, 0, 3600),
                    DeepBluetoothMinutes = Math.Clamp(deepMinutesBluetooth ?? current.DeepBluetoothMinutes, 0, 3600),
                };
                WriteOnly(Ry5088Protocol.WriteSleepTime(next));
                var readback = Ry5088Protocol.DecodeSleepTime(
                    QueryValidated(Ry5088Protocol.ReadSleepTime(), Ry5088Protocol.Command.GetSleepTime));
                if (readback != next)
                    throw new IOException("休眠时间写入后回读不一致。");
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        await ReadStateAsync(ct);
    }

    public async Task SetDebounceAsync(int debounce, CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var value = Math.Clamp(debounce, 1, 10);
                WriteOnly(Ry5088Protocol.WriteDebounce(value));
                var reply = QueryValidated(Ry5088Protocol.ReadDebounce(), Ry5088Protocol.Command.GetDebounce);
                if (reply[1] != value)
                    throw new IOException($"消抖写入后回读为 {reply[1]}，预期 {value}。");
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        await ReadStateAsync(ct);
    }

    public async Task SetReportRateAsync(int rateHz, CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                WriteOnly(Ry5088Protocol.WriteReportRate(rateHz));
                var reply = QueryValidated(Ry5088Protocol.ReadReportRate(), Ry5088Protocol.Command.GetReportRate);
                var actual = Ry5088Protocol.DecodeReportRate(reply[2]);
                if (actual != rateHz)
                    throw new IOException($"回报率写入后回读为 {actual} Hz，预期 {rateHz} Hz。");
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        await ReadStateAsync(ct);
    }

    public async Task SetMouseTuningAsync(MouseTuning tuning, CancellationToken ct = default)
    {
        EnsureKeyboard();
        var currentDebounce = _state?.Keyboard.Debounce ?? 0;
        if (tuning.Debounce != currentDebounce)
            await SetDebounceAsync(tuning.Debounce, ct);
    }

    public async Task SetLightAsync(LightState state, CancellationToken ct = default)
    {
        EnsureKeyboard();
        DeviceState nextState;
        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var setting = EncodeLight(state);
                WriteOnly(Ry5088Protocol.WriteLight(setting));
                Thread.Sleep(120);
            }, ct);
            nextState = (_state ?? BuildFallbackState()) with { Light = state };
        }
        finally
        {
            _ioGate.Release();
        }

        Publish(nextState);
    }

    public async Task SetPerKeyLightAsync(
        int layer,
        IReadOnlyDictionary<string, (byte R, byte G, byte B)> colors,
        int brightnessPercent,
        int speed,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (layer is < 0 or > 4)
            throw new ArgumentOutOfRangeException(nameof(layer));

        DeviceState nextState;
        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var rgb = new byte[128 * 3];
                foreach (var (keyId, color) in colors)
                {
                    if (!Ry5088KeyCodec.TryGetKey(keyId, out var key)) continue;
                    var offset = key.Slot * 3;
                    if (offset + 2 >= rgb.Length) continue;
                    rgb[offset] = color.R;
                    rgb[offset + 1] = color.G;
                    rgb[offset + 2] = color.B;
                }

                foreach (var frame in Ry5088Protocol.WriteLightPicture(layer, rgb))
                    WriteOnly(frame);

                Thread.Sleep(350);
                WriteOnly(Ry5088Protocol.WriteLight(new Ry5088LightSetting(
                    EffectIndex: 13,
                    Speed: Math.Clamp(speed, 0, 4),
                    Brightness: BrightnessPercentToLevel(brightnessPercent),
                    Option: Math.Clamp(layer, 0, 15),
                    Style: 0,
                    Red: 0,
                    Green: 200,
                    Blue: 200)));
            }, ct);

            nextState = (_state ?? BuildFallbackState()) with
            {
                Light = new LightState(
                    "自定义",
                    (0, 200, 200),
                    Math.Clamp(brightnessPercent, 0, 100),
                    Math.Clamp(speed, 0, 4)),
            };
        }
        finally
        {
            _ioGate.Release();
        }

        Publish(nextState);
    }

    public async Task<IReadOnlyDictionary<string, (byte R, byte G, byte B)>> ReadPerKeyLightAsync(
        int layer,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            var data = await Task.Run(() => ReadPerKeyLightCore(layer), ct);
            var result = new Dictionary<string, (byte R, byte G, byte B)>(StringComparer.Ordinal);
            foreach (var key in Ry5088KeyCodec.Keys)
            {
                var offset = key.Slot * 3;
                if (offset + 2 >= data.Length) continue;
                result[key.KeyId] = (data[offset], data[offset + 1], data[offset + 2]);
            }
            return result;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task SetAdvancedKeyAsync(
        AdvancedKeyDefinition definition,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (!Ry5088KeyCodec.TryGetKey(definition.KeyId, out var key))
            throw new NotSupportedException($"MAG75 Max 上不存在可写入键位 {definition.KeyId}。");
        if (definition.Mode != AdvancedKeyMode.Snap && definition.Targets.Count == 0)
            throw new InvalidOperationException("高级键至少需要一个目标功能。");

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                if (definition.Mode == AdvancedKeyMode.Mt && definition.Targets.Count < 2)
                    throw new InvalidOperationException("MT 需要同时设置单击与按住目标。");
                if (definition.Mode == AdvancedKeyMode.Snap &&
                    (string.IsNullOrWhiteSpace(definition.SecondKeyId) ||
                     !Ry5088KeyCodec.TryGetKey(definition.SecondKeyId, out _)))
                {
                    throw new InvalidOperationException("SnapKey 需要第二个有效键位。");
                }

                var matrices = definition.Targets
                    .Take(4)
                    .Select(target => Ry5088KeyCodec.TryEncodeFunction(target, out var matrix)
                        ? matrix
                        : throw new InvalidOperationException($"无法编码高级键目标“{target}”。"))
                    .ToList();
                while (matrices.Count < 4) matrices.Add(DisabledBinding.ToArray());

                var cachedFire = TryGetCachedFire(key.Slot);
                var currentModes = cachedFire.HasValue && definition.Mode != AdvancedKeyMode.Snap
                    ? []
                    : TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
                var fire = cachedFire ?? IsFire(key.Slot, currentModes);

                byte mode;
                switch (definition.Mode)
                {
                    case AdvancedKeyMode.Dks:
                        mode = 2;
                        for (var index = 0; index < 4; index++)
                            WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, index, matrices[index]));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.Mode,
                            key.Slot,
                            false,
                            [(byte)(mode | (fire ? 0x80 : 0))]));
                        var dynamicTravel = (ushort)Math.Clamp(
                            (int)Math.Round(definition.DynamicTravelMm * _travelScale),
                            0,
                            ushort.MaxValue);
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.DynamicTravel,
                            key.Slot,
                            false,
                            [(byte)(dynamicTravel & 0xFF), (byte)(dynamicTravel >> 8)]));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.DksStage,
                            key.Slot,
                            true,
                            NormalizeDksTriggerModes(definition.DksTriggerModes)));
                        break;
                    case AdvancedKeyMode.Mt:
                        mode = 3;
                        // RY5088 sub-profile 0 is the hold action and sub-profile 1 is the click action.
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 0, matrices[1]));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 1, matrices[0]));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 2, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 3, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.Mode,
                            key.Slot,
                            false,
                            [(byte)(mode | (fire ? 0x80 : 0))]));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.MtTime,
                            key.Slot,
                            true,
                            [(byte)Math.Clamp((definition.HoldMilliseconds + 5) / 10, 1, 255)]));
                        break;
                    case AdvancedKeyMode.TglHold:
                        mode = 4;
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 0, matrices[0]));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 1, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 2, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 3, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.Mode,
                            key.Slot,
                            true,
                            [(byte)(mode | (fire ? 0x80 : 0))]));
                        break;
                    case AdvancedKeyMode.TglToggle:
                        mode = 5;
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 0, matrices[0]));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 1, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 2, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteKeyMatrixSimple(definition.Layer, key.Slot, 3, DisabledBinding));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.Mode,
                            key.Slot,
                            true,
                            [(byte)(mode | (fire ? 0x80 : 0))]));
                        break;
                    case AdvancedKeyMode.Snap:
                        mode = 7;
                        Ry5088KeyCodec.TryGetKey(definition.SecondKeyId!, out var second);
                        var snapTargets = TryReadMagneticOneByte(
                            Ry5088Protocol.MagneticOperation.SnapTarget,
                            2);
                        var previousLinks = new HashSet<int>();
                        for (var slot = 0; slot < Math.Min(128, snapTargets.Length); slot++)
                        {
                            var target = snapTargets[slot];
                            if (target == key.Slot || target == second.Slot)
                                previousLinks.Add(slot);
                        }
                        foreach (var slot in new[] { key.Slot, second.Slot })
                        {
                            if (slot < snapTargets.Length &&
                                snapTargets[slot] is > 0 and < 128)
                                previousLinks.Add(snapTargets[slot]);
                        }
                        previousLinks.Remove(key.Slot);
                        previousLinks.Remove(second.Slot);
                        foreach (var slot in previousLinks)
                        {
                            var oldFire = IsFire(slot, currentModes);
                            WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                                Ry5088Protocol.MagneticOperation.Mode,
                                slot,
                                false,
                                [(byte)(oldFire ? 0x80 : 0)]));
                            WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                                Ry5088Protocol.MagneticOperation.SnapTarget,
                                slot,
                                false,
                                [0]));
                        }
                        var secondFire = TryGetCachedFire(second.Slot) ?? IsFire(second.Slot, currentModes);
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.Mode,
                            key.Slot,
                            false,
                            [(byte)(mode | (fire ? 0x80 : 0))]));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.Mode,
                            second.Slot,
                            false,
                            [(byte)(mode | (secondFire ? 0x80 : 0))]));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.SnapTarget,
                            key.Slot,
                            false,
                            [(byte)second.Slot]));
                        WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                            Ry5088Protocol.MagneticOperation.SnapTarget,
                            second.Slot,
                            true,
                            [(byte)key.Slot]));
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(definition.Mode));
                }

                bool IsFire(int slot, byte[] modes)
                {
                    if (slot < modes.Length) return (modes[slot] & 0x80) != 0;
                    return false;
                }

                bool? TryGetCachedFire(int slot)
                {
                    var magneticKey = _state?.MagneticKeys.FirstOrDefault(item =>
                        Ry5088KeyCodec.TryGetKey(item.KeyId, out var itemKey) && itemKey.Slot == slot);
                    return magneticKey?.RapidTrigger;
                }

            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

    }

    public async Task<IReadOnlyList<AdvancedKeyDefinition>> ReadAdvancedKeysAsync(
        int layer = 0,
        CancellationToken ct = default)
    {
        EnsureKeyboard();
        await _ioGate.WaitAsync(ct);
        try
        {
            return await Task.Run(() => ReadAdvancedKeysCore(layer), ct);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task CalibrateAsync(IProgress<int>? progress = null, CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (_transport.Connection == ConnectionKind.Wireless24G)
            throw new NotSupportedException("未检测到 MAG75 Max 的 USB 有线连接。请连接数据线并等待设备重新识别。");

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() => RunCalibration(progress, ct), ct);
        }
        finally
        {
            try { WriteOnly(Ry5088Protocol.CalibrationSampling(false)); } catch { }
            try { WriteOnly(Ry5088Protocol.CalibrationEnable(false)); } catch { }
            _ioGate.Release();
        }
        progress?.Report(100);
    }

    private void RunCalibration(IProgress<int>? progress, CancellationToken ct)
    {
        var keys = Ry5088KeyCodec.Keys.Where(key => !key.IsKnob).ToList();
        var completed = new HashSet<int>();
        var threshold = (_rfVersion != 0 ? _rfVersion : _usbVersion) >= 768 ? 300 : 1;

        progress?.Report(0);
        WriteOnly(Ry5088Protocol.CalibrationEnable(false));
        WriteOnly(Ry5088Protocol.CalibrationSampling(true));
        Thread.Sleep(2000);
        ct.ThrowIfCancellationRequested();
        WriteOnly(Ry5088Protocol.CalibrationSampling(false));
        WriteOnly(Ry5088Protocol.CalibrationEnable(true));

        var lastReported = -1;
        while (completed.Count < keys.Count)
        {
            ct.ThrowIfCancellationRequested();
            var values = ReadMultiMagneticTwoByte(
                Ry5088Protocol.MagneticOperation.CalibrationTravel,
                4,
                validate: false);

            foreach (var key in keys)
            {
                var offset = key.Slot * 2;
                if (offset + 1 >= values.Length) continue;
                if (BinaryPrimitives.ReadUInt16LittleEndian(values.AsSpan(offset, 2)) >= threshold)
                    completed.Add(key.Slot);
            }

            var percent = completed.Count * 100 / Math.Max(1, keys.Count);
            if (percent != lastReported)
            {
                lastReported = percent;
                progress?.Report(percent);
            }
            Thread.Sleep(100);
        }
    }

    public async Task SetMagneticTestReportingAsync(bool enabled, CancellationToken ct = default)
    {
        EnsureKeyboard();
        if (!enabled)
        {
            await _ioGate.WaitAsync(ct);
            try
            {
                await Task.Run(() => WriteOnly(Ry5088Protocol.SetMagneticReporting(false)), ct);
            }
            finally
            {
                _ioGate.Release();
            }
            await StopMagneticTestLoopAsync();
            LogMagnetic("stop");
            return;
        }

        if (!_transport.HasVendorInput)
            throw new InvalidOperationException("未找到 MAG75 Max 的磁轴实时输入通道。");

        LogMagnetic($"start vendor-input={_transport.VendorInputPath ?? "(unknown)"}");
        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() => WriteOnly(Ry5088Protocol.SetMagneticReporting(true)), ct);
        }
        finally
        {
            _ioGate.Release();
        }

        lock (_gateForMagneticTest)
        {
            if (_magneticTestTask is { IsCompleted: false }) return;
            _magneticTestCts?.Dispose();
            _magneticTestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _magneticTestTask = Task.Run(() => MagneticTestLoopAsync(_magneticTestCts.Token), CancellationToken.None);
        }
    }

    public void Calibrate()
    {
        _ = CalibrateAsync();
    }

    public Task SetScreenAsync(ScreenState state, CancellationToken ct = default) => Task.CompletedTask;
    public Task PushFrameAsync(byte[] rgba, int width, int height, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetDpiAsync(int index, int value, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetDpiColorAsync(int index, (byte R, byte G, byte B) color, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetCurrentDpiAsync(int index, CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<Macro>> GetMacrosAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Macro>>(_macros.OrderBy(macro => macro.Slot).ToList());

    public async Task SaveMacroAsync(Macro macro, CancellationToken ct = default)
    {
        EnsureKeyboard();
        var slot = macro.Slot >= 0
            ? macro.Slot
            : Enumerable.Range(0, MaxMacroSlots)
                .FirstOrDefault(candidate => _macros.All(item => item.Id != macro.Id && item.Slot != candidate), -1);
        if (slot < 0)
        {
            slot = Enumerable.Range(0, MaxMacroSlots)
                .FirstOrDefault(candidate => _macros.All(item => item.Slot != candidate), -1);
        }
        if (slot < 0)
            throw new InvalidOperationException($"设备宏槽位已满（最多 {MaxMacroSlots} 个）。");

        var stored = macro with { Slot = slot };
        var payload = RongYuanMacroCodec.Encode(stored);

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                foreach (var frame in Ry5088Protocol.WriteMacro(slot, payload))
                    WriteOnly(frame);

                var readback = ReadMacroPayload(slot);
                if (!readback.AsSpan(0, Math.Min(32, payload.Length))
                        .SequenceEqual(payload.AsSpan(0, Math.Min(32, payload.Length))))
                    throw new IOException("宏写入后回读校验失败。");
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        _macros.RemoveAll(item => item.Id == stored.Id);
        _macros.Add(stored);
        PersistMacros();
    }

    public async Task DeleteMacroAsync(string macroId, CancellationToken ct = default)
    {
        EnsureKeyboard();
        var macro = _macros.FirstOrDefault(item => item.Id == macroId);
        if (macro == null) return;

        await _ioGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var empty = new byte[RongYuanMacroCodec.PayloadLength];
                foreach (var frame in Ry5088Protocol.WriteMacro(macro.Slot, empty))
                    WriteOnly(frame);
            }, ct);
        }
        finally
        {
            _ioGate.Release();
        }

        _macros.Remove(macro);
        PersistMacros();
    }

    public Task DisconnectAsync()
    {
        try { _magneticTestCts?.Cancel(); } catch { }
        IsConnected = false;
        ConnectionChanged?.Invoke(this, false);
        _transport.Dispose();
        _ioGate.Dispose();
        return Task.CompletedTask;
    }

    private readonly object _gateForMagneticTest = new();

    private async Task MagneticTestLoopAsync(CancellationToken ct)
    {
        string? lastInputError = null;
        var travelLogCount = 0;
        var unparsedLogCount = 0;
        var travelReportCount = 0;
        while (!ct.IsCancellationRequested)
        {
            var report = await Task.Run(() => _transport.ReadVendorInput(250), ct);
            if (report.Length == 0) continue;

            var inputError = _transport.LastVendorInputError;
            if (!string.IsNullOrWhiteSpace(inputError) &&
                !string.Equals(inputError, lastInputError, StringComparison.Ordinal))
            {
                LogMagnetic($"input-error {inputError}");
                lastInputError = inputError;
            }

            if (!Ry5088Protocol.TryDecodeMagneticTravelReport(
                    report,
                    _travelScale,
                    out var travelMm,
                    out var keyIndex))
            {
                if (unparsedLogCount++ < 12)
                    LogMagnetic($"raw-unparsed {Convert.ToHexString(report)}");
                continue;
            }

            var reading = new MagneticTestReading(travelMm, keyIndex, report);
            travelReportCount++;
            if (travelLogCount++ < 12 || travelReportCount % 100 == 0)
                LogMagnetic($"raw-travel {Convert.ToHexString(report)} => {reading.TravelMm:0.00}mm key={reading.KeyIndex}");
            MagneticTestReading?.Invoke(this, reading);
        }
    }

    private async Task StopMagneticTestLoopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_gateForMagneticTest)
        {
            cts = _magneticTestCts;
            task = _magneticTestTask;
            _magneticTestCts = null;
            _magneticTestTask = null;
        }
        if (cts != null)
        {
            cts.Cancel();
            if (task != null)
            {
                try { await task; } catch (OperationCanceledException) { }
            }
            cts.Dispose();
        }
    }

    private DeviceState ReadStateCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fallback = BuildFallbackState();

        if (_transport.Connection == ConnectionKind.Wireless24G)
        {
            var status = default(Ry5088DongleStatus);
            for (var attempt = 0; attempt < 8; attempt++)
            {
                status = ReadDongleStatusCore();
                if (status.Keyboard.Online) break;
                Thread.Sleep(100);
            }
            fallback = fallback with
            {
                Battery = status.Keyboard.Battery,
                IsSleeping = !status.Keyboard.Online,
                Connection = ConnectionKind.Wireless24G,
            };
            if (!status.Keyboard.Online)
                return fallback;
        }

        byte[] idReply;
        try
        {
            idReply = QueryValidated(Ry5088Protocol.ReadDeviceId(), Ry5088Protocol.Command.GetUsbVersion);
        }
        catch
        {
            if (_transport.Connection == ConnectionKind.Wireless24G)
                return fallback with
                {
                    IsSleeping = true,
                    ReadError = "接收器未收到键盘的设备信息，请唤醒键盘后重试。",
                };
            throw;
        }

        var deviceId = Ry5088Protocol.DecodeDeviceId(idReply);
        _usbVersion = Ry5088Protocol.DecodeUsbVersion(idReply);
        _rfVersion = 0;
        if (_transport.Connection == ConnectionKind.Wireless24G)
        {
            try
            {
                _rfVersion = Ry5088Protocol.DecodeRfVersion(
                    QueryValidated(Ry5088Protocol.ReadRfVersion(), Ry5088Protocol.Command.GetRfVersion));
            }
            catch { }
        }
        _travelScale = Ry5088Protocol.TravelScaleForFirmware(_rfVersion != 0 ? _rfVersion : _usbVersion);

        var profileReply = SafeQuery(Ry5088Protocol.ReadProfile(), Ry5088Protocol.Command.GetProfile);
        var profile = profileReply.Length > 1
            ? Math.Clamp((int)profileReply[1], 0, 3)
            : fallback.Keyboard.CurrentLayer;
        var options = Ry5088Protocol.DecodeKeyboardOptions(
            SafeQuery(Ry5088Protocol.ReadKeyboardOptions(), Ry5088Protocol.Command.GetKeyboardOptions));
        var sleep = Ry5088Protocol.DecodeSleepTime(
            SafeQuery(Ry5088Protocol.ReadSleepTime(), Ry5088Protocol.Command.GetSleepTime));
        var debounceReply = SafeQuery(Ry5088Protocol.ReadDebounce(), Ry5088Protocol.Command.GetDebounce);
        var debounce = debounceReply.Length > 1 ? debounceReply[1] : fallback.Keyboard.Debounce;
        var reportReply = SafeQuery(Ry5088Protocol.ReadReportRate(), Ry5088Protocol.Command.GetReportRate);
        var reportRate = reportReply.Length > 2
            ? Ry5088Protocol.DecodeReportRate(reportReply[2])
            : fallback.ReportRate;
        var light = DecodeLight(SafeQuery(Ry5088Protocol.ReadLight(), Ry5088Protocol.Command.GetLight));

        byte[] normalMatrix;
        try
        {
            normalMatrix = ReadKeyMatrix(profile, 0);
        }
        catch
        {
            normalMatrix = Ry5088KeyCodec.CreateDefaultMatrix();
        }
        var keyMap = normalMatrix.Length == Ry5088Protocol.MatrixBytes ? BuildKeyMap(normalMatrix) : fallback.Keys.ToList();

        var systemCode = (int)options.System;
        byte[] fnMatrix;
        try
        {
            fnMatrix = ReadFnMatrix(profile, systemCode);
        }
        catch
        {
            fnMatrix = Ry5088KeyCodec.CreateDefaultFnMatrix();
        }
        var fnKeys = fnMatrix.Length == Ry5088Protocol.MatrixBytes
            ? BuildFnKeyMap(fnMatrix, systemCode)
            : fallback.FnKeys.ToList();
        var magnetic = ReadMagneticState(fallback.MagneticKeys);

        var statusBattery = fallback.Battery;
        return new DeviceState
        {
            Serial = deviceId != 0 ? $"ID {deviceId}" : fallback.Serial,
            Firmware = BuildFirmwareLabel(_usbVersion, _rfVersion),
            Connection = _transport.Connection,
            Battery = _transport.Connection == ConnectionKind.Usb ? 100 : statusBattery,
            IsSleeping = false,
            ReportRate = reportRate == 0 ? fallback.ReportRate : reportRate,
            CurrentDpiIndex = 0,
            Dpi = [],
            Keys = keyMap,
            Light = light,
            Screen = new ScreenState(ScreenMode.Off, 0, false),
            Keyboard = new KeyboardSettings(
                CurrentLayer: profile,
                System: options.System == Ry5088System.Mac ? "mac" : "win",
                AntiMistouch: options.AntiMistouch,
                RtStabPercent: options.RtStabPercent,
                WasdSwap: options.WasdSwap,
                LockWin: options.LockWin,
                Sleep24GMinutes: sleep.WirelessMinutes,
                SleepBluetoothMinutes: sleep.BluetoothMinutes,
                DeepSleep24GMinutes: sleep.DeepWirelessMinutes,
                DeepSleepBluetoothMinutes: sleep.DeepBluetoothMinutes,
                Debounce: debounce,
                ReportRate: reportRate),
            FnKeys = fnKeys,
            MagneticKeys = magnetic,
            ReadError = _magneticReadWarning,
            Mouse = new MouseTuning(
                ClickScanRateHz: 0,
                SensorFps20000: false,
                SensorMode: "游戏发烧",
                GlassMode: false,
                SensorAngle: 0,
                LiftOffDistanceIndex: 0,
                AngleSnap: false,
                RippleCorrection: false,
                MotionSync: false,
                SleepEnabled: sleep.WirelessMinutes > 0,
                Sleep24GSeconds: sleep.WirelessMinutes * 60,
                SleepBtSeconds: sleep.BluetoothMinutes * 60,
                Debounce: debounce,
                FastTap: false),
        };
    }

    private DeviceState BuildFallbackState()
    {
        if (_state != null) return _state;
        return new DeviceState
        {
            Serial = "MAG75 Max",
            Firmware = "未知",
            Connection = _transport.Connection,
            Battery = _transport.Connection == ConnectionKind.Usb ? 100 : 0,
            IsSleeping = _transport.Connection == ConnectionKind.Wireless24G,
            ReportRate = 8000,
            CurrentDpiIndex = 0,
            Dpi = [],
            Keys = BuildDefaultKeyMap(),
            Light = new LightState("未知", (0, 164, 239), 60, 3),
            Screen = new ScreenState(ScreenMode.Off, 0, false),
            Keyboard = KeyboardSettings.Default,
            FnKeys = BuildDefaultFnKeyMap(0),
            MagneticKeys = BuildDefaultMagneticState(),
        };
    }

    private static void LogRead(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "vkdriver-ui.log");
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} provider {message}{Environment.NewLine}");
        }
        catch { }
    }

    private List<AdvancedKeyDefinition> ReadAdvancedKeysCore(int layer)
    {
        var modes = ReadMultiMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
        var active = Ry5088KeyCodec.Keys
            .Where(key => !key.IsKnob && key.Slot < modes.Length)
            .Select(key => (Key: key, Option: modes[key.Slot] & 0x7F))
            .Where(item => item.Option is 2 or 3 or 4 or 5 or 7)
            .ToList();
        if (active.Count == 0) return [];

        var matrices = new Dictionary<int, byte[]>();
        byte[] Matrix(int subProfile)
        {
            if (!matrices.TryGetValue(subProfile, out var matrix))
            {
                matrix = ReadKeyMatrix(layer, subProfile);
                matrices[subProfile] = matrix;
            }
            return matrix;
        }

        string Target(int subProfile, Ry5088KeyDefinition key) =>
            Ry5088KeyCodec.DecodeBinding(
                Ry5088KeyCodec.GetKeyMatrixSlice(Matrix(subProfile), key.Slot).ToArray(),
                key.DefaultFunction);

        var hasDks = active.Any(item => item.Option == 2);
        var hasMt = active.Any(item => item.Option == 3);
        var hasSnap = active.Any(item => item.Option == 7);
        var dynamicTravels = hasDks
            ? ReadMultiMagneticTwoByte(Ry5088Protocol.MagneticOperation.DynamicTravel, 4)
            : [];
        var dksStages = hasDks
            ? ReadMultiMagneticOneByte(Ry5088Protocol.MagneticOperation.AllDksFlags, 8)
            : [];
        var mtTimes = hasMt
            ? ReadMultiMagneticOneByte(Ry5088Protocol.MagneticOperation.MtTime, 2)
            : [];
        var snapTargets = hasSnap
            ? ReadMultiMagneticOneByte(Ry5088Protocol.MagneticOperation.SnapTarget, 2)
            : [];

        var result = new List<AdvancedKeyDefinition>(active.Count);
        foreach (var (key, option) in active)
        {
            switch (option)
            {
                case 2:
                {
                    var triggerModes = new byte[4];
                    for (var stage = 0; stage < triggerModes.Length; stage++)
                    {
                        var offset = stage * 128 + key.Slot;
                        if (offset < dksStages.Length)
                            triggerModes[stage] = dksStages[offset];
                    }
                    result.Add(new AdvancedKeyDefinition(
                        key.KeyId,
                        layer,
                        AdvancedKeyMode.Dks,
                        [Target(0, key), Target(1, key), Target(2, key), Target(3, key)],
                        DynamicTravelMm: ReadMm(
                            dynamicTravels,
                            key.Slot,
                            0.7,
                            _travelScale),
                        DksTriggerModes: triggerModes));
                    break;
                }
                case 3:
                {
                    var holdMs = key.Slot < mtTimes.Length && mtTimes[key.Slot] > 0
                        ? mtTimes[key.Slot] * 10
                        : 200;
                    result.Add(new AdvancedKeyDefinition(
                        key.KeyId,
                        layer,
                        AdvancedKeyMode.Mt,
                        [Target(1, key), Target(0, key)],
                        holdMs));
                    break;
                }
                case 4:
                case 5:
                    result.Add(new AdvancedKeyDefinition(
                        key.KeyId,
                        layer,
                        option == 4 ? AdvancedKeyMode.TglHold : AdvancedKeyMode.TglToggle,
                        [Target(0, key)]));
                    break;
                case 7:
                    if (key.Slot < snapTargets.Length &&
                        Ry5088KeyCodec.TryGetKeyBySlot(snapTargets[key.Slot], out var paired))
                    {
                        result.Add(new AdvancedKeyDefinition(
                            key.KeyId,
                            layer,
                            AdvancedKeyMode.Snap,
                            [],
                            SecondKeyId: paired.KeyId));
                    }
                    break;
            }
        }
        return result;
    }

    private static byte[] NormalizeDksTriggerModes(IReadOnlyList<byte>? source)
    {
        var result = new byte[4];
        if (source == null || source.Count == 0 || source.All(value => value == 0))
            return [1, 4, 16, 64];
        for (var index = 0; index < Math.Min(source.Count, result.Length); index++)
            result[index] = source[index];
        return result;
    }

    private List<KeyBinding> BuildKeyMap(byte[] matrix)
    {
        var result = new List<KeyBinding>(Ry5088KeyCodec.Keys.Count);
        var defaults = Ry5088KeyCodec.CreateDefaultMatrix();
        foreach (var definition in Ry5088KeyCodec.Keys)
        {
            var offset = definition.Slot * 4;
            var current = matrix.AsSpan(offset, 4);
            var defaultMatrix = defaults.AsSpan(offset, 4);
            var function = current.SequenceEqual(defaultMatrix)
                ? definition.DefaultFunction
                : Ry5088KeyCodec.DecodeBinding(current, definition.DefaultFunction);
            result.Add(new KeyBinding(
                definition.KeyId,
                definition.DisplayName,
                function,
                definition.KeyId == "k76"));
        }
        return result;
    }

    private List<KeyBinding> BuildDefaultKeyMap()
    {
        return Ry5088KeyCodec.Keys
            .Select(definition => new KeyBinding(
                definition.KeyId,
                definition.DisplayName,
                definition.DefaultFunction,
                definition.KeyId == "k76"))
            .ToList();
    }

    private List<KeyBinding> BuildFnKeyMap(byte[] matrix, int system)
    {
        var defaults = Ry5088KeyCodec.CreateDefaultFnMatrix();
        return Ry5088KeyCodec.Keys
            .Where(definition => !definition.IsKnob)
            .Select(definition =>
            {
                var offset = definition.Slot * 4;
                var current = matrix.AsSpan(offset, 4);
                var defaultMatrix = defaults.AsSpan(offset, 4);
                var function = current.SequenceEqual(defaultMatrix)
                    ? "无功能"
                    : Ry5088KeyCodec.DecodeBinding(current, "无功能");
                return new KeyBinding(
                    definition.KeyId,
                    definition.DisplayName,
                    function,
                    Ry5088KeyCodec.IsFnSystemKey(definition.KeyId));
            })
            .ToList();
    }

    private List<KeyBinding> BuildDefaultFnKeyMap(int system) =>
        BuildFnKeyMap(Ry5088KeyCodec.CreateDefaultFnMatrix(), system);

    private List<MagneticKeyState> ReadMagneticState(IReadOnlyList<MagneticKeyState> fallbackKeys)
    {
        _magneticReadWarning = null;
        var modes = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.Mode, 2);
        var travels = TryReadMagneticTwoByte(Ry5088Protocol.MagneticOperation.Travel, 4);
        var lifts = TryReadMagneticTwoByte(Ry5088Protocol.MagneticOperation.LiftTravel, 4);
        var rapidPress = TryReadMagneticTwoByte(Ry5088Protocol.MagneticOperation.RapidPressTravel, 4);
        var rapidRelease = TryReadMagneticTwoByte(Ry5088Protocol.MagneticOperation.RapidReleaseTravel, 4);
        var bottomDead = TryReadMagneticTwoByte(Ry5088Protocol.MagneticOperation.BottomDeadZone, 4);
        var axle = TryReadMagneticOneByte(Ry5088Protocol.MagneticOperation.AxleType, 2);
        var firmwareForTopDeadZone = _rfVersion != 0 ? _rfVersion : _usbVersion;
        var topDead = firmwareForTopDeadZone >= 1024
            ? TryReadMagneticTwoByte(Ry5088Protocol.MagneticOperation.TopDeadZone, 2)
            : [];

        var result = new List<MagneticKeyState>();
        var previousByKey = fallbackKeys.ToDictionary(key => key.KeyId, StringComparer.Ordinal);
        foreach (var definition in Ry5088KeyCodec.Keys.Where(item => !item.IsKnob))
        {
            previousByKey.TryGetValue(definition.KeyId, out var previous);
            var hasMode = definition.Slot < modes.Length;
            var mode = hasMode
                ? modes[definition.Slot]
                : (byte)(previous?.RapidTrigger == true ? 0x80 : 0);
            var hasAxle = definition.Slot < axle.Length;
            var rapidPressMm = ReadMm(
                rapidPress,
                definition.Slot,
                previous?.RapidPressMm ?? 0.2,
                _travelScale);
            var rapidReleaseMm = ReadMm(
                rapidRelease,
                definition.Slot,
                previous?.RapidReleaseMm ?? 0.15,
                _travelScale);
            result.Add(new MagneticKeyState(
                definition.KeyId,
                definition.DisplayName,
                hasAxle ? DecodeAxleType(axle[definition.Slot]) : previous?.AxleType ?? "高特",
                (mode & 0x80) != 0,
                ReadMm(travels, definition.Slot, previous?.PressMm ?? 2.0, _travelScale),
                ReadMm(lifts, definition.Slot, previous?.ReleaseMm ?? 2.8, _travelScale),
                rapidPressMm,
                rapidReleaseMm,
                ReadMm(topDead, definition.Slot, previous?.TopDeadZoneMm ?? 0, _travelScale),
                ReadMm(bottomDead, definition.Slot, previous?.BottomDeadZoneMm ?? 0.3, _travelScale))
            {
                SeparateRapidTrigger = previous?.SeparateRapidTrigger,
            });
        }
        return result;
    }

    private byte[] TryReadMagneticOneByte(byte operation, int blockCount)
    {
        try { return ReadMultiMagneticOneByte(operation, blockCount); }
        catch (Exception ex)
        {
            NoteMagneticReadFailure(operation, ex);
            LogMagnetic($"read op=0x{operation:X2} blocks={blockCount} failed {ex.Message}");
            return [];
        }
    }

    private byte[] TryReadMagneticTwoByte(byte operation, int blockCount)
    {
        try { return ReadMultiMagneticTwoByte(operation, blockCount); }
        catch (Exception ex)
        {
            NoteMagneticReadFailure(operation, ex);
            LogMagnetic($"read op=0x{operation:X2} blocks={blockCount} failed {ex.Message}");
            return [];
        }
    }

    private void NoteMagneticReadFailure(byte operation, Exception ex)
    {
        var item = $"op 0x{operation:X2}: {ex.Message}";
        _magneticReadWarning = string.IsNullOrWhiteSpace(_magneticReadWarning)
            ? $"磁轴配置读取不完整，已保留上次有效值（{item}）。"
            : $"{_magneticReadWarning}；{item}";
    }

    private static void LogMagnetic(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "vkdriver-magnetic.log");
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch { }
    }

    private List<MagneticKeyState> BuildDefaultMagneticState() =>
        Ry5088KeyCodec.Keys
            .Where(definition => !definition.IsKnob)
            .Select(definition => new MagneticKeyState(
                definition.KeyId,
                definition.DisplayName,
                "高特",
                false,
                2.0,
                2.8,
                0.2,
                0.15,
                0,
                0.3))
            .ToList();

    private void WriteMagneticKey(
        Ry5088KeyDefinition key,
        MagneticKeyState state,
        byte currentMode,
        MagneticKeyPatch patch)
    {
        var operations = new List<(byte Operation, byte[] Data)>();
        if (patch.RapidTrigger.HasValue)
        {
            var option = currentMode & 0x7F;
            var preserved = option is 2 or 3 or 4 or 5 or 7 ? option : (byte)0;
            operations.Add((
                Ry5088Protocol.MagneticOperation.Mode,
                [(byte)(preserved | (state.RapidTrigger ? 0x80 : 0))]));
        }
        if (patch.PressMm.HasValue)
            operations.Add((Ry5088Protocol.MagneticOperation.Travel, MmBytes(state.PressMm)));
        if (patch.ReleaseMm.HasValue)
            operations.Add((Ry5088Protocol.MagneticOperation.LiftTravel, MmBytes(state.ReleaseMm)));
        if (patch.BottomDeadZoneMm.HasValue)
            operations.Add((Ry5088Protocol.MagneticOperation.BottomDeadZone, MmBytes(state.BottomDeadZoneMm)));
        if (state.RapidTrigger && patch.RapidPressMm.HasValue)
            operations.Add((Ry5088Protocol.MagneticOperation.RapidPressTravel, MmBytes(state.RapidPressMm)));
        if (state.RapidTrigger && patch.RapidReleaseMm.HasValue)
            operations.Add((Ry5088Protocol.MagneticOperation.RapidReleaseTravel, MmBytes(state.RapidReleaseMm)));
        if (patch.TopDeadZoneMm.HasValue &&
            (_rfVersion != 0 ? _rfVersion : _usbVersion) >= 1024)
        {
            operations.Add((
                Ry5088Protocol.MagneticOperation.TopDeadZone,
                MmBytes(state.TopDeadZoneMm)));
        }
        if (patch.AxleType != null)
            operations.Add((Ry5088Protocol.MagneticOperation.AxleType, [EncodeAxleType(state.AxleType)]));

        for (var index = 0; index < operations.Count; index++)
        {
            var (operation, data) = operations[index];
            WriteOnly(Ry5088Protocol.WriteMultiMagnetic(
                operation,
                key.Slot,
                index == operations.Count - 1,
                data));
        }

        byte[] MmBytes(double mm)
        {
            var value = (ushort)Math.Clamp((int)Math.Round(mm * _travelScale), 0, ushort.MaxValue);
            return [(byte)(value & 0xFF), (byte)(value >> 8)];
        }
    }

    private MagneticKeyState Merge(
        MagneticKeyState? current,
        Ry5088KeyDefinition key,
        MagneticKeyPatch patch)
    {
        current ??= new MagneticKeyState(
            key.KeyId,
            key.DisplayName,
            "高特",
            false,
            2.0,
            2.8,
            0.2,
            0.15,
            0,
            0.3);
        return current with
        {
            RapidTrigger = patch.RapidTrigger ?? current.RapidTrigger,
            PressMm = patch.PressMm ?? current.PressMm,
            ReleaseMm = patch.ReleaseMm ?? current.ReleaseMm,
            RapidPressMm = patch.RapidPressMm ?? current.RapidPressMm,
            RapidReleaseMm = patch.RapidReleaseMm ?? current.RapidReleaseMm,
            TopDeadZoneMm = patch.TopDeadZoneMm ?? current.TopDeadZoneMm,
            BottomDeadZoneMm = patch.BottomDeadZoneMm ?? current.BottomDeadZoneMm,
            AxleType = patch.AxleType ?? current.AxleType,
        };
    }

    private byte[] ReadKeyMatrix(int profile, int sonProfile)
    {
        var data = new byte[Ry5088Protocol.MatrixBytes];
        for (var block = 0; block < Ry5088Protocol.MatrixBlockCount; block++)
        {
            var reply = QueryRaw(Ry5088Protocol.ReadKeyMatrixBlock(profile, sonProfile, block));
            Array.Copy(reply, 0, data, block * 64, Math.Min(64, reply.Length));
        }
        return data;
    }

    private byte[] ReadFnMatrix(int profile, int system)
    {
        var data = new byte[Ry5088Protocol.MatrixBytes];
        for (var block = 0; block < Ry5088Protocol.MatrixBlockCount; block++)
        {
            var reply = QueryRaw(Ry5088Protocol.ReadFnMatrixBlock(system, profile, block));
            Array.Copy(reply, 0, data, block * 64, Math.Min(64, reply.Length));
        }
        return data;
    }

    private byte[] ReadMacroPayload(int slot)
    {
        var payload = new byte[RongYuanMacroCodec.PayloadLength];
        for (var block = 0; block < 4; block++)
        {
            var reply = QueryRaw(Ry5088Protocol.ReadMacroBlock(slot, block));
            Array.Copy(reply, 0, payload, block * 64, Math.Min(64, reply.Length));
        }
        return payload;
    }

    private byte[] ReadPerKeyLightCore(int layer)
    {
        var data = new byte[6 * 64];
        for (var block = 0; block < 6; block++)
        {
            var reply = QueryRaw(Ry5088Protocol.ReadLightPicture(layer, block));
            Array.Copy(reply, 0, data, block * 64, Math.Min(64, reply.Length));
        }
        return data;
    }

    private byte[] ReadMultiMagneticOneByte(byte operation, int blockCount)
    {
        var data = new byte[blockCount * 64];
        for (var block = 0; block < blockCount; block++)
        {
            var reply = QueryRaw(Ry5088Protocol.ReadMultiMagnetic(operation, block));
            Array.Copy(reply, 0, data, block * 64, Math.Min(64, reply.Length));
        }
        return data;
    }

    private byte[] ReadMultiMagneticTwoByte(byte operation, int blockCount, bool validate = false)
    {
        var data = new byte[blockCount * 64];
        for (var block = 0; block < blockCount; block++)
        {
            var reply = validate
                ? QueryValidated(Ry5088Protocol.ReadMultiMagnetic(operation, block), Ry5088Protocol.Command.GetMultiMagnetic)
                : QueryRaw(Ry5088Protocol.ReadMultiMagnetic(operation, block));
            Array.Copy(reply, 0, data, block * 64, Math.Min(64, reply.Length));
        }
        return data;
    }

    private byte[] QueryValidated(byte[] command, byte expected)
    {
        byte[] reply = [];
        for (var attempt = 0; attempt < 3; attempt++)
        {
            reply = QueryRaw(command);
            if (Ry5088Protocol.IsReplyTo(reply, expected)) return reply;
            Thread.Sleep(25);
        }
        throw new IOException($"设备未返回命令 0x{expected:X2} 的有效响应。");
    }

    private byte[] SafeQuery(byte[] command, byte expected)
    {
        try { return QueryValidated(command, expected); }
        catch { return []; }
    }

    private byte[] QueryRaw(byte[] command)
    {
        WriteOnly(command);
        if (_transport.Connection == ConnectionKind.Wireless24G)
        {
            var canRead = WaitForDongle(canRead: true, attempts: 10);
            if (!canRead)
                throw new IOException("2.4G 接收器未通知可读取状态，键盘可能正在休眠或忙于发送数据。");
            _transport.SetFeature(Ry5088Protocol.NoticeDongleRead());
            Thread.Sleep(12);
        }
        else
        {
            Thread.Sleep(10);
        }

        var reply = _transport.GetFeature(0);
        if (reply.Length == 0)
            throw new IOException("设备没有返回 Feature Report。");
        return reply;
    }

    private void WriteOnly(byte[] command)
    {
        if (_transport.Connection == ConnectionKind.Wireless24G)
        {
            if (!WaitForDongle(canRead: false, attempts: 20))
                throw new IOException("MAG75 Max 当前不可写，请唤醒键盘后重试。");

            // The official driver reselects the keyboard after each canSend
            // handshake. Keeping selection only once causes later 0x65 writes
            // to be rejected after the receiver returns to broadcast mode.
            if (!_transport.SetFeature(Ry5088Protocol.SelectDongleKeyboard()))
                throw new IOException("2.4G 接收器未能选择键盘配置通道。");
            Thread.Sleep(12);
            Thread.Sleep(10);
        }
        else
        {
            Thread.Sleep(10);
        }

        if (!_transport.SetFeature(command))
            throw new IOException("Feature Report 写入失败。");
    }

    private bool WaitForDongle(bool canRead, int attempts)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var status = ReadDongleStatusCore();
            if (canRead ? status.Keyboard.CanRead : status.Keyboard.CanSend)
                return true;
            Thread.Sleep(100);
        }
        return false;
    }

    private Ry5088DongleStatus ReadDongleStatusCore()
    {
        if (!_transport.SetFeature(Ry5088Protocol.ReadDongleStatus()))
            return default;
        Thread.Sleep(10);
        var reply = _transport.GetFeature(0);
        return Ry5088Protocol.DecodeDongleStatus(reply);
    }

    private LightState DecodeLight(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 8 || reply[0] != Ry5088Protocol.Command.GetLight)
            return new LightState("常亮", (0, 164, 239), 60, 3);
        var index = reply[1];
        var effect = DecodeLightEffect(index);
        var style = reply[4] & 0x0F;
        return new LightState(
            effect,
            (reply[5], reply[6], reply[7]),
            BrightnessLevelToPercent(reply[3]),
            Math.Clamp(4 - reply[2], 0, 4))
        {
            Dazzle = style == 8 || (effect == "音乐律动" && style == 0),
        };
    }

    private static Ry5088LightSetting EncodeLight(LightState state) =>
        new(
            EffectIndex: EncodeLightEffect(state.Mode),
            Speed: Math.Clamp(state.Speed, 0, 4),
            Brightness: BrightnessPercentToLevel(state.Brightness),
            Option: 0,
            Style: state.Mode == "音乐律动"
                ? (state.Dazzle ? 0 : 4)
                : (state.Dazzle ? 8 : 7),
            state.Color.R,
            state.Color.G,
            state.Color.B);

    private static int BrightnessPercentToLevel(int percent) =>
        (int)Math.Round(Math.Clamp(percent, 0, 100) / 25d, MidpointRounding.AwayFromZero);

    private static int BrightnessLevelToPercent(int level) =>
        Math.Clamp(level, 0, 4) * 25;

    private static int EncodeLightEffect(string effect) => effect switch
    {
        "关闭" => 0,
        "常亮" => 1,
        "呼吸" => 2,
        "动态呼吸" or "光谱循环" => 3,
        "随波逐流" => 4,
        "波纹" => 5,
        "繁星点点" => 6,
        "川流不息" => 7,
        "如影随形" => 8,
        "峰峦叠嶂" or "重峦叠嶂" => 9,
        "正弦波" => 10,
        "彩云流动" => 11,
        "百花争艳" => 12,
        "自定义" => 13,
        "一石二鸟" => 14,
        "峰回路转" => 15,
        "多彩纵横" => 16,
        "漫天飞雪" => 17,
        "流星" => 18,
        "音乐律动" => 22,
        _ => 1,
    };

    private static string DecodeLightEffect(int index) => index switch
    {
        0 => "关闭",
        1 => "常亮",
        2 => "呼吸",
        3 => "光谱循环",
        4 => "随波逐流",
        5 => "波纹",
        6 => "繁星点点",
        7 => "川流不息",
        8 => "如影随形",
        9 => "峰峦叠嶂",
        10 => "正弦波",
        11 => "彩云流动",
        12 => "百花争艳",
        13 => "自定义",
        14 => "一石二鸟",
        15 => "峰回路转",
        16 => "多彩纵横",
        17 => "漫天飞雪",
        18 => "流星",
        22 => "音乐律动",
        25 => "灯效编辑",
        _ => "未知",
    };

    private static void AssertMatrix(byte[] fullMatrix, int slot, byte[] expected, string label)
    {
        var offset = slot * 4;
        if (offset < 0 || offset + 4 > fullMatrix.Length)
            throw new IOException($"{label} 的槽位超出固件矩阵范围。");
        if (!fullMatrix.AsSpan(offset, 4).SequenceEqual(expected))
            throw new IOException($"{label} 写入后回读不一致。");
    }

    private static double ReadMm(byte[] source, int slot, double fallback, int scale)
    {
        var offset = slot * 2;
        if (offset < 0 || offset + 2 > source.Length) return fallback;
        return BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(offset, 2)) / (double)Math.Max(1, scale);
    }

    private static string BuildFirmwareLabel(int usb, int rf)
    {
        if (usb == 0 && rf == 0) return "未知";
        if (rf == 0) return usb.ToString();
        if (usb == 0) return $"RF {rf}";
        return $"USB {usb} / RF {rf}";
    }

    private static int ToSystemCode(string system) => system switch
    {
        "mac" => 1,
        "ios" => 2,
        "android" => 3,
        _ => 0,
    };

    private static Ry5088System ToSystem(string system) => system switch
    {
        "mac" => Ry5088System.Mac,
        "ios" => Ry5088System.Ios,
        "android" => Ry5088System.Android,
        _ => Ry5088System.Windows,
    };

    private static byte EncodeAxleType(string axleType) => axleType switch
    {
        "高特" => 0,
        "翠玉" or "磁玉" => 1,
        "磁玉 Pro" or "磁玉pro" => 2,
        "磁玉 Gaming" or "磁玉gaming" => 3,
        "天王" => 4,
        "万磁王" => 5,
        "磁玉定制" => 9,
        "万磁王 Pro" or "万磁王pro" => 10,
        "天王 SE" or "天王SE" => 11,
        _ => 0,
    };

    private static string DecodeAxleType(byte value) => value switch
    {
        1 => "翠玉",
        2 => "磁玉 Pro",
        3 => "磁玉 Gaming",
        4 => "天王",
        5 => "万磁王",
        9 => "磁玉定制",
        10 => "万磁王 Pro",
        11 => "天王 SE",
        _ => "高特",
    };

    private void PersistMacros()
    {
        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Macros = _macros.ToList();
        DevicePreferencesStore.Save(Model.Id, preferences);
    }

    private void Publish(DeviceState state)
    {
        _state = state;
        StateChanged?.Invoke(this, state);
    }

    private void EnsureKeyboard()
    {
        if (Model.Kind != DeviceKind.Keyboard || !string.Equals(Model.Id, "mag75max", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("该 RY5088 配置接口当前仅用于 MAG75 Max。");
    }
}

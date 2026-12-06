using VkDriver.Core.Devices;
using VkDriver.Core.Hid;
using VkDriver.Core.Protocols;
using VkDriver.App.Services;

namespace VkDriver.App.Devices;

/// <summary>
/// Provider for devices speaking the RongYuan feature protocol
/// (M5 / M5 Pro, MAG75 MAX, VK keyboards).
/// </summary>
public sealed class RongYuanProvider :
    IDeviceProvider,
    IDeviceSummaryProvider,
    IScreenClockProvider,
    IM2ProSideKeyWriter
{
    private const long MaxLogBytes = 4 * 1024 * 1024;
    public const string Legacy64KeyWriteDisabledMessage =
        "M2 Pro 的通用按键写入仍处于停用状态。可在“设置”中启用实验性安全侧键写入，" +
        "该模式只允许逐个写入侧键，并会执行单帧严格 ACK 校验。";
    private static readonly object LogFileGate = new();
    private static readonly HashSet<string> ConflictingDriverProcesses = new(
        ["DeviceDriver", "Valkyrie Driver", "iot_manager_rs", "common_hid_rs", "keyboard_monitor_service"],
        StringComparer.OrdinalIgnoreCase);
    private readonly HidSharpTransport _transport;
    private readonly SemaphoreSlim _hardwareCommandGate = new(1, 1);
    private readonly SemaphoreSlim _mouseQueryGate = new(1, 1);
    private readonly object _pollLock = new();
    private readonly Timer _statusPollTimer;
    private int _statusPolling;
    private int _configurationQueryTick;
    private DeviceState? _state;
    private readonly Lazy<Task<DeviceState>> _initialRead;
    private string? _lastPollLog;
    private bool _safeSideKeyWriteFaulted;

    public RongYuanProvider(DeviceModel model, HidSharpTransport transport)
    {
        Model = model;
        _transport = transport;
        IsConnected = true;
        _initialRead = new Lazy<Task<DeviceState>>(
            ReadStateCoreAsync,
            LazyThreadSafetyMode.ExecutionAndPublication);
        _statusPollTimer = new Timer(
            _ => _ = RefreshStatusInBackgroundAsync(),
            null,
            Timeout.Infinite,
            Timeout.Infinite);
    }

    public DeviceModel Model { get; }
    public bool IsConnected { get; private set; }
    public DeviceState? CachedState => _state;
    public bool IsSideKeyWriteEnabled =>
        Model.Id == DeviceModel.M2Pro.Id &&
        Model.Protocol == "legacy64" &&
        AppSettings.Current.EnableExperimentalM2ProKeyWrites;
    public bool IsSideKeyWriteLocked
    {
        get
        {
            if (Model.Id != DeviceModel.M2Pro.Id ||
                Model.Protocol != "legacy64")
                return false;
            if (_safeSideKeyWriteFaulted)
                return true;
            try { return M2ProKeyWriteJournal.HasUnresolvedAttempt(Model.Id); }
            catch { return true; }
        }
    }
    public event EventHandler<DeviceState>? StateChanged;
    public event EventHandler<bool>? ConnectionChanged;

    public Task<DeviceState> ReadSummaryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_state != null)
        {
            _ = RefreshStatusInBackgroundAsync();
            return Task.FromResult(_state);
        }
        return ReadStateAsync(ct);
    }

    public async Task<DeviceState> ReadStateAsync(CancellationToken ct = default)
    {
        if (_state != null)
        {
            await RefreshStatusAsync(ct);
            if (Model.Kind == DeviceKind.Mouse)
                TryUpdateMouseConfigurationFromDevice(waitForGate: true);
            return _state;
        }

        return await _initialRead.Value.WaitAsync(ct);
    }

    private async Task<DeviceState> ReadStateCoreAsync()
    {
        if (_state != null) return _state;

        RongYuanStatus status;
        await _hardwareCommandGate.WaitAsync();
        try
        {
            status = await Task.Run(Poll);
            if (Model.Protocol != "legacy64")
                IdentifyDongle();

            // One-shot protocol self-test: switch to slot 5 and confirm via poll.
            if (Environment.GetEnvironmentVariable("VK_SELFTEST") == "1")
            {
                IdentifyMouse();
                var slots = Enumerable.Range(0, Model.DpiSlots)
                    .Select(index => new DpiSlot(index, 50, (80, 160, 200), index == 0))
                    .ToList();
                WriteDpiState(slots, 0, CancellationToken.None);
                System.Threading.Thread.Sleep(300);
                var after = Poll();
                Log(
                    $"SELFTEST after mode={after.Mode} battery={after.MouseBattery} " +
                    $"online={after.IsMouseOnline}");
            }
        }
        finally
        {
            _hardwareCommandGate.Release();
        }

        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Dpi.Normalize(Model.DpiSlots);
        var currentDpiIndex = preferences.Dpi.CurrentIndex;
        var dpi = preferences.Dpi.Slots.Select((slot, index) => new DpiSlot(
            index,
            slot.Value,
            slot.Color,
            index == currentDpiIndex)).ToList();
        DevicePreferencesStore.Save(Model.Id, preferences);

        _state = new DeviceState
        {
            Serial = "已连接",
            Firmware = Model.DisplayName,
            Connection = _transport.Connection,
            Battery = status.IsValid ? status.MouseBattery : 0,
            IsSleeping = status.IsValid
                && !(status.Mode is 2 or 3 && status.IsMouseOnline),
            ReadError = status.IsValid
                ? null
                : "接收器状态读取受限，请关闭占用设备的官方驱动后重试。",
            ReportRate = preferences.Performance.ReportRateHz,
            CurrentDpiIndex = currentDpiIndex,
            Dpi = dpi,
            Keys = ApplySavedBindings(DefaultKeys()),
            Light = new LightState("未知", (0, 164, 239), 50, 3),
            Screen = new ScreenState(
                Model.HasScreen
                    ? Model.Protocol == "legacy64" && preferences.Screen.Legacy64ScreenMode == 1
                        ? ScreenMode.Image
                        : ScreenMode.Clock
                    : ScreenMode.Off,
                70,
                true),
            Mouse = preferences.Mouse with
            {
                ClickScanRateHz = preferences.Performance.ClickScanRateHz,
            },
        };
        TryUpdateMouseConfigurationFromDevice(waitForGate: true);
        StartStatusPolling();
        return _state;
    }

    private RongYuanStatus Poll()
    {
        lock (_pollLock)
        {
            try
            {
                if (Model.Protocol == "legacy64")
                {
                    var legacyReply = _transport.ExchangeOutputReport(
                        RongYuanProtocol.Legacy64Poll(),
                        600);
                    var legacyStatus = RongYuanProtocol.ParseLegacy64Status(legacyReply);
                    LogPoll(
                        $"legacy poll reply {Convert.ToHexString(legacyReply.AsSpan(0, Math.Min(12, legacyReply.Length)))} " +
                        $"valid={legacyStatus.IsValid} battery={legacyStatus.MouseBattery}");
                    return legacyStatus;
                }

                if (!_transport.SetFeature(RongYuanProtocol.Poll())) return default;
                Thread.Sleep(10); // web driver waits INTERVAL_24G_TIME between write and read
                var reply = _transport.GetFeature(0);
                var st = RongYuanProtocol.ParseStatus(reply);
                LogPoll(
                    $"poll reply {Convert.ToHexString(reply.AsSpan(0, 12))} mode={st.Mode} " +
                    $"batteryK={st.KeyboardBattery} batteryM={st.MouseBattery} " +
                    $"onlineK={st.IsKeyboardOnline} onlineM={st.IsMouseOnline}");
                return st;
            }
            catch (Exception ex)
            {
                LogPoll($"poll error {ex.GetType().Name}: {ex.Message}");
                return default;
            }
        }
    }

    private void StartStatusPolling() =>
        _statusPollTimer.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));

    private async Task RefreshStatusAsync(CancellationToken ct)
    {
        if (!await _hardwareCommandGate.WaitAsync(0, ct))
            return;
        if (Interlocked.Exchange(ref _statusPolling, 1) == 1)
        {
            _hardwareCommandGate.Release();
            return;
        }
        try
        {
            var status = await Task.Run(Poll, ct);
            ApplyStatus(status);
        }
        finally
        {
            Interlocked.Exchange(ref _statusPolling, 0);
            _hardwareCommandGate.Release();
        }
    }

    private async Task RefreshStatusInBackgroundAsync()
    {
        if (!IsConnected || _state == null) return;

        try
        {
            await RefreshStatusAsync(CancellationToken.None);
            if (Interlocked.Increment(ref _configurationQueryTick) % 3 == 0)
            {
                await Task.Run(
                    () => TryUpdateMouseConfigurationFromDevice(waitForGate: false),
                    CancellationToken.None);
            }
        }
        catch
        {
            // A transient dongle poll failure must not tear down the active session.
        }
    }

    private void ApplyStatus(RongYuanStatus status)
    {
        if (!status.IsValid || _state == null) return;

        var hasMouseStatus = status.Mode is 2 or 3;
        var battery = hasMouseStatus && status.MouseBattery <= 100
            ? status.MouseBattery
            : _state.Battery;
        var sleeping = !(hasMouseStatus && status.IsMouseOnline);
        if (_state.Battery == battery &&
            _state.IsSleeping == sleeping &&
            _state.ReadError == null)
            return;

        _state = _state with
        {
            Battery = battery,
            IsSleeping = sleeping,
            ReadError = null,
        };
        StateChanged?.Invoke(this, _state);
    }

    private void TryUpdateMouseConfigurationFromDevice(bool waitForGate)
    {
        if (Model.Kind != DeviceKind.Mouse ||
            Model.Protocol == "legacy64" ||
            _state == null ||
            _state.IsSleeping ||
            !_mouseQueryGate.Wait(waitForGate ? 600 : 0))
            return;

        try
        {
            if (!_hardwareCommandGate.Wait(waitForGate ? 600 : 0)) return;
            try
            {
                if (!WaitForCanSend()) return;

                var changed = false;
                var dpi = _state.Dpi.ToList();
                var currentDpi = _state.CurrentDpiIndex;
                if (TryQueryMouseFeature(0x90, 0, out var dpiReply))
                {
                    currentDpi = Math.Clamp(dpiReply[2], 0, Math.Max(0, Model.DpiSlots - 1));
                    for (var index = 0; index < dpi.Count; index++)
                    {
                        var x = dpiReply[8 + index * 2] |
                                (dpiReply[9 + index * 2] << 8);
                        var y = dpiReply[24 + index * 2] |
                                (dpiReply[25 + index * 2] << 8);
                        var value = x > 0 ? x : y;
                        var color = (
                            dpiReply[40 + index * 3],
                            dpiReply[41 + index * 3],
                            dpiReply[42 + index * 3]);
                        if (value < 50 || value > Model.MaxDpi) continue;
                        if (dpi[index].Value != value || dpi[index].Color != color)
                        {
                            dpi[index] = dpi[index] with { Value = value, Color = color };
                            changed = true;
                        }
                    }
                }

                var tuning = _state.Mouse;
                var reportRate = _state.ReportRate;
                var profileIndex = DevicePreferencesStore.Get(Model.Id).Dpi.ProfileIndex;
                if (TryQueryMouseFeature(0x9F, 0, out var paramsReply))
                {
                    profileIndex = Math.Clamp((int)paramsReply[8], 0, 7);
                    reportRate = DecodeReportRate(paramsReply[15]) ?? reportRate;
                    tuning = tuning with
                    {
                        Debounce = paramsReply[9] is >= 1 and <= 10 ? paramsReply[9] : tuning.Debounce,
                        Sleep24GSeconds = paramsReply[11] | (paramsReply[12] << 8),
                        SleepBtSeconds = paramsReply[13] | (paramsReply[14] << 8),
                        LiftOffDistanceIndex = paramsReply[16] is >= 0 and <= 2
                            ? paramsReply[16]
                            : tuning.LiftOffDistanceIndex,
                        AngleSnap = paramsReply[17] == 1,
                        RippleCorrection = paramsReply[18] == 1,
                        MotionSync = paramsReply[19] == 1,
                        SensorFps20000 = paramsReply[28] == 1,
                        FastTap = paramsReply[40] == 1,
                    } with
                    {
                        SleepEnabled =
                            (paramsReply[11] | (paramsReply[12] << 8)) > 0 ||
                            (paramsReply[13] | (paramsReply[14] << 8)) > 0,
                    };
                    changed = true;
                }

                if (!changed) return;
                _state = _state with
                {
                    CurrentDpiIndex = currentDpi,
                    Dpi = dpi.Select(slot => slot with { IsCurrent = slot.Index == currentDpi }).ToList(),
                    ReportRate = reportRate,
                    Mouse = tuning,
                    ReadError = null,
                };
                SaveDpiPreferences(_state.Dpi, currentDpi);
                var preferences = DevicePreferencesStore.Get(Model.Id);
                preferences.Dpi.ProfileIndex = profileIndex;
                preferences.Mouse = tuning;
                preferences.Performance.ReportRateHz = reportRate;
                DevicePreferencesStore.Save(Model.Id, preferences);
                StateChanged?.Invoke(this, _state);
            }
            finally
            {
                _hardwareCommandGate.Release();
            }
        }
        catch
        {
        }
        finally
        {
            _mouseQueryGate.Release();
        }
    }

    private bool TryQueryMouseFeature(byte command, byte parameter, out byte[] reply)
    {
        reply = [];
        if (!_transport.SetFeature(RongYuanProtocol.SelectDongleTarget(5)))
            return false;
        Thread.Sleep(20);
        if (!_transport.SetFeature(RongYuanProtocol.MouseQuery(command, parameter)))
            return false;
        Thread.Sleep(80);
        var ack = _transport.ReadAck(400, 64);
        if (ack.Length > 0 && ack[0] == command)
        {
            reply = ack;
            return true;
        }
        var vendorReply = _transport.ReadVendorInput(400);
        if (vendorReply.Length > 0 && vendorReply[0] == command)
        {
            reply = vendorReply;
            return true;
        }
        return false;
    }

    private static int? DecodeReportRate(byte value) => value switch
    {
        0x81 => 8000,
        0x82 => 4000,
        0x84 => 2000,
        0x01 => 1000,
        0x02 => 500,
        0x04 => 250,
        0x08 => 125,
        _ => null,
    };

    /// <summary>Read the dongle id via 0xF1, mirroring the web driver's connect step.</summary>
    private void IdentifyDongle()
    {
        try
        {
            if (!_transport.SetFeature(RongYuanProtocol.ReadDongleId())) return;
            Thread.Sleep(10);
            var reply = _transport.GetFeature(0);
            Log($"dongle id reply {Convert.ToHexString(reply.AsSpan(0, Math.Min(16, reply.Length)))}");
        }
        catch { }
    }

    /// <summary>Read the paired mouse id over the selected 2.4G channel.</summary>
    private void IdentifyMouse()
    {
        try
        {
            _transport.SetFeature(RongYuanProtocol.SelectDongleTarget(5));
            Thread.Sleep(120);
            if (!_transport.SetFeature(RongYuanProtocol.ReadNormalId())) return;
            Thread.Sleep(10);
            var reply = _transport.GetFeature(0);
            Log($"mouse id reply {Convert.ToHexString(reply.AsSpan(0, Math.Min(16, reply.Length)))}");
        }
        catch { }
    }

    private List<KeyBinding> DefaultKeys()
    {
        if (Model.Kind == DeviceKind.Keyboard)
        {
            return
            [
                new("esc", "Esc", "Esc", false),
                new("a", "A", "A", false),
                new("s", "S", "S", false),
                new("d", "D", "D", false),
                new("w", "W", "W", false),
                new("fn", "Fn", "Fn", true),
                new("space", "Space", "Space", false),
                new("f1", "F1", "F1", false),
            ];
        }

        if (Model.Id == "m2pro")
        {
            return
            [
                new("left", "左键", "左键", true),
                new("right", "右键", "右键", true),
                new("middle", "中键", "中键", false),
                new("side1", "前进键", "前进", false),
                new("side2", "后退键", "后退", false),
            ];
        }

        return
        [
            new("left", "左键", "左键", true),
            new("right", "右键", "右键", true),
            new("middle", "中键", "中键", false),
            new("wheelup", "滚轮向上", "滚轮向上", false),
            new("wheeldown", "滚轮向下", "滚轮向下", false),
            new("side1", "侧键 1", "前进", false),
            new("side2", "侧键 2", "后退", false),
        ];
    }

    private List<KeyBinding> ApplySavedBindings(List<KeyBinding> keys)
    {
        var saved = DevicePreferencesStore.Get(Model.Id).KeyBindings;
        return keys.Select(key => saved.TryGetValue(key.KeyId, out var value)
            ? key with { Function = value }
            : key).ToList();
    }

    public async Task SetDpiAsync(int index, int value, CancellationToken ct = default)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (_state == null || index < 0 || index >= _state.Dpi.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));

                var list = _state.Dpi.ToList();
                var nextValue = Math.Clamp(value, 50, Model.MaxDpi);
                list[index] = list[index] with { Value = nextValue };
                WriteDpiState(list, _state.CurrentDpiIndex, ct, index);

                _state = _state with { Dpi = list };
                SaveDpiPreferences(list, _state.CurrentDpiIndex);
                StateChanged?.Invoke(this, _state);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public async Task SetDpiColorAsync(
        int index,
        (byte R, byte G, byte B) color,
        CancellationToken ct = default)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (_state == null || index < 0 || index >= _state.Dpi.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));

                var list = _state.Dpi.ToList();
                list[index] = list[index] with { Color = color };
                WriteDpiState(list, _state.CurrentDpiIndex, ct, index);

                _state = _state with { Dpi = list };
                SaveDpiPreferences(list, _state.CurrentDpiIndex);
                StateChanged?.Invoke(this, _state);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public async Task SetCurrentDpiAsync(int index, CancellationToken ct = default)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (_state == null || index < 0 || index >= _state.Dpi.Count)
                    throw new ArgumentOutOfRangeException(nameof(index));

                var list = _state.Dpi.ToList();
                WriteDpiState(list, index, ct, index);

                _state = _state with
                {
                    CurrentDpiIndex = index,
                    Dpi = list.Select(d => d with { IsCurrent = d.Index == index }).ToList(),
                };
                SaveDpiPreferences(_state.Dpi, index);
                StateChanged?.Invoke(this, _state);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    /// <summary>
    /// Apply a complete DPI snapshot with one configuration transaction. The
    /// non-legacy protocol carries every slot and colour in a single frame;
    /// the legacy M2 protocol only needs frames for slots whose value changed.
    /// </summary>
    public async Task SetDpiConfigurationAsync(
        IReadOnlyList<DpiSlot> slots,
        int currentIndex,
        CancellationToken ct = default)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (_state == null || slots.Count != _state.Dpi.Count)
                    throw new InvalidOperationException("DPI 档位数量与当前设备不一致。");

                var previous = _state.Dpi;
                var normalizedCurrent = Math.Clamp(
                    currentIndex,
                    0,
                    Math.Max(0, slots.Count - 1));
                var normalized = slots.Select((slot, index) => new DpiSlot(
                    index,
                    Math.Clamp(slot.Value, 50, Model.MaxDpi),
                    slot.Color,
                    index == normalizedCurrent)).ToList();

                if (Model.Protocol == "legacy64")
                {
                    var changedValues = normalized
                        .Where(slot => previous[slot.Index].Value != slot.Value)
                        .Select(slot => slot.Index)
                        .ToList();
                    if (changedValues.Count > 0 ||
                        normalizedCurrent != _state.CurrentDpiIndex)
                    {
                        // Writing any non-active legacy slot temporarily makes
                        // that slot active. Always restore the requested active
                        // slot last, even when its value itself did not change.
                        changedValues.Remove(normalizedCurrent);
                        changedValues.Add(normalizedCurrent);
                    }
                    if (changedValues.Count > 0 && !WaitForCanSend())
                        throw new IOException("DPI 写入失败：接收器当前不接受配置。");

                    foreach (var index in changedValues)
                    {
                        WriteLegacyDpiIndex(
                            index,
                            (ushort)normalized[index].Value,
                            normalized.Count,
                            ct);
                    }
                    if (changedValues.Count > 0)
                        Poll();
                }
                else
                {
                    WriteDpiState(normalized, normalizedCurrent, ct);
                }

                _state = _state with
                {
                    CurrentDpiIndex = normalizedCurrent,
                    Dpi = normalized,
                };
                SaveDpiPreferences(normalized, normalizedCurrent);
                StateChanged?.Invoke(this, _state);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public async Task SetReportRateAsync(int rateHz, CancellationToken ct = default)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (Model.Protocol == "legacy64")
                {
                    SendLegacy64Feature(
                        RongYuanProtocol.Legacy64BeginConfig(),
                        "begin report-rate config",
                        ct);
                    SendLegacy64Feature(
                        RongYuanProtocol.Legacy64ReportRate(rateHz),
                        $"set report rate {rateHz} Hz",
                        ct,
                        checkCanSend: false);
                }
                else if (!SendMouseCommand(RongYuanProtocol.SetReportRate(rateHz), ct))
                {
                    throw new IOException($"设置回报率失败：{rateHz} Hz");
                }
                if (_state != null)
                {
                    _state = _state with { ReportRate = rateHz };
                    StateChanged?.Invoke(this, _state);
                }
                var preferences = DevicePreferencesStore.Get(Model.Id);
                preferences.Performance.ReportRateHz = rateHz;
                DevicePreferencesStore.Save(Model.Id, preferences);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public async Task SetMouseTuningAsync(MouseTuning tuning, CancellationToken ct = default)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                var current = _state?.Mouse ?? MouseTuning.Default;
                var updatedTuning = tuning;
                if (Model.Protocol == "legacy64")
                {
                    // The legacy sensor byte is the source of truth for the
                    // four sensor options. Preserve unknown bits (notably 0x04
                    // and 0x08) instead of writing stale persisted flags.
                    var sensorFlags = tuning.Legacy64SensorFlags & ~0x33;
                    if (tuning.RippleCorrection) sensorFlags |= 0x10;
                    if (tuning.AngleSnap) sensorFlags |= 0x01;
                    if (tuning.MotionSync) sensorFlags |= 0x20;
                    if (tuning.GlassMode) sensorFlags |= 0x02;
                    var sensorMode = tuning.Legacy64SensorMode;
                    if (sensorMode == 0 && tuning.Legacy64Esports) sensorMode = 2;
                    updatedTuning = tuning with
                    {
                        Legacy64SensorFlags = sensorFlags,
                        Legacy64SensorMode = sensorMode & 0x03,
                    };

                    SendLegacy64Feature(
                        RongYuanProtocol.Legacy64BeginConfig(),
                        "begin mouse-options config",
                        ct);

                    var options = RongYuanProtocol.Legacy64MouseOptions(
                        updatedTuning.LiftOffDistanceIndex,
                        updatedTuning.Debounce,
                        updatedTuning.Legacy64SensorFlags,
                        updatedTuning.Legacy64SensorMode);
                    SendLegacy64Feature(
                        options,
                        "set mouse options",
                        ct,
                        checkCanSend: false);

                    if (current.SleepEnabled != tuning.SleepEnabled ||
                        current.Sleep24GSeconds != tuning.Sleep24GSeconds ||
                        current.SleepBtSeconds != tuning.SleepBtSeconds)
                    {
                        var sleepSeconds = tuning.SleepEnabled
                            ? Math.Max(tuning.Sleep24GSeconds, tuning.SleepBtSeconds)
                            : 0;
                        SendLegacy64Feature(
                            RongYuanProtocol.Legacy64BeginConfig(),
                            "begin sleep config",
                            ct);
                        SendLegacy64Feature(
                            RongYuanProtocol.Legacy64Sleep(sleepSeconds),
                            "set sleep time",
                            ct,
                            checkCanSend: false);
                    }
                }
                else
                {
                    // Use the official aggregate command so all three sensor
                    // corrections are committed together. Read the live profile
                    // and scroll timing first so this never activates a different
                    // on-board key map.
                    if (!TryQueryMouseFeature(0x9F, 0, out var before) || before.Length < 20)
                        throw new IOException("无法读取鼠标当前配置，已取消写入以避免覆盖按键映射。");

                    var profile = (byte)Math.Clamp((int)before[8], 0, 7);
                    var scrollUpTime = before[10] is > 0 ? before[10] : (byte)5;
                    var rates = new List<int>();
                    for (var index = 0; index < 8; index++)
                    {
                        var rate = DecodeReportRate(before[20 + index]);
                        if (rate.HasValue && !rates.Contains(rate.Value))
                            rates.Add(rate.Value);
                    }
                    if (rates.Count == 0)
                        rates.AddRange(Model.ReportRates);

                    var allParams = RongYuanProtocol.SetAllMouseParams0(
                        profile,
                        (byte)Math.Clamp(tuning.Debounce, 1, 10),
                        scrollUpTime,
                        tuning.SleepEnabled
                            ? Math.Clamp(tuning.Sleep24GSeconds, 0, ushort.MaxValue)
                            : 0,
                        tuning.SleepEnabled
                            ? Math.Clamp(tuning.SleepBtSeconds, 0, ushort.MaxValue)
                            : 0,
                        _state?.ReportRate ?? 1000,
                        (byte)Math.Clamp(tuning.LiftOffDistanceIndex, 0, 2),
                        tuning.AngleSnap,
                        tuning.RippleCorrection,
                        tuning.MotionSync,
                        rates.ToArray(),
                        tuning.FastTap ? (byte)1 : (byte)0);
                    if (!WriteConfigWithRetry(allParams, "mouse-all-params", ct))
                        throw new IOException("鼠标参数写入失败。");

                    Wait(ct, 120);
                    if (!TryQueryMouseFeature(0x9F, 0, out var after) || after.Length < 20)
                        throw new IOException("鼠标参数已发送，但未能回读确认。");
                    if ((after[17] == 1) != tuning.AngleSnap ||
                        (after[18] == 1) != tuning.RippleCorrection ||
                        (after[19] == 1) != tuning.MotionSync)
                        throw new IOException("鼠标参数回读与设置不一致，请重试。");

                    if (current.SensorFps20000 != tuning.SensorFps20000 &&
                        !SendMouseCommand(
                            RongYuanProtocol.SetSensorScanBoost(tuning.SensorFps20000),
                            ct))
                        throw new IOException("鼠标参数写入失败：传感器 20000 FPS。");
                    if (current.SensorAngle != tuning.SensorAngle &&
                        !SendMouseCommand(
                            RongYuanProtocol.SetSensorAngle(tuning.SensorAngle),
                            ct))
                        throw new IOException("鼠标参数写入失败：传感器角度。");
                }

                if (_state != null)
                {
                    _state = _state with { Mouse = updatedTuning };
                    StateChanged?.Invoke(this, _state);
                }
                var preferences = DevicePreferencesStore.Get(Model.Id);
                preferences.Mouse = updatedTuning;
                preferences.Performance.ClickScanRateHz = tuning.ClickScanRateHz;
                DevicePreferencesStore.Save(Model.Id, preferences);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    /// <summary>Write a 64-byte config frame through the paired mouse channel.</summary>
    private bool SendConfig(byte[] frame, CancellationToken ct)
    {
        if (!WaitForCanSend()) return false;
        ct.ThrowIfCancellationRequested();
        if (!_transport.SetFeature(RongYuanProtocol.SelectDongleTarget(5))) return false;
        Wait(ct, 20);
        if (!_transport.SetFeature(frame)) return false;
        Wait(ct, 100);
        var ack = _transport.ReadAck(150);
        if (ack.Length >= 3 && ack[1] == 0x0F)
            return ack[2] == 0x01;
        return true;
    }

    private bool WriteConfigWithRetry(byte[] frame, string operation, CancellationToken ct)
    {
        EnsureM2HardwareWriteAllowed();
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (SendConfig(frame, ct))
            {
                Log($"{operation} ok attempt={attempt}");
                return true;
            }
            Log($"{operation} retry attempt={attempt}");
            Wait(ct, 180);
        }
        Log($"{operation} failed");
        return false;
    }

    /// <summary>
    /// Mirror the web driver's ___check24GIsCanSend: poll until the mouse
    /// channel reports isCanSend, up to five 100 ms attempts. Writing while the
    /// receiver is busy is what wedges it.
    /// </summary>
    private bool WaitForCanSend()
    {
        for (var i = 0; i < 5; i++)
        {
            Thread.Sleep(100);
            var st = Poll();
            if (st.MouseCanSend) return true;
        }
        return false;
    }

    /// <summary>
    /// Forward a 9-byte CommonMSCH585 command to the paired mouse through the
    /// receiver. The receiver must report isCanSend before 0xF6 is issued.
    /// </summary>
    private bool SendMouseCommand(byte[] command, CancellationToken ct)
    {
        if (!WaitForCanSend()) return false;
        ct.ThrowIfCancellationRequested();
        if (!_transport.SetFeature(RongYuanProtocol.SelectDongleTarget(5))) return false;
        Wait(ct, 20);
        if (!_transport.SetFeature(command)) return false;
        Wait(ct, 120);
        Log($"mouse command {Convert.ToHexString(command.AsSpan(0, 3))}");
        return true;
    }

    /// <summary>
    /// The receiver stops answering config commands after heavy traffic and
    /// needs a physical re-plug. Probe F1 so the UI can report that instead
    /// of failing silently.
    /// </summary>
    public bool IsResponsive()
    {
        if (!_hardwareCommandGate.Wait(0))
            return false;
        try
        {
            if (Model.Protocol == "legacy64")
            {
                var reply = _transport.ExchangeOutputReport(RongYuanProtocol.Legacy64Poll(), 300);
                return RongYuanProtocol.ParseLegacy64Status(reply).IsValid;
            }

            _transport.SetFeature(RongYuanProtocol.ReadDongleId());
            Thread.Sleep(50);
            var r = _transport.GetFeature(0);
            return r.Length > 1 && r[0] == 0xF1;
        }
        catch
        {
            return false;
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    private void WriteDpiState(
        IReadOnlyList<DpiSlot> slots,
        int currentIndex,
        CancellationToken ct,
        int? editIndex = null)
    {
        var dpi = slots.Select(item => (ushort)Math.Clamp(item.Value, 50, Model.MaxDpi)).ToArray();
        if (Model.Protocol == "legacy64")
        {
            if (!WaitForCanSend())
                throw new IOException("DPI 写入失败：接收器当前不接受配置。");
            var targetIndex = Math.Clamp(editIndex ?? currentIndex, 0, Math.Max(0, dpi.Length - 1));
            WriteLegacyDpiIndex(targetIndex, dpi.ElementAtOrDefault(targetIndex), dpi.Length, ct);
            if (targetIndex != currentIndex)
            {
                // Writing a non-active slot temporarily selects it on this
                // protocol, so immediately restore the user's active slot.
                WriteLegacyDpiIndex(currentIndex, dpi.ElementAtOrDefault(currentIndex), dpi.Length, ct);
            }
            var legacyStatus = Poll();
            Log(
                $"legacy dpi ok edit={targetIndex} active={currentIndex} " +
                $"online={legacyStatus.IsMouseOnline}");
            return;
        }

        var colors = new byte[24];
        for (var i = 0; i < Math.Min(8, slots.Count); i++)
        {
            colors[i * 3] = slots[i].Color.R;
            colors[i * 3 + 1] = slots[i].Color.G;
            colors[i * 3 + 2] = slots[i].Color.B;
        }

        var preferences = DevicePreferencesStore.Get(Model.Id);
        var profile = (byte)Math.Clamp(preferences.Dpi.ProfileIndex, 0, 7);
        var frame = RongYuanProtocol.WriteDpi(dpi, currentIndex, profile, colors);
        if (!WriteConfigWithRetry(frame, "dpi", ct))
            throw new IOException("DPI 写入失败，接收器仍无响应，请重新插拔后重试。");

        // Record the active slot for diagnostics. A stale poll must not turn
        // an acknowledged configuration write into a false failure.
        var status = Poll();
        Log($"dpi status mode={status.Mode} requested={currentIndex} profile={profile}");
    }

    private void WriteLegacyDpiIndex(int index, ushort value, int count, CancellationToken ct)
    {
        SendLegacy64Feature(
            RongYuanProtocol.Legacy64BeginConfig(),
            "begin DPI config",
            ct);
        SendLegacy64Feature(
            RongYuanProtocol.Legacy64Dpi(count, index, value),
            $"set DPI {index + 1}",
            ct,
            checkCanSend: false);
    }

    private void SendLegacy64Feature(
        byte[] report,
        string operation,
        CancellationToken ct,
        bool checkCanSend = true)
    {
        EnsureM2HardwareWriteAllowed();
        if (checkCanSend && !WaitForCanSend())
            throw new IOException($"{operation} failed: receiver is not ready.");
        if (!_transport.ExchangeLegacy64Feature(report, out var reply))
        {
            var detail = _transport.LastLegacy64FeatureError;
            throw new IOException(
                string.IsNullOrWhiteSpace(detail)
                    ? $"{operation} failed: receiver returned no ACK."
                    : $"{operation} failed: {detail}");
        }
        Wait(ct, 80);
        Log(
            $"{operation} ack={Convert.ToHexString(reply.AsSpan(0, Math.Min(12, reply.Length)))}");
    }

    private void SaveDpiPreferences(IReadOnlyList<DpiSlot> slots, int currentIndex)
    {
        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Dpi.CurrentIndex = Math.Clamp(currentIndex, 0, Math.Max(0, slots.Count - 1));
        preferences.Dpi.Slots = slots.Select(slot => new DpiSlotPreference
        {
            Value = slot.Value,
            Red = slot.Color.R,
            Green = slot.Color.G,
            Blue = slot.Color.B,
        }).ToList();
        DevicePreferencesStore.Save(Model.Id, preferences);
    }

    public async Task SetKeyBindingAsync(string keyId, string function, CancellationToken ct = default)
    {
        if (Model.Protocol == "legacy64")
            throw new NotSupportedException(Legacy64KeyWriteDisabledMessage);
        if (_state == null) throw new InvalidOperationException("设备尚未连接。");
        if (!RongYuanBindingCodec.TryGetMatrixIndex(keyId, out var matrixIndex))
            throw new NotSupportedException("当前按键不支持自定义。");

        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Macros = NormalizeMacroSlots(preferences.Macros);
        if (!RongYuanBindingCodec.TryEncode(
                function,
                preferences.Macros,
                out var target,
                out var error))
            throw new InvalidOperationException(error);

        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var frame = RongYuanProtocol.SetKeyBinding(matrixIndex, target);
                if (!WriteConfigWithRetry(frame, $"key:{keyId}", ct))
                    throw new IOException("按键配置写入失败，请重试或重新插拔接收器。");

                var keys = _state.Keys.Select(key => key.KeyId == keyId
                    ? key with { Function = function }
                    : key).ToList();
                _state = _state with { Keys = keys };
                preferences.KeyBindings[keyId] = function;
                DevicePreferencesStore.Save(Model.Id, preferences);
                StateChanged?.Invoke(this, _state);
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public async Task<string> WriteSideKeyOnceAsync(
        string keyId,
        string function,
        CancellationToken ct = default)
    {
        if (Model.Id != DeviceModel.M2Pro.Id || Model.Protocol != "legacy64")
            throw new NotSupportedException("安全侧键写入仅适用于 M2 Pro。");
        if (!IsSideKeyWriteEnabled)
            throw new NotSupportedException("请先在“设置”中启用 M2 Pro 实验性安全侧键写入。");
        if (IsSideKeyWriteLocked)
            throw new InvalidOperationException(
                "M2 Pro 安全写入已锁定。请断开接收器，使用官方驱动恢复后，" +
                "再在“设置”中清除安全写入锁。");
        if (keyId is not ("side1" or "side2"))
            throw new NotSupportedException("M2 Pro 安全模式只允许写入前进键或后退键。");
        if (_state == null)
            throw new InvalidOperationException("设备尚未连接。");

        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Macros = NormalizeMacroSlots(preferences.Macros);
        if (!M2ProSafeKeyPolicy.TryEncode(
                function,
                preferences.Macros,
                out var target,
                out var error))
            throw new InvalidOperationException(error);
        if (!RongYuanBindingCodec.TryGetLegacy64MatrixIndex(keyId, out var matrixIndex))
            throw new NotSupportedException("当前侧键没有可用的硬件槽位。");

        var previousFunction =
            _state.Keys.FirstOrDefault(key => key.KeyId == keyId)?.Function ?? "未知";
        var beginFrame = RongYuanProtocol.Legacy64BeginConfig();
        var keyFrame = RongYuanProtocol.Legacy64KeyBinding(matrixIndex, target);
        ValidateSafeSideKeyFrames(
            keyId,
            matrixIndex,
            target,
            beginFrame,
            keyFrame);

        await _hardwareCommandGate.WaitAsync(ct);
        M2ProKeyWriteJournal? journal = null;
        var hardwareAttemptStarted = false;
        var beginRejectedByDevice = false;
        try
        {
            if (!IsSideKeyWriteEnabled)
                throw new NotSupportedException(
                    "M2 Pro 实验性安全侧键写入已在操作期间关闭。");
            if (IsSideKeyWriteLocked)
                throw new InvalidOperationException(
                    "M2 Pro 安全写入已锁定，本次操作已取消。");
            if (HasConflictingDriverProcess())
                throw new IOException(
                    "检测到 Valkyrie 官方驱动进程正在运行。为避免争抢 HID，尚未发送任何写入帧。");
            journal = M2ProKeyWriteJournal.Create(
                Model.Id,
                keyId,
                function,
                previousFunction,
                target,
                beginFrame,
                keyFrame);
            var activeJournal = journal;
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (!WaitForCanSend())
                    throw new IOException("M2 Pro 接收器当前不接受配置，尚未发送按键帧。");

                activeJournal.Advance("begin-sending");
                ct.ThrowIfCancellationRequested();
                hardwareAttemptStarted = true;
                try
                {
                    ExchangeLegacy64CommandOnce(
                        beginFrame,
                        "begin safe side-key write");
                }
                catch (Legacy64CommandRejectedException)
                {
                    beginRejectedByDevice = true;
                    throw;
                }
                activeJournal.Advance("begin-acknowledged");
                Wait(ct, 80);

                ct.ThrowIfCancellationRequested();
                activeJournal.Advance("frame-sending");
                ExchangeLegacy64CommandOnce(
                    keyFrame,
                    $"safe side-key write {keyId} matrix={matrixIndex}");
                activeJournal.Advance("frame-acknowledged");

                var status = Poll();
                if (!status.IsValid)
                    throw new IOException(
                        "按键 ACK 已通过，但接收器随后未返回有效状态；已按失败锁定。");

                var keys = _state.Keys.Select(key => key.KeyId == keyId
                    ? key with { Function = function }
                    : key).ToList();
                _state = _state with { Keys = keys };
                preferences.KeyBindings[keyId] = function;
                DevicePreferencesStore.Save(Model.Id, preferences);
                activeJournal.Advance("completed");
                try { StateChanged?.Invoke(this, _state); }
                catch (Exception ex)
                {
                    Log($"safe side-key state notification failed: {ex.GetType().Name}: {ex.Message}");
                }
                Log(
                    $"safe side-key ok id={keyId} matrix={matrixIndex} " +
                    $"target={Convert.ToHexString(target)} journal={activeJournal.FileName}");
            }, ct);
            return activeJournal.Path;
        }
        catch (Exception ex)
        {
            if (journal == null)
                throw;
            if (hardwareAttemptStarted && !beginRejectedByDevice)
            {
                _safeSideKeyWriteFaulted = true;
                try
                {
                    journal.Advance(
                        "faulted",
                        $"{ex.GetType().Name}: {ex.Message}");
                }
                catch
                {
                }
                Log(
                    $"safe side-key FAULT id={keyId} matrix={matrixIndex} " +
                    $"{ex.GetType().Name}: {ex.Message} journal={journal.FileName}");
                throw new IOException(
                    "M2 Pro 安全写入未完成，已锁定全部 M2 硬件写入。" +
                    "请断开接收器并使用官方驱动恢复，详细记录见：" +
                    journal.Path,
                    ex);
            }

            try { journal.Advance("aborted", $"{ex.GetType().Name}: {ex.Message}"); }
            catch { }
            Log(
                $"safe side-key aborted id={keyId} {ex.GetType().Name}: {ex.Message} " +
                $"journal={journal.FileName}");
            if (beginRejectedByDevice)
            {
                throw new IOException(
                    "接收器拒绝了配置开始帧；本次未发送按键帧，也未修改侧键映射。" +
                    "请唤醒鼠标或重新连接接收器后重试。" +
                    $"详情：{ex.Message}",
                    ex);
            }
            throw;
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public bool ResetSideKeyWriteLock()
    {
        if (Model.Id != DeviceModel.M2Pro.Id)
            return false;
        if (!_hardwareCommandGate.Wait(0))
            return false;
        try
        {
            if (!M2ProKeyWriteJournal.AbandonUnresolved(
                    Model.Id,
                    "用户确认已使用官方驱动恢复并清除安全写入锁。"))
                return false;
            _safeSideKeyWriteFaulted = false;
            return true;
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    private byte[] ExchangeLegacy64CommandOnce(byte[] frame, string operation)
    {
        if (!_transport.ExchangeLegacy64Feature(frame, out var reply))
        {
            var detail = _transport.LastLegacy64FeatureError;
            throw new IOException(
                string.IsNullOrWhiteSpace(detail)
                    ? $"{operation} failed: receiver returned no ACK."
                    : $"{operation} failed: {detail}");
        }
        var ackHex = Convert.ToHexString(
            reply.AsSpan(0, Math.Min(12, reply.Length)));
        if (!RongYuanProtocol.TryValidateLegacy64CommandAck(
                frame,
                reply,
                out var ackError))
        {
            Log(
                $"{operation} REJECTED request={Convert.ToHexString(frame.AsSpan(0, 11))} " +
                $"ack={ackHex} error={ackError}");
            if (RongYuanProtocol.TryGetLegacy64AckStatus(reply, out var status) &&
                status != 0)
            {
                var statusText = status switch
                {
                    1 or 2 => "接收器忙、休眠或暂未就绪",
                    _ => $"接收器返回未知状态 {status}",
                };
                throw new Legacy64CommandRejectedException(
                    $"{operation} failed: {statusText}；ACK={ackHex}。",
                    status);
            }
            throw new IOException($"{operation} failed: {ackError} ACK={ackHex}.");
        }
        Log(
            $"{operation} request={Convert.ToHexString(frame.AsSpan(0, 11))} " +
            $"ack={ackHex}");
        return reply;
    }

    private sealed class Legacy64CommandRejectedException : IOException
    {
        public Legacy64CommandRejectedException(string message, byte status)
            : base(message)
        {
            Status = status;
        }

        public byte Status { get; }
    }

    private static void ValidateSafeSideKeyFrames(
        string keyId,
        int matrixIndex,
        ReadOnlySpan<byte> target,
        ReadOnlySpan<byte> beginFrame,
        ReadOnlySpan<byte> keyFrame)
    {
        var expectedMatrixIndex = keyId switch
        {
            "side1" => 4,
            "side2" => 3,
            _ => -1,
        };
        if (expectedMatrixIndex < 0 || matrixIndex != expectedMatrixIndex)
            throw new InvalidOperationException("M2 Pro 安全写入的侧键槽位不匹配。");
        if (target.Length != 4 || (target[0] & 0x80) != 0)
            throw new InvalidOperationException("M2 Pro 安全写入目标字节未通过校验。");
        if (beginFrame.Length < 5 || beginFrame[4] != 0x01)
            throw new InvalidOperationException("M2 Pro 配置开始帧未通过校验。");
        if (keyFrame.Length < 11 ||
            keyFrame[0] != 0x03 ||
            keyFrame[4] != 0x20 ||
            keyFrame[6] != matrixIndex * 4)
            throw new InvalidOperationException("M2 Pro 按键帧头或槽位未通过校验。");
        for (var index = 0; index < target.Length; index++)
        {
            if (keyFrame[7 + index] != target[index])
                throw new InvalidOperationException("M2 Pro 按键帧目标字节未通过校验。");
        }
    }

    private static bool HasConflictingDriverProcess()
    {
        try
        {
            foreach (var process in System.Diagnostics.Process.GetProcesses())
            {
                using (process)
                {
                    string name;
                    try { name = process.ProcessName; }
                    catch { continue; }
                    if (ConflictingDriverProcesses.Contains(name))
                        return true;
                }
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    private void EnsureM2HardwareWriteAllowed()
    {
        if (Model.Id != DeviceModel.M2Pro.Id ||
            Model.Protocol != "legacy64")
            return;
        if (IsSideKeyWriteLocked)
            throw new InvalidOperationException(
                "M2 Pro 安全写入已锁定，所有 M2 硬件写入均已阻止。" +
                "请断开接收器并使用官方驱动恢复，再在“设置”中清除安全锁。");
    }

    public Task SetLightAsync(LightState state, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetScreenAsync(ScreenState state, CancellationToken ct = default)
    {
        if (_state != null)
        {
            _state = _state with { Screen = state };
            StateChanged?.Invoke(this, _state);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Push one RGB565 frame to the receiver screen.
    /// </summary>
    public Task PushFrameAsync(byte[] rgba565, int width, int height, CancellationToken ct = default) =>
        PushAnimationAsync([rgba565], width, height, 0, null, ct);

    /// <summary>
    /// Upload a static image or animation using the same wire format as the
    /// web driver. The receiver stores the frames and plays them using the
    /// supplied delay; callers do not need to stream every frame in real time.
    /// </summary>
    public async Task PushAnimationAsync(
        IReadOnlyList<byte[]> rgba565Frames,
        int width,
        int height,
        int frameDelayMs,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (rgba565Frames.Count is < 1 or > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(rgba565Frames), "屏幕帧数必须在 1 到 255 之间。");
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "屏幕尺寸必须大于零。");

        var expectedLength = checked(width * height * 2);
        if (rgba565Frames.Any(frame => frame.Length != expectedLength))
            throw new ArgumentException($"RGB565 帧长度必须为 {expectedLength} 字节。", nameof(rgba565Frames));
        if (!IsConnected)
            throw new IOException("接收器已断开。");

        var frames = rgba565Frames.ToArray();
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() => SendScreenFrames(frames, width, height, frameDelayMs, progress, ct), ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    private void SendScreenFrames(
        IReadOnlyList<byte[]> frames,
        int width,
        int height,
        int frameDelayMs,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        EnsureM2HardwareWriteAllowed();
        var delay = Math.Clamp(frameDelayMs, 0, byte.MaxValue);
        if (Model.Protocol == "legacy64")
        {
            SendLegacy64ScreenFrames(frames, width, height, delay, progress, ct);
            return;
        }

        var dataLength = checked(width * height * 2);
        var query = RongYuanProtocol.ScreenQuery(
            frames.Count, 0, delay, 0, 0, width, height, dataLength);

        if (!WaitForScreenReady(query, ct))
        {
            Log($"screen query timeout {width}x{height} frames={frames.Count}");
            throw new IOException("屏幕未进入接收状态，请重新插拔接收器后重试。");
        }

        for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var frame = frames[frameIndex];
            var chunkCount = (frame.Length + RongYuanProtocol.ScreenPayloadLength - 1)
                / RongYuanProtocol.ScreenPayloadLength;

            for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var offset = chunkIndex * RongYuanProtocol.ScreenPayloadLength;
                var report = RongYuanProtocol.ScreenChunk(
                    frames.Count, frameIndex, delay, chunkIndex, frame.AsSpan(offset));

                // The web driver waits 5 ms before each 64-byte feature write.
                Wait(ct, 5);
                if (!_transport.SetFeature(report))
                    throw new IOException($"屏幕数据写入失败（帧 {frameIndex + 1}/{frames.Count}，块 {chunkIndex + 1}/{chunkCount}）。");

                progress?.Report(
                    (frameIndex + ((chunkIndex + 1.0) / chunkCount)) / frames.Count);
            }
        }

        progress?.Report(1);
        Log($"screen upload ok {width}x{height} frames={frames.Count} delay={delay} bytes={frames.Count * dataLength}");
    }

    private void SendLegacy64ScreenFrames(
        IReadOnlyList<byte[]> frames,
        int width,
        int height,
        int delay,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!_transport.WriteOutputReport(
                RongYuanProtocol.Legacy64ScreenStart(frames.Count, delay)))
            throw new IOException("屏幕未进入接收状态，请重新插拔接收器后重试。");

        Wait(ct, 80);
        try
        {
            for (var frameIndex = 0; frameIndex < frames.Count; frameIndex++)
            {
                var frame = frames[frameIndex];
                var chunkCount =
                    (frame.Length + RongYuanProtocol.ScreenPayloadLength - 1) /
                    RongYuanProtocol.ScreenPayloadLength;
                for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
                {
                    ct.ThrowIfCancellationRequested();
                    var offset = chunkIndex * RongYuanProtocol.ScreenPayloadLength;
                    var chunk = RongYuanProtocol.Legacy64ScreenChunk(
                        frameIndex,
                        chunkIndex,
                        frame.AsSpan(offset));
                    if (!_transport.WriteOutputReport(chunk))
                        throw new IOException(
                            $"屏幕数据写入失败（帧 {frameIndex + 1}/{frames.Count}，" +
                            $"块 {chunkIndex + 1}/{chunkCount}）。");
                    progress?.Report(
                        (frameIndex + ((chunkIndex + 1.0) / chunkCount)) / frames.Count);
                    Wait(ct, 2);
                }
            }

            if (!_transport.WriteOutputReport(
                    RongYuanProtocol.Legacy64ScreenFinish(frames.Count, delay)))
                throw new IOException("屏幕写入完成命令发送失败。");
            progress?.Report(1);
            Log(
                $"legacy screen upload ok {width}x{height} " +
                $"frames={frames.Count} delay={delay}");
        }
        catch
        {
            _transport.WriteOutputReport(
                RongYuanProtocol.Legacy64ScreenCancel(frames.Count, delay));
            throw;
        }
    }

    private bool WaitForScreenReady(byte[] query, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            Wait(ct, 100);
            Wait(ct, 10);
            if (!_transport.SetFeature(query)) continue;

            Wait(ct, 100);
            var reply = _transport.GetFeature(0);
            Log($"screen query attempt={attempt + 1} reply={Convert.ToHexString(reply.AsSpan(0, Math.Min(12, reply.Length)))}");
            if (RongYuanProtocol.IsScreenReady(reply))
            {
                Wait(ct, 100);
                return true;
            }
        }

        return false;
    }

    public Task SyncScreenClockAsync(CancellationToken ct = default) =>
        Model.Protocol == "legacy64"
            ? SendLegacy64OutputAsync(RongYuanProtocol.Legacy64Clock(DateTime.Now), "sync screen clock", ct)
            : SendScreenControlAsync(RongYuanProtocol.OledClock(DateTime.Now), "sync screen clock", ct);

    private async Task SendLegacy64OutputAsync(byte[] report, string operation, CancellationToken ct)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await SendLegacy64OutputCoreAsync(report, operation, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    private Task SendLegacy64OutputCoreAsync(
        byte[] report,
        string operation,
        CancellationToken ct) =>
        Task.Run(() =>
        {
            EnsureM2HardwareWriteAllowed();
            var sent = false;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                sent |= _transport.WriteOutputReport(report);
                Wait(ct, 100);
            }
            if (!sent)
                throw new IOException($"接收器命令发送失败：{operation}");
            Log($"{operation} ok");
        }, ct);

    public Task SetScreenMenuAsync(bool enabled, byte interval = 1, CancellationToken ct = default) =>
        Model.Protocol == "legacy64"
            ? SetScreenModeAsync(enabled ? (byte)1 : (byte)0, ct)
            : SendScreenControlAsync(RongYuanProtocol.ScreenMenu(enabled, interval), "set screen menu", ct);

    public async Task SetScreenModeAsync(byte mode, CancellationToken ct = default)
    {
        if (Model.Protocol != "legacy64")
            throw new NotSupportedException("当前设备不使用 M2 Pro 屏幕内容模式协议。");
        var normalizedMode = (byte)Math.Clamp((int)mode, 0, 1);
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            if (normalizedMode == 0)
            {
                // The clock renderer consumes the B1 payload when the mode is
                // initialized. Sending B1 after B2=0 leaves the frozen image on
                // screen; refresh the time before switching back.
                await SendLegacy64OutputCoreAsync(
                    RongYuanProtocol.Legacy64Clock(DateTime.Now),
                    "prepare clock before screen switch",
                    ct);
                await Task.Delay(200, ct);
            }
            await SendLegacy64OutputCoreAsync(
                RongYuanProtocol.Legacy64ScreenSwitch(normalizedMode),
                $"set screen mode {normalizedMode}",
                ct);
            if (_state != null)
            {
                _state = _state with
                {
                    Screen = _state.Screen with
                    {
                        Mode = normalizedMode == 0 ? ScreenMode.Clock : ScreenMode.Image,
                    },
                };
                StateChanged?.Invoke(this, _state);
            }
            var preferences = DevicePreferencesStore.Get(Model.Id);
            preferences.Screen.Legacy64ScreenMode = normalizedMode;
            DevicePreferencesStore.Save(Model.Id, preferences);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    public Task EraseScreenAsync(CancellationToken ct = default) =>
        SendScreenControlAsync(RongYuanProtocol.FlashChipErase(), "erase screen flash", ct);

    private async Task SendScreenControlAsync(byte[] report, string operation, CancellationToken ct)
    {
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            EnsureM2HardwareWriteAllowed();
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (!_transport.SetFeature(report))
                    throw new IOException($"接收器命令发送失败：{operation}");
                Log($"{operation} ok");
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
    }

    private static void Wait(CancellationToken ct, int milliseconds)
    {
        if (milliseconds > 0 && ct.WaitHandle.WaitOne(milliseconds))
            ct.ThrowIfCancellationRequested();
    }

    private void LogPoll(string message)
    {
        if (string.Equals(_lastPollLog, message, StringComparison.Ordinal))
            return;
        _lastPollLog = message;
        Log(message);
    }

    private static void Log(string message)
    {
        lock (LogFileGate)
        {
            try
            {
                var path = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(),
                    "vkdriver-hid.log");
                var file = new System.IO.FileInfo(path);
                if (file.Exists && file.Length >= MaxLogBytes)
                {
                    System.IO.File.Move(
                        path,
                        path + ".1",
                        overwrite: true);
                }
                System.IO.File.AppendAllText(
                    path,
                    $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
            catch
            {
            }
        }
    }

    public Task<IReadOnlyList<Macro>> GetMacrosAsync(CancellationToken ct = default)
    {
        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Macros = NormalizeMacroSlots(preferences.Macros);
        DevicePreferencesStore.Save(Model.Id, preferences);
        return Task.FromResult<IReadOnlyList<Macro>>(preferences.Macros.ToList());
    }

    public async Task SaveMacroAsync(Macro macro, CancellationToken ct = default)
    {
        var preferences = DevicePreferencesStore.Get(Model.Id);
        var index = preferences.Macros.FindIndex(item => item.Id == macro.Id);
        if (index >= 0) preferences.Macros[index] = macro;
        else preferences.Macros.Add(macro);
        preferences.Macros = NormalizeMacroSlots(preferences.Macros);
        macro = preferences.Macros.First(item => item.Id == macro.Id);
        if (macro.Slot is < 0 or >= 50)
            throw new InvalidOperationException("设备最多保存 50 个宏，请先删除不再使用的宏。");

        var payload = RongYuanMacroCodec.Encode(macro);
        var chunkCount = RongYuanMacroCodec.GetChunkCount(payload);
        await _hardwareCommandGate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
                {
                    ct.ThrowIfCancellationRequested();
                    var start = chunkIndex * RongYuanMacroCodec.ChunkLength;
                    var data = payload.AsSpan(start, RongYuanMacroCodec.ChunkLength);
                    var frame = RongYuanProtocol.SetMacroChunk(
                        macro.Slot,
                        chunkIndex,
                        chunkIndex == chunkCount - 1,
                        data);
                    if (!WriteConfigWithRetry(frame, $"macro:{macro.Slot}:{chunkIndex + 1}/{chunkCount}", ct))
                        throw new IOException($"宏“{macro.Name}”写入失败，请重试。");
                }
                Log($"macro save ok slot={macro.Slot} name={macro.Name} chunks={chunkCount}");
            }, ct);
        }
        finally
        {
            _hardwareCommandGate.Release();
        }
        DevicePreferencesStore.Save(Model.Id, preferences);
    }

    private static List<Macro> NormalizeMacroSlots(IReadOnlyList<Macro> macros)
    {
        var used = new HashSet<int>();
        var result = new List<Macro>(macros.Count);
        foreach (var macro in macros)
        {
            var slot = macro.Slot;
            if (slot is < 0 or >= 50 || used.Contains(slot))
            {
                slot = Enumerable.Range(0, 50).FirstOrDefault(candidate => !used.Contains(candidate), -1);
            }
            if (slot < 0)
            {
                result.Add(macro);
                continue;
            }
            used.Add(slot);
            result.Add(macro with { Slot = slot });
        }
        return result;
    }

    public Task DeleteMacroAsync(string macroId, CancellationToken ct = default)
    {
        var preferences = DevicePreferencesStore.Get(Model.Id);
        preferences.Macros.RemoveAll(macro => macro.Id == macroId);
        DevicePreferencesStore.Save(Model.Id, preferences);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        _statusPollTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _statusPollTimer.Dispose();
        ConnectionChanged?.Invoke(this, false);
        _transport.Dispose();
        return Task.CompletedTask;
    }
}

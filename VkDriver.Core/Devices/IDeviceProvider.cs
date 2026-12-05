namespace VkDriver.Core.Devices;

public interface IDeviceProvider
{
    DeviceModel Model { get; }
    bool IsConnected { get; }
    DeviceState? CachedState { get; }
    event EventHandler<DeviceState>? StateChanged;
    event EventHandler<bool>? ConnectionChanged;
    Task<DeviceState> ReadStateAsync(CancellationToken ct = default);
    Task SetDpiAsync(int index, int value, CancellationToken ct = default);
    Task SetDpiColorAsync(int index, (byte R, byte G, byte B) color, CancellationToken ct = default);
    Task SetCurrentDpiAsync(int index, CancellationToken ct = default);
    Task SetReportRateAsync(int rateHz, CancellationToken ct = default);
    Task SetMouseTuningAsync(MouseTuning tuning, CancellationToken ct = default);
    Task SetKeyBindingAsync(string keyId, string function, CancellationToken ct = default);
    Task SetLightAsync(LightState state, CancellationToken ct = default);
    Task SetScreenAsync(ScreenState state, CancellationToken ct = default);
    Task PushFrameAsync(byte[] rgba, int width, int height, CancellationToken ct = default);
    Task<IReadOnlyList<Macro>> GetMacrosAsync(CancellationToken ct = default);
    Task SaveMacroAsync(Macro macro, CancellationToken ct = default);
    Task DeleteMacroAsync(string macroId, CancellationToken ct = default);
    Task DisconnectAsync();
}

/// <summary>Fast status snapshot for overview and performance surfaces.</summary>
public interface IDeviceSummaryProvider
{
    Task<DeviceState> ReadSummaryAsync(CancellationToken ct = default);
}

public interface IScreenClockProvider
{
    Task SyncScreenClockAsync(CancellationToken ct = default);
}

public interface IM2ProSideKeyWriter
{
    bool IsSideKeyWriteEnabled { get; }
    bool IsSideKeyWriteLocked { get; }
    Task<string> WriteSideKeyOnceAsync(
        string keyId,
        string function,
        CancellationToken ct = default);
    bool ResetSideKeyWriteLock();
}

/// <summary>Extra surface for Hall-effect (magnetic switch) keyboards.</summary>
public interface IMagneticKeyboard
{
    /// <summary>Per-key travel settings in 0.1 mm units.</summary>
    IReadOnlyList<KeyTravel> Travel { get; }

    /// <summary>Rapid trigger: fire again while the key is still held down.</summary>
    bool RapidTrigger { get; }

    /// <summary>Dead zone in 0.01 mm units.</summary>
    int DeadZone { get; }

    Task SetTravelAsync(string keyId, double pressMm, double releaseMm, CancellationToken ct = default);
    Task SetRapidTriggerAsync(bool enabled, CancellationToken ct = default);
    Task SetDeadZoneAsync(double mm, CancellationToken ct = default);
    Task CalibrateAsync(IProgress<int>? progress = null, CancellationToken ct = default);
}

/// <summary>Verified configuration surface for RY5088 matrix keyboards.</summary>
public interface IKeyboardProvider
{
    event EventHandler<MagneticTestReading>? MagneticTestReading;

    Task SelectLayerAsync(int layer, CancellationToken ct = default);

    Task ApplyKeyBindingAsync(
        string keyId,
        string function,
        int layer = 0,
        bool fnLayer = false,
        string system = "win",
        CancellationToken ct = default);

    Task<DeviceState> ApplyKeyBindingsAsync(
        IReadOnlyList<KeyBindingWrite> bindings,
        IProgress<int>? progress = null,
        CancellationToken ct = default);

    Task ResetKeyBindingAsync(
        string keyId,
        int layer = 0,
        bool fnLayer = false,
        string system = "win",
        CancellationToken ct = default);

    Task SetMagneticKeysAsync(
        IReadOnlyCollection<string> keyIds,
        MagneticKeyPatch patch,
        CancellationToken ct = default);

    Task SetMagneticConfigurationAsync(
        IReadOnlyCollection<MagneticKeyState> keys,
        CancellationToken ct = default);

    Task SetAxleTypeAsync(
        IReadOnlyCollection<string> keyIds,
        string axleType,
        CancellationToken ct = default);

    Task SetKeyboardOptionsAsync(
        bool? antiMistouch = null,
        int? rtStabPercent = null,
        bool? wasdSwap = null,
        bool? lockWin = null,
        string? system = null,
        CancellationToken ct = default);

    Task SetSleepTimeAsync(
        int? minutes24G,
        int? minutesBluetooth,
        int? deepMinutes24G = null,
        int? deepMinutesBluetooth = null,
        CancellationToken ct = default);

    Task SetDebounceAsync(int debounce, CancellationToken ct = default);

    Task SetPerKeyLightAsync(
        int layer,
        IReadOnlyDictionary<string, (byte R, byte G, byte B)> colors,
        int brightnessPercent,
        int speed,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, (byte R, byte G, byte B)>> ReadPerKeyLightAsync(
        int layer,
        CancellationToken ct = default);

    Task SetAdvancedKeyAsync(
        AdvancedKeyDefinition definition,
        CancellationToken ct = default);

    Task<IReadOnlyList<AdvancedKeyDefinition>> ReadAdvancedKeysAsync(
        int layer = 0,
        CancellationToken ct = default);

    Task SetMagneticTestReportingAsync(bool enabled, CancellationToken ct = default);
}

public sealed record KeyTravel(string KeyId, string DisplayName, double PressMm, double ReleaseMm);

public sealed record KeyBindingWrite(
    string KeyId,
    string Function,
    int Layer,
    bool FnLayer,
    string System);

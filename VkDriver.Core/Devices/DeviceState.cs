namespace VkDriver.Core.Devices;

public sealed record DpiSlot(int Index, int Value, (byte R, byte G, byte B) Color, bool IsCurrent);

public sealed record KeyBinding(string KeyId, string DisplayName, string Function, bool IsReadOnly);

public sealed record LightState(string Mode, (byte R, byte G, byte B) Color, int Brightness, int Speed)
{
    public bool Dazzle { get; init; }
}

public sealed record ScreenState(ScreenMode Mode, int Brightness, bool IsLiveSync);

public sealed record KeyboardSettings(
    int CurrentLayer,
    string System,
    bool AntiMistouch,
    int RtStabPercent,
    bool WasdSwap,
    bool LockWin,
    int Sleep24GMinutes,
    int SleepBluetoothMinutes,
    int DeepSleep24GMinutes,
    int DeepSleepBluetoothMinutes,
    int Debounce,
    int ReportRate)
{
    public static readonly KeyboardSettings Default = new(
        CurrentLayer: 0,
        System: "win",
        AntiMistouch: false,
        RtStabPercent: 0,
        WasdSwap: false,
        LockWin: false,
        Sleep24GMinutes: 180,
        SleepBluetoothMinutes: 180,
        DeepSleep24GMinutes: 1680,
        DeepSleepBluetoothMinutes: 1680,
        Debounce: 3,
        ReportRate: 8000);
}

public sealed record MagneticKeyState(
    string KeyId,
    string DisplayName,
    string AxleType,
    bool RapidTrigger,
    double PressMm,
    double ReleaseMm,
    double RapidPressMm,
    double RapidReleaseMm,
    double TopDeadZoneMm,
    double BottomDeadZoneMm)
{
    /// <summary>
    /// UI-only preference for separate press/release rapid-trigger distances.
    /// Null means legacy data; the page infers the mode from unequal values.
    /// </summary>
    public bool? SeparateRapidTrigger { get; init; }
}

public sealed record MagneticKeyPatch(
    bool? RapidTrigger = null,
    double? PressMm = null,
    double? ReleaseMm = null,
    double? RapidPressMm = null,
    double? RapidReleaseMm = null,
    double? TopDeadZoneMm = null,
    double? BottomDeadZoneMm = null,
    string? AxleType = null);

public enum AdvancedKeyMode
{
    Dks,
    Mt,
    TglHold,
    TglToggle,
    Snap,
}

public sealed record AdvancedKeyDefinition(
    string KeyId,
    int Layer,
    AdvancedKeyMode Mode,
    IReadOnlyList<string> Targets,
    int HoldMilliseconds = 200,
    string? SecondKeyId = null,
    double DynamicTravelMm = 0.7,
    IReadOnlyList<byte>? DksTriggerModes = null);

public sealed record MagneticTestReading(
    double TravelMm,
    int KeyIndex,
    IReadOnlyList<byte> RawReport);

public sealed record MouseTuning(
    int ClickScanRateHz,
    bool SensorFps20000,
    string SensorMode,
    bool GlassMode,
    int SensorAngle,
    int LiftOffDistanceIndex,
    bool AngleSnap,
    bool RippleCorrection,
    bool MotionSync,
    bool SleepEnabled,
    int Sleep24GSeconds,
    int SleepBtSeconds,
    int Debounce,
    bool FastTap)
{
    public int Legacy64SensorFlags { get; init; } = 16;
    public bool Legacy64Esports { get; init; }
    public int Legacy64SensorMode { get; init; }

    public static readonly MouseTuning Default = new(
        ClickScanRateHz: 1000,
        SensorFps20000: false,
        SensorMode: "游戏发烧",
        GlassMode: false,
        SensorAngle: 0,
        LiftOffDistanceIndex: 0,
        AngleSnap: true,
        RippleCorrection: true,
        MotionSync: true,
        SleepEnabled: true,
        Sleep24GSeconds: 300,
        SleepBtSeconds: 300,
        Debounce: 1,
        FastTap: false);
}

/// <summary>Snapshot of a connected device, as read from hardware or a mock.</summary>
public sealed record DeviceState
{
    public required string Serial { get; init; }
    public required string Firmware { get; init; }
    public required ConnectionKind Connection { get; init; }
    public required int Battery { get; init; }
    public bool IsSleeping { get; init; }
    public required int ReportRate { get; init; }
    public required int CurrentDpiIndex { get; init; }
    public required IReadOnlyList<DpiSlot> Dpi { get; init; }
    public required IReadOnlyList<KeyBinding> Keys { get; init; }
    public required LightState Light { get; init; }
    public required ScreenState Screen { get; init; }
    public MouseTuning Mouse { get; init; } = MouseTuning.Default;
    public KeyboardSettings Keyboard { get; init; } = KeyboardSettings.Default;
    public IReadOnlyList<KeyBinding> FnKeys { get; init; } = [];
    public IReadOnlyList<MagneticKeyState> MagneticKeys { get; init; } = [];
    public string? ReadError { get; init; }

    public static DeviceState CreatePlaceholder(DeviceModel model) => new()
    {
        Serial = "正在读取…",
        Firmware = "—",
        Connection = model.Kind == DeviceKind.Keyboard ? ConnectionKind.Wireless24G : ConnectionKind.Usb,
        Battery = 0,
        IsSleeping = false,
        ReportRate = model.ReportRates.LastOrDefault(),
        CurrentDpiIndex = 0,
        Dpi = [],
        Keys = [],
        Light = new LightState("—", (0, 0, 0), 0, 0),
        Screen = new ScreenState(ScreenMode.Off, 0, false),
        Keyboard = KeyboardSettings.Default with { ReportRate = model.ReportRates.LastOrDefault() },
    };
}

public sealed record MacroStep(int Order, string Type, string Key, int DelayMs, int DeltaX, int DeltaY);

public sealed record Macro(string Id, string Name, IReadOnlyList<MacroStep> Steps, string Loop)
{
    /// <summary>Device macro slot from 0-49. A negative value is assigned on first write.</summary>
    public int Slot { get; init; } = -1;
    public int LoopCount { get; init; } = 1;
    public int LoopIntervalMs { get; init; }
    public string DelayMode { get; init; } = "记录延时";
    public int UniformDelayMs { get; init; } = 10;
}

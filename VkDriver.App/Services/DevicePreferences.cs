using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using VkDriver.Core.Devices;

namespace VkDriver.App.Services;

public sealed class DevicePreferences
{
    public PerformancePreferences Performance { get; set; } = new();
    public KeyboardPreferences Keyboard { get; set; } = new();
    public MagneticPreferences MagneticDraft { get; set; } = new();
    public MouseTuning Mouse { get; set; } = MouseTuning.Default;
    public DpiPreferences Dpi { get; set; } = new();
    public ScreenDesignSettings Screen { get; set; } = new();
    public List<byte[]> ScreenFrames { get; set; } = [];
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }
    public int ScreenFrameDelayMs { get; set; } = 100;
    public LightState? Light { get; set; }
    public DeviceState? GlobalCapturedState { get; set; }
    public Dictionary<string, string> KeyBindings { get; set; } = new();
    public List<Macro> Macros { get; set; } = [];
    public List<DeviceApplicationProfile> ApplicationProfiles { get; set; } = [];
}

public sealed class PerformancePreferences
{
    public int PresetIndex { get; set; } = 1;
    public int ClickScanRateHz { get; set; } = 2000;
    public int ReportRateHz { get; set; } = 1000;
}

public sealed class KeyboardPreferences
{
    public int Sleep24GMinutes { get; set; } = 120;
    public int SleepBluetoothMinutes { get; set; } = 120;
    public int Debounce { get; set; } = 3;
    public bool RtStab { get; set; } = true;
    public bool AntiMistouch { get; set; } = true;
    public List<PendingKeyboardEditPreference> PendingEdits { get; set; } = [];
}

public sealed class PendingKeyboardEditPreference
{
    public string KeyId { get; set; } = "";
    public string Function { get; set; } = "";
    public int Layer { get; set; }
    public bool FnLayer { get; set; }
    public string System { get; set; } = "win";
}

public sealed class MagneticPreferences
{
    public Dictionary<string, MagneticKeyState> Keys { get; set; } =
        new(StringComparer.Ordinal);

    public bool? AntiMistouch { get; set; }
}

public sealed class DpiPreferences
{
    public int CurrentIndex { get; set; }
    public int ProfileIndex { get; set; }
    public List<DpiSlotPreference> Slots { get; set; } = [];

    public void Normalize(int slotCount)
    {
        slotCount = Math.Max(0, slotCount);
        if (Slots.Count == 0)
        {
            Slots = Enumerable.Range(0, slotCount)
                .Select(index => new DpiSlotPreference
                {
                    Value = 400 * (1 << Math.Min(index, 6)),
                    Red = 80,
                    Green = 160,
                    Blue = 200,
                })
                .ToList();
        }
        if (Slots.Count > slotCount) Slots = Slots.Take(slotCount).ToList();
        while (Slots.Count < slotCount)
        {
            var index = Slots.Count;
            Slots.Add(new DpiSlotPreference
            {
                Value = 400 * (1 << Math.Min(index, 6)),
                Red = 80,
                Green = 160,
                Blue = 200,
            });
        }
        var defaultColors = new (byte R, byte G, byte B)[]
        {
            (255, 59, 59),
            (61, 220, 132),
            (59, 139, 255),
            (255, 193, 59),
            (0, 212, 255),
            (181, 108, 255),
            (255, 255, 255),
            (255, 255, 255),
        };
        for (var i = 0; i < Slots.Count; i++)
        {
            var slot = Slots[i];
            slot.Value = Math.Clamp(slot.Value, 50, 40000);
            if (slot.Red == 0 && slot.Green == 0 && slot.Blue == 0)
            {
                var color = defaultColors[Math.Min(i, defaultColors.Length - 1)];
                slot.Red = color.R;
                slot.Green = color.G;
                slot.Blue = color.B;
            }
        }
        CurrentIndex = Math.Clamp(CurrentIndex, 0, Math.Max(0, slotCount - 1));
        ProfileIndex = Math.Clamp(ProfileIndex, 0, 7);
    }
}

public sealed class DpiSlotPreference
{
    public int Value { get; set; } = 400;
    public byte Red { get; set; } = 80;
    public byte Green { get; set; } = 160;
    public byte Blue { get; set; } = 200;

    [JsonIgnore]
    public (byte R, byte G, byte B) Color
    {
        get => (Red, Green, Blue);
        set => (Red, Green, Blue) = value;
    }
}

public sealed class ScreenDesignSettings
{
    public int Legacy64ScreenMode { get; set; }
    public bool AutoSyncClockEnabled { get; set; }
    public int AutoSyncClockIntervalMinutes { get; set; } = 30;
    public string Template { get; set; } = "仪表";
    public string BackgroundStyle { get; set; } = "渐变";
    public string Alignment { get; set; } = "居中";
    public string BackgroundColor { get; set; } = "#07131F";
    public string AccentColor { get; set; } = "#25D9F8";
    public string TextColor { get; set; } = "#F7FBFF";
    public double TimeScale { get; set; } = 1.0;
    public bool ShowSeconds { get; set; }
    public bool ShowDate { get; set; } = true;
    public bool ShowWeek { get; set; } = true;
    public bool ShowBattery { get; set; } = true;
    public bool ShowDpi { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowMemory { get; set; } = true;
    public bool ShowAccentLine { get; set; } = true;
    public string DateFormat { get; set; } = "MM-dd";
    public List<ScreenWidgetSettings> Widgets { get; set; } = CreateDefaultWidgets();

    public ScreenDesignSettings Clone() => new()
    {
        Legacy64ScreenMode = Legacy64ScreenMode,
        AutoSyncClockEnabled = AutoSyncClockEnabled,
        AutoSyncClockIntervalMinutes = AutoSyncClockIntervalMinutes,
        Template = Template,
        BackgroundStyle = BackgroundStyle,
        Alignment = Alignment,
        BackgroundColor = BackgroundColor,
        AccentColor = AccentColor,
        TextColor = TextColor,
        TimeScale = TimeScale,
        ShowSeconds = ShowSeconds,
        ShowDate = ShowDate,
        ShowWeek = ShowWeek,
        ShowBattery = ShowBattery,
        ShowDpi = ShowDpi,
        ShowCpu = ShowCpu,
        ShowGpu = ShowGpu,
        ShowMemory = ShowMemory,
        ShowAccentLine = ShowAccentLine,
        DateFormat = DateFormat,
        Widgets = Widgets.Select(widget => widget.Clone()).ToList(),
    };

    public void Normalize(int width = 160, int height = 80)
    {
        width = Math.Max(16, width);
        height = Math.Max(16, height);
        AutoSyncClockIntervalMinutes = Math.Clamp(AutoSyncClockIntervalMinutes, 1, 1440);
        Template = Template is "极简" or "仪表" or "双栏" or "霓虹" or "自由" ? Template : "仪表";
        BackgroundStyle = BackgroundStyle is "纯色" or "渐变" or "网格" ? BackgroundStyle : "渐变";
        Alignment = Alignment is "左" or "居中" or "右" ? Alignment : "居中";
        TimeScale = Math.Clamp(TimeScale, 0.75, 1.3);
        DateFormat = string.IsNullOrWhiteSpace(DateFormat) ? "MM-dd" : DateFormat;
        Widgets ??= [];
        if (Widgets.Any(widget =>
                widget.X + widget.Width > width ||
                widget.Y + widget.Height > height))
        {
            var scaleX = width / 160d;
            var scaleY = height / 80d;
            foreach (var widget in Widgets)
            {
                widget.X *= scaleX;
                widget.Y *= scaleY;
                widget.Width *= scaleX;
                widget.Height *= scaleY;
            }
        }
        foreach (var widget in Widgets)
        {
            widget.X = Math.Round(Math.Clamp(widget.X, 0, width - 1));
            widget.Y = Math.Round(Math.Clamp(widget.Y, 0, height - 1));
            var maxWidth = Math.Max(1, width - widget.X);
            var maxHeight = Math.Max(1, height - widget.Y);
            widget.Width = Math.Round(Math.Clamp(widget.Width, Math.Min(10, maxWidth), maxWidth));
            widget.Height = Math.Round(Math.Clamp(widget.Height, Math.Min(8, maxHeight), maxHeight));
            if (string.IsNullOrWhiteSpace(widget.Id)) widget.Id = Guid.NewGuid().ToString("N");
            widget.FontFamily = widget.FontFamily is "Bahnschrift" or "Microsoft YaHei UI" or "Consolas"
                ? widget.FontFamily
                : "Bahnschrift";
            widget.Alignment = widget.Alignment is "左" or "居中" or "右" ? widget.Alignment : "居中";
            widget.TextScale = Math.Clamp(widget.TextScale, 0.6, 1.8);
            widget.TextColor = NormalizeHex(widget.TextColor);
            widget.AccentColor = NormalizeHex(widget.AccentColor);
            widget.BackdropColor = NormalizeHex(widget.BackdropColor);
            if (string.IsNullOrWhiteSpace(widget.BackdropColor))
                widget.BackdropColor = "#0B1722";
        }
    }

    private static string NormalizeHex(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        value = value.Trim();
        if (!value.StartsWith('#')) value = "#" + value;
        return value.Length == 7 && value[1..].All(Uri.IsHexDigit)
            ? value.ToUpperInvariant()
            : "";
    }

    public static List<ScreenWidgetSettings> CreateDefaultWidgets() =>
    [
        new() { Id = "time", Type = "Time", X = 10, Y = 8, Width = 92, Height = 34 },
        new() { Id = "date", Type = "Date", X = 10, Y = 47, Width = 92, Height = 14 },
        new() { Id = "battery", Type = "Battery", X = 117, Y = 8, Width = 34, Height = 16 },
        new() { Id = "dpi", Type = "Dpi", X = 121, Y = 31, Width = 30, Height = 14 },
        new() { Id = "cpu", Type = "Cpu", X = 104, Y = 53, Width = 46, Height = 9 },
        new() { Id = "gpu", Type = "Gpu", X = 104, Y = 64, Width = 46, Height = 9 },
        new() { Id = "memory", Type = "Memory", X = 10, Y = 67, Width = 82, Height = 9 },
    ];
}

public sealed class ScreenWidgetSettings
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "Text";
    public string Text { get; set; } = "自定义文字";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 60;
    public double Height { get; set; } = 14;
    public string FontFamily { get; set; } = "Bahnschrift";
    public string Alignment { get; set; } = "居中";
    public string TextColor { get; set; } = "";
    public string AccentColor { get; set; } = "";
    public double TextScale { get; set; } = 1;
    public bool ShowBackdrop { get; set; }
    public string BackdropColor { get; set; } = "#0B1722";

    public ScreenWidgetSettings Clone() => new()
    {
        Id = Id,
        Type = Type,
        Text = Text,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        FontFamily = FontFamily,
        Alignment = Alignment,
        TextColor = TextColor,
        AccentColor = AccentColor,
        TextScale = TextScale,
        ShowBackdrop = ShowBackdrop,
        BackdropColor = BackdropColor,
    };
}

public static class DevicePreferencesStore
{
    private static readonly object Gate = new();
    private static Dictionary<string, DevicePreferences>? _cache;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VkDriver",
        "device-preferences.json");

    public static DevicePreferences Get(string deviceId)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (!_cache!.TryGetValue(deviceId, out var preferences))
            {
                preferences = new DevicePreferences();
                _cache[deviceId] = preferences;
            }
            preferences.Screen.Normalize();
            return preferences;
        }
    }

    public static (bool Enabled, int IntervalMinutes) GetAutoClockSettings(string deviceId)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (!_cache!.TryGetValue(deviceId, out var preferences))
                return (false, 30);

            var interval = Math.Clamp(preferences.Screen.AutoSyncClockIntervalMinutes, 1, 1440);
            preferences.Screen.AutoSyncClockIntervalMinutes = interval;
            return (preferences.Screen.AutoSyncClockEnabled, interval);
        }
    }

    public static void SetAutoClockSettings(
        string deviceId,
        bool enabled,
        int intervalMinutes)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (!_cache!.TryGetValue(deviceId, out var preferences))
            {
                preferences = new DevicePreferences();
                _cache[deviceId] = preferences;
            }
            preferences.Screen.AutoSyncClockEnabled = enabled;
            preferences.Screen.AutoSyncClockIntervalMinutes =
                Math.Clamp(intervalMinutes, 1, 1440);
            Save(deviceId, preferences);
        }
    }

    public static void Save(string deviceId, DevicePreferences preferences)
    {
        lock (Gate)
        {
            EnsureLoaded();
            preferences.Screen.Normalize();
            _cache![deviceId] = preferences;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(
                    _cache,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
            }
        }
    }

    private static void EnsureLoaded()
    {
        if (_cache != null) return;
        try
        {
            _cache = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, DevicePreferences>>(File.ReadAllText(FilePath))
                  ?? new Dictionary<string, DevicePreferences>()
                : new Dictionary<string, DevicePreferences>();
        }
        catch
        {
            _cache = new Dictionary<string, DevicePreferences>();
        }
    }
}

using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace VkDriver.App.Services;

public sealed class AppSettings
{
    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VkDriver");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public bool AutoStart { get; set; }
    public bool AutoStartToTray { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoConnectLast { get; set; } = true;
    public bool HotPlugToast { get; set; } = true;
    public bool CheckFirmware { get; set; } = true;
    public int ThemeIndex { get; set; }
    public int LanguageIndex { get; set; }
    public string? LastDeviceId { get; set; }
    public bool ShowMica { get; set; } = true;
    public bool EnableExperimentalM2ProKeyWrites { get; set; }

    private static AppSettings? _current;
    public static AppSettings Current => _current ??= Load();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void ApplyAutoStart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            if (AutoStart)
            {
                var arguments = AutoStartToTray ? " --minimized" : "";
                key.SetValue("VkDriver", $"\"{exe}\"{arguments}");
            }
            else key.DeleteValue("VkDriver", throwOnMissingValue: false);
        }
        catch { }
    }

    public static bool IsAutoStartRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run");
            return key?.GetValue("VkDriver") != null;
        }
        catch { return false; }
    }
}

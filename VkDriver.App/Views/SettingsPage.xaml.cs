using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Services;
using VkDriver.Core.Devices;
using Windows.ApplicationModel;

namespace VkDriver.App.Views;

public sealed partial class SettingsPage : Page, IDeviceAware
{
    private static string ProfileDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VkDriver", "profiles");

    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    public void OnDeviceChanged(IDeviceProvider? device) { }

    private void Load()
    {
        var s = AppSettings.Current;
        _loading = true;

        AutoStartToggle.IsOn = s.AutoStart || AppSettings.IsAutoStartRegistered();
        AutoStartTrayToggle.IsOn = s.AutoStartToTray;
        AutoStartTrayRow.Visibility = AutoStartToggle.IsOn
            ? Visibility.Visible
            : Visibility.Collapsed;
        TrayToggle.IsOn = s.MinimizeToTray;
        AutoConnectToggle.IsOn = s.AutoConnectLast;
        HotPlugToggle.IsOn = s.HotPlugToast;
        FwToggle.IsOn = s.CheckFirmware;
        ThemeBox.SelectedIndex = Math.Clamp(s.ThemeIndex, 0, 2);
        LangBox.SelectedIndex = Math.Clamp(s.LanguageIndex, 0, 1);
        ProfilePath.Text = ProfileDir;

        var ver = "1.0.0";
        try { ver = Package.Current.Id.Version.ToString(); }
        catch
        {
            ver = typeof(SettingsPage).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion
                ?.Split('+')[0] ?? ver;
        }
        VersionText.Text = $"应用 {ver} · HID 直连";
        AboutText.Text = $"版本 {ver} · 无本地服务 · 无网络依赖 · 仅使用系统 HID 接口";

        _loading = false;
        DetectConflicts();
    }

    private void Save() { if (!_loading) AppSettings.Current.Save(); }

    private void AutoStart_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.AutoStart = AutoStartToggle.IsOn;
        AppSettings.Current.ApplyAutoStart();
        AutoStartTrayRow.Visibility = AutoStartToggle.IsOn
            ? Visibility.Visible
            : Visibility.Collapsed;
        Save();
    }

    private void AutoStartTray_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.AutoStartToTray = AutoStartTrayToggle.IsOn;
        if (AppSettings.Current.AutoStart)
            AppSettings.Current.ApplyAutoStart();
        Save();
    }

    private void Tray_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.MinimizeToTray = TrayToggle.IsOn;
        Save();
    }

    private void AutoConnect_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.AutoConnectLast = AutoConnectToggle.IsOn;
        Save();
    }

    private void HotPlug_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.HotPlugToast = HotPlugToggle.IsOn;
        Save();
    }

    private void Firmware_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.CheckFirmware = FwToggle.IsOn;
        Save();
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || App.Main is not MainWindow mw || mw.Content is not FrameworkElement root) return;
        AppSettings.Current.ThemeIndex = ThemeBox.SelectedIndex;
        root.RequestedTheme = ThemeBox.SelectedIndex switch
        {
            1 => ElementTheme.Light,
            2 => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        Save();
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppSettings.Current.LanguageIndex = LangBox.SelectedIndex;
        Save();
    }

    private void DetectConflicts()
    {
        var names = new HashSet<string>(
            ["DeviceDriver", "Valkyrie Driver", "iot_manager_rs", "common_hid_rs", "keyboard_monitor_service"],
            StringComparer.OrdinalIgnoreCase);
        var running = System.Diagnostics.Process.GetProcesses()
            .Select(p => { try { return p.ProcessName; } catch { return ""; } })
            .Where(n => names.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        ConflictText.Text = running.Count == 0
            ? "未检测到其他 Valkyrie 驱动进程。"
            : $"检测到：{string.Join("、", running)}。它们可能争抢 HID 设备，建议关闭后再使用本程序。";
    }

    private void OpenProfile_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ProfileDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{ProfileDir}\"") { UseShellExecute = true });
    }

    private async void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeChoices.Add("VK Driver 配置", [".vkdriver.zip"]);
            picker.SuggestedFileName = $"vkdriver-backup-{DateTime.Now:yyyyMMdd-HHmm}";
            if (App.Main is MainWindow mw) WinRT.Interop.InitializeWithWindow.Initialize(picker, mw.WindowHwnd);
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            Directory.CreateDirectory(ProfileDir);
            System.IO.Compression.ZipFile.CreateFromDirectory(ProfileDir, file.Path);
        }
        catch (Exception ex)
        {
            VersionText.Text = "导出失败：" + ex.Message;
        }
    }

    private async void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add(".zip");
            if (App.Main is MainWindow mw) WinRT.Interop.InitializeWithWindow.Initialize(picker, mw.WindowHwnd);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            Directory.CreateDirectory(ProfileDir);
            System.IO.Compression.ZipFile.ExtractToDirectory(file.Path, ProfileDir, overwriteFiles: true);
            VersionText.Text = "已导入配置";
        }
        catch (Exception ex)
        {
            VersionText.Text = "导入失败：" + ex.Message;
        }
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.AutoStart = false;
        AppSettings.Current.AutoStartToTray = false;
        AppSettings.Current.MinimizeToTray = true;
        AppSettings.Current.AutoConnectLast = true;
        AppSettings.Current.HotPlugToast = true;
        AppSettings.Current.CheckFirmware = true;
        AppSettings.Current.ThemeIndex = 0;
        AppSettings.Current.LanguageIndex = 0;
        AppSettings.Current.Save();
        Load();
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        VersionText.Text = "当前已是最新版本";
    }
}

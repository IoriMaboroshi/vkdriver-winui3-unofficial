using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Services;
using VkDriver.Core.Devices;
using Windows.ApplicationModel;

namespace VkDriver.App.Views;

public sealed partial class SettingsPage : Page, IDeviceAware
{
    private const string LatestReleaseApiUrl =
        "https://api.github.com/repos/IoriMaboroshi/vkdriver-winui3-unofficial/releases/latest";

    private static string ProfileDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VkDriver", "profiles");
    private static readonly HttpClient UpdateHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    private bool _loading = true;
    private bool _checkingUpdate;
    private string? _latestReleaseUrl;
    private CancellationTokenSource? _updateCancellation;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _updateCancellation?.Cancel();
        base.OnNavigatedFrom(e);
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
        OpenUpdateButton.Visibility = Visibility.Collapsed;
        UpdateStatusBar.IsOpen = false;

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

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        _latestReleaseUrl = null;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "正在检查…";
        OpenUpdateButton.Visibility = Visibility.Collapsed;
        UpdateStatusBar.IsOpen = false;

        _updateCancellation?.Cancel();
        _updateCancellation?.Dispose();
        _updateCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var cancellationToken = _updateCancellation.Token;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd($"VKDriver/{GetCurrentVersionText()}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await UpdateHttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                throw new InvalidOperationException("GitHub 请求次数受限，请稍后再试。");
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new InvalidOperationException("未找到可用的 GitHub Release。");
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var release = await JsonSerializer.DeserializeAsync<GitHubRelease>(
                stream,
                cancellationToken: cancellationToken)
                ?? throw new JsonException("GitHub Release 数据为空。");
            var currentVersion = ParseVersionNumber(GetCurrentVersionText());
            var latestVersion = ParseVersionNumber(release.TagName);
            if (currentVersion == null || latestVersion == null)
            {
                throw new InvalidOperationException(
                    $"无法比较版本：当前 {GetCurrentVersionText()}，最新 {release.TagName}。");
            }

            if (latestVersion > currentVersion)
            {
                _latestReleaseUrl = release.HtmlUrl;
                OpenUpdateButton.Visibility = Visibility.Visible;
                UpdateStatusBar.Severity = InfoBarSeverity.Success;
                UpdateStatusBar.Title = "发现新版本";
                UpdateStatusBar.Message =
                    $"当前版本 {currentVersion}，最新版本 {release.TagName}。";
            }
            else
            {
                UpdateStatusBar.Severity = InfoBarSeverity.Informational;
                UpdateStatusBar.Title = "当前已是最新版本";
                UpdateStatusBar.Message =
                    $"当前版本 {currentVersion}，GitHub 最新版本 {release.TagName}。";
            }
            UpdateStatusBar.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            ShowUpdateError("检查更新超时，请检查网络后重试。");
        }
        catch (Exception ex)
        {
            ShowUpdateError($"检查更新失败：{ex.Message}");
        }
        finally
        {
            _checkingUpdate = false;
            CheckUpdateButton.IsEnabled = true;
            CheckUpdateButton.Content = "检查更新";
        }
    }

    private void OpenUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_latestReleaseUrl)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _latestReleaseUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowUpdateError($"无法打开下载页面：{ex.Message}");
        }
    }

    private void ShowUpdateError(string message)
    {
        UpdateStatusBar.Severity = InfoBarSeverity.Error;
        UpdateStatusBar.Title = "检查更新失败";
        UpdateStatusBar.Message = message;
        UpdateStatusBar.IsOpen = true;
    }

    private static string GetCurrentVersionText()
    {
        try
        {
            var packageVersion = Package.Current.Id.Version;
            return $"{packageVersion.Major}.{packageVersion.Minor}.{packageVersion.Build}";
        }
        catch
        {
            return typeof(SettingsPage).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion
                ?.Split('+')[0] ?? "0.0.0";
        }
    }

    private static Version? ParseVersionNumber(string value)
    {
        var text = value.Trim().TrimStart('v', 'V');
        var suffixIndex = text.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
            text = text[..suffixIndex];
        return Version.TryParse(text, out var version) ? version : null;
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = "";
    }
}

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
    private string? _currentDeviceId;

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

    public void OnDeviceChanged(IDeviceProvider? device)
    {
        _currentDeviceId = device?.Model.Id;
        if (!_loading)
            RefreshM2SafeWriteSection();
    }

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

        _currentDeviceId = App.Devices.Current?.Model.Id;
        RefreshM2SafeWriteSection();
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

    private void RefreshM2SafeWriteSection()
    {
        var device = App.Devices.Current;
        _currentDeviceId = device?.Model.Id ?? _currentDeviceId;
        var visible =
            device != null &&
            string.Equals(
                _currentDeviceId,
                DeviceModel.M2Pro.Id,
                StringComparison.Ordinal);
        ExperimentalTitle.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ExperimentalCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;

        M2SafeWriteToggle.IsOn =
            AppSettings.Current.EnableExperimentalM2ProKeyWrites;
        var locked = device is IM2ProSideKeyWriter { IsSideKeyWriteLocked: true };
        ClearM2SafeWriteLockButton.IsEnabled = locked;
        M2SafeWriteStatusText.Text = locked
            ? "检测到未完成或已锁定的写入记录。请先断开接收器并使用官方驱动恢复，再清除安全锁。"
            : $"记录目录：{M2ProKeyWriteJournal.DirectoryPath}";
    }

    private async void M2SafeWrite_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (!M2SafeWriteToggle.IsOn)
        {
            AppSettings.Current.EnableExperimentalM2ProKeyWrites = false;
            Save();
            RefreshM2SafeWriteSection();
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "启用 M2 Pro 安全侧键写入",
            Content = new TextBlock
            {
                Text =
                    "该功能仍属于实验性能力。\n\n" +
                    "• 只允许逐个写入“前进键”或“后退键”。\n" +
                    "• 每次写入先保存本地事务记录，再发送配置开始帧和按键帧各一次。\n" +
                    "• ACK 状态、命令回显或设备状态不匹配时会立即锁定全部 M2 硬件写入。\n" +
                    "• 当前无法读取设备中的原始按键字节，记录只能保存软件已知配置。\n" +
                    "• 若出现左键联动、输入卡死等异常，请立即断开接收器并使用官方驱动恢复。\n\n" +
                    "应用配置自动切换仍不会写入 M2 Pro 按键。",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 520,
            },
            PrimaryButtonText = "我了解风险，启用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            _loading = true;
            M2SafeWriteToggle.IsOn = false;
            _loading = false;
            return;
        }

        AppSettings.Current.EnableExperimentalM2ProKeyWrites = true;
        Save();
        RefreshM2SafeWriteSection();
    }

    private void OpenKeyWriteBackups_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(M2ProKeyWriteJournal.DirectoryPath);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "explorer.exe",
            $"\"{M2ProKeyWriteJournal.DirectoryPath}\"")
        {
            UseShellExecute = true,
        });
    }

    private async void ClearM2SafeWriteLock_Click(object sender, RoutedEventArgs e)
    {
        var device = App.Devices.Current;
        if (device?.Model.Id != DeviceModel.M2Pro.Id ||
            device is not IM2ProSideKeyWriter writer)
            return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "清除 M2 Pro 安全写入锁",
            Content =
                "只有在以下操作完成后才应清除安全锁：\n\n" +
                "1. 断开接收器；\n" +
                "2. 使用官方驱动恢复并确认左键、右键和两个侧键均正常；\n" +
                "3. 重新连接接收器。\n\n" +
                "清除安全锁本身不会写入设备。",
            PrimaryButtonText = "已恢复，清除安全锁",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        if (!writer.ResetSideKeyWriteLock())
        {
            M2SafeWriteStatusText.Text =
                "清除安全锁失败：可能仍有写入正在进行，或存在无法读取的事务记录。请重新连接设备后重试。";
            return;
        }
        RefreshM2SafeWriteSection();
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

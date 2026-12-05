using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Services;
using VkDriver.App.Views;
using VkDriver.Core.Devices;

namespace VkDriver.App;

public sealed partial class MainWindow : Window
{
    private bool _suppressSelector;
    private bool _suppressProfileSelector;
    private string _currentTag = "overview";
    private bool _selectingDevice = true;
    private bool _exitRequested;
    private bool _trayHintShown;
    private readonly TrayIconService? _trayIcon;
    private readonly SemaphoreSlim _profileApplyGate = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCancellation = new();

    public Microsoft.UI.WindowId AppWindowId => AppWindow.Id;
    public IntPtr WindowHwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public MainWindow(bool startInTray = false)
    {
        InitializeComponent();
        Title = "VK Driver";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        TryEnableMica();
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.ico");
            if (File.Exists(iconPath))
                AppWindow.SetIcon(iconPath);
        }
        catch
        {
        }
        try
        {
            _trayIcon = new TrayIconService(
                WindowHwnd,
                "VK Driver",
                ShowFromTray,
                ExitFromTray);
        }
        catch
        {
        }
        AppWindow.Closing += OnAppWindowClosing;

        App.Devices.DevicesChanged += (_, _) => DispatcherQueue.TryEnqueue(RefreshDevices);
        App.Devices.CurrentChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            RefreshDevices();
            RefreshApplicationProfiles();
            if (_selectingDevice) return;
            UpdateNavVisibility();
            if (TagIsHidden(_currentTag))
                _currentTag = "overview";
            NavigateTo(_currentTag, force: true);
        });
        App.ApplicationProfiles.ProfileTriggered += OnApplicationProfileTriggered;
        Closed += (_, _) =>
        {
            _trayIcon?.Dispose();
            _lifetimeCancellation.Cancel();
            App.ApplicationProfiles.Dispose();
            App.ScreenClockAutoSync.Dispose();
            App.Devices.Dispose();
        };

        RefreshDevices();
        RefreshApplicationProfiles();
        UpdateNavVisibility();
        ProfileSelectorBar.Visibility = Visibility.Collapsed;
        Nav.IsPaneVisible = false;
        NavigateTo("select-device");
        if (startInTray)
            AppWindow.Hide();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exitRequested || !AppSettings.Current.MinimizeToTray) return;
        args.Cancel = true;
        AppWindow.Hide();
        if (_trayHintShown) return;
        _trayHintShown = true;
        _trayIcon?.ShowMinimizedNotification();
    }

    private void ShowFromTray()
    {
        AppWindow.Show();
        Activate();
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        Close();
    }

    public void CompleteDeviceSelection()
    {
        _selectingDevice = false;
        ProfileSelectorBar.Visibility = Visibility.Visible;
        Nav.IsPaneVisible = true;
        RefreshDevices();
        RefreshApplicationProfiles();
        UpdateNavVisibility();
        _currentTag = "overview";
        NavigateTo("overview", force: true);
    }

    private void RefreshDevices()
    {
        var devices = App.Devices.Devices.ToList();
        var busy = App.Devices.BusyDevices;
        _suppressSelector = true;
        DeviceSelector.ItemsSource = null;
        if (devices.Count == 0 && busy.Count > 0)
        {
            DeviceSelector.ItemsSource = busy.Select(b => new
            {
                Name = b.Name,
                Tag = "被其他驱动占用",
                Icon = "\uE7BA",
                Id = "",
            }).ToList();
            DeviceSelector.SelectedIndex = 0;
        }
        else if (devices.Count == 0)
        {
            DeviceSelector.ItemsSource = new[] { new { Name = "未检测到设备", Tag = "请插入 M5 Pro / MAG75 MAX / M2 Pro", Icon = "\uE783", Id = "" } };
            DeviceSelector.SelectedIndex = 0;
        }
        else
        {
            DeviceSelector.ItemsSource = devices.Select(d => new
            {
                Name = d.Model.DisplayName,
                Tag = d.Model.Kind == DeviceKind.Keyboard ? "键盘" : "鼠标",
                Icon = d.Model.Kind == DeviceKind.Keyboard ? "\uE765" : "\uE962",
                Id = d.Model.Id,
            }).ToList();
            var cur = App.Devices.Current;
            if (cur != null) DeviceSelector.SelectedIndex = Math.Max(0, devices.FindIndex(d => d == cur));
        }
        _suppressSelector = false;

    }

    private void RefreshApplicationProfiles()
    {
        var device = App.Devices.Current;
        _suppressProfileSelector = true;
        try
        {
            if (device == null)
            {
                ApplicationProfileSelector.ItemsSource = null;
                ApplicationProfileSelector.IsEnabled = false;
                AddApplicationProfileButton.IsEnabled = false;
                RemoveApplicationProfileButton.IsEnabled = false;
                return;
            }

            var choices = new List<ApplicationProfileChoice>
            {
                new(
                    ApplicationProfileManager.GlobalProfileId,
                    "全局",
                    "默认设备设置"),
            };
            choices.AddRange(App.ApplicationProfiles.GetProfiles(device.Model.Id)
                .Select(profile => new ApplicationProfileChoice(
                    profile.Id,
                    profile.DisplayName,
                    profile.ExecutableName)));
            ApplicationProfileSelector.ItemsSource = choices;
            var selectedId = App.ApplicationProfiles.GetSelectedProfileId(device.Model.Id);
            ApplicationProfileSelector.SelectedItem =
                choices.FirstOrDefault(choice => choice.Id == selectedId) ?? choices[0];
            ApplicationProfileSelector.IsEnabled = true;
            AddApplicationProfileButton.IsEnabled = true;
            RemoveApplicationProfileButton.IsEnabled =
                selectedId != ApplicationProfileManager.GlobalProfileId;
        }
        finally
        {
            _suppressProfileSelector = false;
        }
    }

    private void TryEnableMica()
    {
        try
        {
            SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        }
        catch { }
    }

    private void UpdateNavVisibility()
    {
        var cur = App.Devices.Current;
        var isMouse = cur?.Model.Kind == DeviceKind.Mouse;
        var isKeyboard = cur?.Model.Kind == DeviceKind.Keyboard;
        var hasLight = cur?.Model.Kind == DeviceKind.Keyboard;
        var hasScreen = cur?.Model.HasScreen == true;
        var magnetic = cur?.Model.Magnetic == true;

        NavKeys.Content = isKeyboard ? "键盘设置" : "按键";
        NavPerformance.Content = isKeyboard ? "性能设置" : "性能";
        NavMagnetic.Content = "磁轴设置";
        NavAdvancedKeys.Content = "高级按键";
        NavMacro.Content = isKeyboard ? "宏编辑" : "宏";

        NavDpi.Visibility = isMouse ? Visibility.Visible : Visibility.Collapsed;
        NavPerformance.Visibility = isMouse || isKeyboard ? Visibility.Visible : Visibility.Collapsed;
        NavParameters.Visibility = isMouse ? Visibility.Visible : Visibility.Collapsed;
        NavScreen.Visibility = hasScreen ? Visibility.Visible : Visibility.Collapsed;
        NavMagnetic.Visibility = magnetic ? Visibility.Visible : Visibility.Collapsed;
        NavAdvancedKeys.Visibility = isKeyboard && magnetic ? Visibility.Visible : Visibility.Collapsed;
        NavLight.Visibility = hasLight ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TagIsHidden(string tag) => tag switch
    {
        "dpi" => NavDpi.Visibility != Visibility.Visible,
        "performance" => NavPerformance.Visibility != Visibility.Visible,
        "parameters" => NavParameters.Visibility != Visibility.Visible,
        "magnetic" => NavMagnetic.Visibility != Visibility.Visible,
        "advanced-keys" => NavAdvancedKeys.Visibility != Visibility.Visible,
        "light" => NavLight.Visibility != Visibility.Visible,
        "screen" => NavScreen.Visibility != Visibility.Visible,
        _ => false,
    };

    public void NavigateTo(string tag, bool force = false)
    {
        if (!force && _currentTag == tag && ContentFrame.CurrentSourcePageType != null) return;
        _currentTag = tag;
        var pageType = tag switch
        {
            "select-device" => typeof(DeviceSelectionPage),
            "dpi" => typeof(DpiPage),
            "performance" => typeof(PerformancePage),
            "parameters" => typeof(ParametersPage),
            "keys" => typeof(KeysPage),
            "magnetic" => typeof(MagneticPage),
            "advanced-keys" => typeof(AdvancedKeysPage),
            "macro" => typeof(MacroPage),
            "light" => typeof(LightPage),
            "screen" => typeof(ScreenPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(OverviewPage),
        };
        ContentFrame.Navigate(pageType, null, new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo());
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected) { NavigateTo("settings"); return; }
        if (args.SelectedItem is NavigationViewItem { Tag: string tag } && tag != "rescan")
            NavigateTo(tag);
    }

    private void DeviceSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelector) return;
        var id = (DeviceSelector.SelectedItem as dynamic)?.Id as string;
        if (id != null) App.Devices.Select(id);
    }

    private void ApplicationProfileSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProfileSelector || App.Devices.Current is not { } device)
            return;
        if (ApplicationProfileSelector.SelectedItem is not ApplicationProfileChoice choice)
            return;
        App.ApplicationProfiles.SelectProfile(device.Model.Id, choice.Id);
        RemoveApplicationProfileButton.IsEnabled =
            choice.Id != ApplicationProfileManager.GlobalProfileId;
        NavigateTo(_currentTag, force: true);
    }

    private async void AddApplicationProfile_Click(object sender, RoutedEventArgs e)
    {
        if (App.Devices.Current is not { } device) return;
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
        };
        picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHwnd);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        var (_, created) =
            App.ApplicationProfiles.AddProfile(device.Model.Id, file.Path);
        if (created)
        {
            try
            {
                var state = await device.ReadStateAsync();
                App.ApplicationProfiles.CaptureState(device.Model.Id, state);
            }
            catch
            {
            }
            if (device is IKeyboardProvider keyboard)
            {
                var definitions = new List<AdvancedKeyDefinition>();
                for (var layer = 0; layer < Math.Max(1, device.Model.Layers); layer++)
                {
                    try
                    {
                        definitions.AddRange(await keyboard.ReadAdvancedKeysAsync(layer));
                    }
                    catch
                    {
                    }
                }
                App.ApplicationProfiles.CaptureAdvancedBindings(device.Model.Id, definitions);
            }
        }
        RefreshApplicationProfiles();
        NavigateTo(_currentTag, force: true);
    }

    private async void RemoveApplicationProfile_Click(object sender, RoutedEventArgs e)
    {
        if (App.Devices.Current is not { } device ||
            ApplicationProfileSelector.SelectedItem is not ApplicationProfileChoice choice ||
            choice.Id == ApplicationProfileManager.GlobalProfileId)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "删除应用配置",
            Content = $"确定删除“{choice.Name}”的配置吗？此操作无法撤销。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        App.ApplicationProfiles.RemoveProfile(device.Model.Id, choice.Id);
        RefreshApplicationProfiles();
        NavigateTo(_currentTag, force: true);
    }

    private void OnApplicationProfileTriggered(
        object? sender,
        ApplicationProfileTriggeredEventArgs e)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await _profileApplyGate.WaitAsync(_lifetimeCancellation.Token);
                try
                {
                    var device = App.Devices.Devices
                        .FirstOrDefault(item => item.Model.Id == e.DeviceId);
                    if (device == null) return;

                    var profile = e.Profile;
                    if (profile != null &&
                        !App.ApplicationProfiles.GetProfiles(device.Model.Id)
                            .Any(item => item.Id == profile.Id))
                    {
                        return;
                    }
                    if (profile == null)
                    {
                        var preferences = DevicePreferencesStore.Get(device.Model.Id);
                        var globalConfiguration =
                            DeviceConfigurationSnapshot.FromPreferences(preferences);
                        globalConfiguration.CapturedState = preferences.GlobalCapturedState;
                        profile = new DeviceApplicationProfile
                        {
                            Id = ApplicationProfileManager.GlobalProfileId,
                            DisplayName = "全局",
                            Configuration = globalConfiguration,
                        };
                    }

                    var result = await ApplicationProfileApplier.ApplyAsync(
                        device,
                        profile,
                        _lifetimeCancellation.Token);
                    if (e.Profile == null)
                    {
                        App.ApplicationProfiles.MarkGlobalRestoreCompleted(
                            device.Model.Id,
                            result.Succeeded);
                    }
                    else if (!result.Succeeded)
                    {
                        App.ApplicationProfiles.MarkApplyFailed(device.Model.Id, e.Profile.Id);
                    }

                    if (App.Devices.Current?.Model.Id == e.DeviceId)
                    {
                        RefreshApplicationProfiles();
                        NavigateTo(_currentTag, force: true);
                    }
                }
                finally
                {
                    _profileApplyGate.Release();
                }
            }
            catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Application profile apply failed: {ex}");
                if (e.Profile != null)
                {
                    App.ApplicationProfiles.MarkApplyFailed(
                        e.DeviceId,
                        e.Profile.Id);
                }
            }
        });
    }

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        App.Devices.Stop();
        App.Devices.Start();
    }

}

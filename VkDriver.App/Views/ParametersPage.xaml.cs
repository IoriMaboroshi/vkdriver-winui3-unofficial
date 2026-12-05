using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using VkDriver.App.Services;
using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public sealed partial class ParametersPage : Page, IDeviceAware
{
    private static readonly int[] AnglePresets = [-30, -10, 15, 30];
    private static readonly string[] LodLabels = ["0.7 mm", "1 mm", "2 mm"];
    private static readonly string[] SensorModes = ["办公", "高性能", "游戏发烧"];

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private DevicePreferences? _preferences;
    private bool _syncing;
    private bool _gaugeReady;
    private bool _sleepTabBluetooth;
    private int _sleep24Seconds = 300;
    private int _sleepBtSeconds = 300;
    private int _loadGeneration;

    public ParametersPage()
    {
        InitializeComponent();
        AngleSlider.Maximum = 45;
        AngleSlider.Minimum = -45;
        DebounceSlider.Maximum = 10;
        DebounceSlider.Minimum = 1;
        Unloaded += (_, _) => DetachDeviceAndInvalidateLoad();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => OnDeviceChanged(App.Devices.Current);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        DetachDeviceAndInvalidateLoad();
        base.OnNavigatedFrom(e);
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        if (_device != null) _device.StateChanged -= OnStateChanged;
        var generation = ++_loadGeneration;
        _device = device;
        if (device == null) return;

        var state = await device.ReadStateAsync();
        if (!IsCurrentLoad(device, generation)) return;
        _state = state;
        _state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, _state);
        _preferences = App.ApplicationProfiles.GetPreferences(device.Model.Id);
        ApplyButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "应用参数");
        SleepApplyButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "应用");
        _sleep24Seconds = _state.Mouse.Sleep24GSeconds;
        _sleepBtSeconds = _state.Mouse.SleepBtSeconds;
        device.StateChanged += OnStateChanged;

        DeviceChip.Text = device.Model.DisplayName;
        var isM2Pro = string.Equals(device.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase);
        ApplyDeviceLayout(isM2Pro);
        GlassModeSeparator.Visibility = isM2Pro ? Visibility.Visible : Visibility.Collapsed;
        GlassModeRow.Visibility = isM2Pro ? Visibility.Visible : Visibility.Collapsed;
        FastTapCard.Visibility = string.Equals(device.Model.Id, "m5pro", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
        AnglePresetSegment.ItemsSource = AnglePresets.Select(v => $"{v:+0;-0;0}°").ToArray();
        LodSegment.ItemsSource = LodLabels;
        SleepConnectionSegment.ItemsSource = new[] { "2.4G", "蓝牙" };
        SensorModeSegment.ItemsSource = SensorModes;
        DrawGaugeTicks();
        Render();
    }

    private void ApplyDeviceLayout(bool isM2Pro)
    {
        SensorAngleCard.Visibility = isM2Pro ? Visibility.Collapsed : Visibility.Visible;
        DebounceCard.Visibility = isM2Pro ? Visibility.Collapsed : Visibility.Visible;
        SensorModeCard.Visibility = isM2Pro ? Visibility.Visible : Visibility.Collapsed;
        WindowsSettingsCard.Visibility = Visibility.Collapsed;

        if (!isM2Pro)
        {
            Place(OpticalCard, 0, 1);
            Place(MovementCorrectionCard, 1, 0);
            Place(SleepCard, 1, 1);
            Place(DebounceCard, 2, 0);
            return;
        }

        Place(OpticalCard, 0, 0);
        Place(MovementCorrectionCard, 0, 1);
        Place(SleepCard, 1, 0);
        Place(SensorModeCard, 1, 1);
        Grid.SetColumnSpan(SensorModeCard, 1);

        static void Place(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
        }
    }

    private void OnStateChanged(object? sender, DeviceState state)
    {
        if (!ReferenceEquals(sender, _device)) return;
        var generation = _loadGeneration;
        var next = _device == null
            ? state
            : App.ApplicationProfiles.OverlayPreferences(_device.Model.Id, state);
        var tuningChanged = _state == null || !Equals(_state.Mouse, next.Mouse);
        _state = next;
        if (tuningChanged)
            DispatcherQueue.TryEnqueue(() =>
            {
                if (generation == _loadGeneration &&
                    ReferenceEquals(sender, _device))
                {
                    Render();
                }
            });
    }

    private bool IsCurrentLoad(IDeviceProvider device, int generation) =>
        generation == _loadGeneration && ReferenceEquals(device, _device);

    private void DetachDeviceAndInvalidateLoad()
    {
        _loadGeneration++;
        if (_device == null) return;
        _device.StateChanged -= OnStateChanged;
        _device = null;
    }

    private void Render()
    {
        if (_state == null) return;
        _syncing = true;
        var tuning = _state.Mouse;

        AngleSlider.Value = Math.Clamp(tuning.SensorAngle, -45, 45);
        var presetIndex = Array.IndexOf(AnglePresets, tuning.SensorAngle);
        AnglePresetSegment.SetSelected(Math.Max(0, presetIndex));
        UpdateAngle(tuning.SensorAngle);

        LodSegment.SetSelected(Math.Clamp(tuning.LiftOffDistanceIndex, 0, 2));
        LodValue.Text = LodLabels[Math.Clamp(tuning.LiftOffDistanceIndex, 0, 2)];
        AngleSnapSwitch.IsOn = tuning.AngleSnap;
        RippleSwitch.IsOn = tuning.RippleCorrection;
        MotionSyncSwitch.IsOn = tuning.MotionSync;
        GlassModeSwitch.IsOn = tuning.GlassMode;
        SleepSwitch.IsOn = tuning.SleepEnabled;
        SleepControls.Visibility = tuning.SleepEnabled ? Visibility.Visible : Visibility.Collapsed;
        SleepConnectionSegment.SetSelected(_sleepTabBluetooth ? 1 : 0);
        SleepSecondsBox.Value = _sleepTabBluetooth ? _sleepBtSeconds : _sleep24Seconds;
        DebounceSlider.Value = Math.Clamp(tuning.Debounce, 1, 10);
        DebounceValue.Text = $"消抖 {tuning.Debounce}";
        FastTapSwitch.IsOn = tuning.FastTap;
        FastTapSwitch.IsEnabled = _device?.Model.Id == "m5pro";
        var sensorMode = _device?.Model.Id == "m2pro"
            ? SensorModes[Math.Clamp(
                tuning.Legacy64SensorMode == 0 && tuning.Legacy64Esports
                    ? 2
                    : tuning.Legacy64SensorMode,
                0,
                SensorModes.Length - 1)]
            : tuning.SensorMode;
        SensorModeSegment.SetSelected(Math.Max(0, Array.IndexOf(SensorModes, sensorMode)));

        _syncing = false;
    }

    private void AnglePreset_SelectionChanged(object? sender, int index)
    {
        if (_syncing || index < 0 || index >= AnglePresets.Length) return;
        AngleSlider.Value = AnglePresets[index];
        UpdateAngle(AnglePresets[index]);
    }

    private void AngleSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing) return;
        UpdateAngle((int)Math.Round(e.NewValue));
    }

    private void UpdateAngle(int angle)
    {
        AngleText.Text = $"{angle:+0;-0;0}°";
        GaugeValue.Text = $"{angle:+0;-0;0}°";
        var radians = angle * Math.PI / 180;
        GaugeNeedle.X2 = 95 + Math.Sin(radians) * 48;
        GaugeNeedle.Y2 = 66 - Math.Cos(radians) * 48;
    }

    private void DrawGaugeTicks()
    {
        if (_gaugeReady) return;
        _gaugeReady = true;
        var stroke = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
        for (var angle = -45; angle <= 45; angle += 15)
        {
            var radians = angle * Math.PI / 180;
            var outer = (X: 95 + Math.Sin(radians) * 56, Y: 66 - Math.Cos(radians) * 56);
            var inner = (X: 95 + Math.Sin(radians) * 48, Y: 66 - Math.Cos(radians) * 48);
            GaugeCanvas.Children.Insert(0, new Line
            {
                X1 = outer.X,
                Y1 = outer.Y,
                X2 = inner.X,
                Y2 = inner.Y,
                Stroke = stroke,
                StrokeThickness = 1.5,
            });
        }
    }

    private void LodSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing) return;
        LodValue.Text = LodLabels[Math.Clamp(index, 0, 2)];
    }

    private void SleepSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        CommitSleepEditorValue();
        SleepControls.Visibility = SleepSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SleepConnection_SelectionChanged(object? sender, int index)
    {
        if (_syncing) return;
        CommitSleepEditorValue();
        _sleepTabBluetooth = index == 1;
        _syncing = true;
        SleepSecondsBox.Value = _sleepTabBluetooth ? _sleepBtSeconds : _sleep24Seconds;
        _syncing = false;
    }

    private void SleepSecondsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing) return;
        var value = double.IsNaN(args.NewValue) ? 300 : (int)Math.Clamp(args.NewValue, 0, 65535);
        if (_sleepTabBluetooth) _sleepBtSeconds = value;
        else _sleep24Seconds = value;
    }

    private void SleepSecondsBox_LostFocus(object sender, RoutedEventArgs e) => CommitSleepEditorValue();

    private void CommitSleepEditorValue()
    {
        if (_syncing) return;
        var value = 0;
        if (int.TryParse(SleepSecondsBox.Text, out var textValue))
            value = Math.Clamp(textValue, 0, 65535);
        else if (!double.IsNaN(SleepSecondsBox.Value))
            value = (int)Math.Clamp(SleepSecondsBox.Value, 0, 65535);
        else
            value = _sleepTabBluetooth ? _sleepBtSeconds : _sleep24Seconds;

        if (_sleepTabBluetooth) _sleepBtSeconds = value;
        else _sleep24Seconds = value;

        _syncing = true;
        SleepSecondsBox.Value = value;
        _syncing = false;
    }

    private async void SleepApply_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null || _preferences == null) return;
        CommitSleepEditorValue();
        var tuning = _state.Mouse with
        {
            SleepEnabled = SleepSwitch.IsOn,
            Sleep24GSeconds = _sleep24Seconds,
            SleepBtSeconds = _sleepBtSeconds,
        };

        try
        {
            StatusBar.IsOpen = false;
            SleepApplyButton.IsEnabled = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device!.Model.Id))
            {
                _state = _state with { Mouse = tuning };
                _preferences!.Mouse = tuning;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "休眠设置已保存";
                StatusBar.Message = "休眠设置已保存到当前应用配置。";
                StatusBar.IsOpen = true;
                return;
            }
            await _device!.SetMouseTuningAsync(tuning);
            _state = _state with { Mouse = tuning };
            _preferences.Mouse = tuning;
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.Title = "休眠设置已应用";
            StatusBar.Message = SleepSwitch.IsOn
                ? $"2.4G {_sleep24Seconds} 秒，蓝牙 {_sleepBtSeconds} 秒。"
                : "自动休眠已关闭。";
            StatusBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "休眠设置写入失败";
            StatusBar.Message = ex.Message;
            StatusBar.IsOpen = true;
        }
        finally
        {
            SleepApplyButton.IsEnabled = true;
        }
    }

    private void DebounceSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing) return;
        DebounceValue.Text = $"消抖 {Math.Clamp((int)Math.Round(e.NewValue), 1, 10)}";
    }

    private void PointerSpeedSlider_ValueChanged(
        object sender,
        Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (PointerSpeedValue == null) return;
        PointerSpeedValue.Text = $"{(int)Math.Round(e.NewValue)}";
    }

    private void DoubleClickSlider_ValueChanged(
        object sender,
        Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DoubleClickValue == null) return;
        DoubleClickValue.Text = $"{(int)Math.Round(e.NewValue)} ms";
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null || _preferences == null) return;
        CommitSleepEditorValue();
        var tuning = _state.Mouse with
        {
            SensorAngle = (int)Math.Round(AngleSlider.Value),
            LiftOffDistanceIndex = Math.Clamp(LodSegment.SelectedIndex, 0, 2),
            AngleSnap = AngleSnapSwitch.IsOn,
            RippleCorrection = RippleSwitch.IsOn,
            MotionSync = MotionSyncSwitch.IsOn,
            SleepEnabled = SleepSwitch.IsOn,
            Sleep24GSeconds = _sleep24Seconds,
            SleepBtSeconds = _sleepBtSeconds,
            Debounce = Math.Clamp((int)Math.Round(DebounceSlider.Value), 1, 10),
            FastTap = FastTapSwitch.IsOn,
            GlassMode = _device?.Model.Id == "m2pro" && GlassModeSwitch.IsOn,
            SensorMode = SensorModes[Math.Clamp(SensorModeSegment.SelectedIndex, 0, SensorModes.Length - 1)],
        };
        if (_device?.Model.Id == "m2pro")
        {
            tuning = tuning with
            {
                Legacy64Esports = tuning.SensorMode == "游戏发烧",
                Legacy64SensorMode = Math.Clamp(SensorModeSegment.SelectedIndex, 0, 2),
            };
        }

        try
        {
            StatusBar.IsOpen = false;
            ApplyButton.IsEnabled = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device!.Model.Id))
            {
                _state = _state with { Mouse = tuning };
                _preferences.Mouse = tuning;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "参数已保存";
                StatusBar.Message = "参数已保存到当前应用配置。";
                StatusBar.IsOpen = true;
                return;
            }
            await _device!.SetMouseTuningAsync(tuning);
            _state = _state with { Mouse = tuning };
            _preferences.Mouse = tuning;
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.Title = "参数已应用";
            StatusBar.Message = SleepSwitch.IsOn
                ? $"设备参数已应用。2.4G 休眠 {_sleep24Seconds} 秒，蓝牙休眠 {_sleepBtSeconds} 秒。"
                : "设备参数已应用，自动休眠已关闭。";
            StatusBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.Title = "参数写入失败";
            StatusBar.Message = ex.Message;
            StatusBar.IsOpen = true;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }
    }
}

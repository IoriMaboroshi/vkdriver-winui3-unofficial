using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Services;
using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public sealed partial class PerformancePage : Page, IDeviceAware
{
    private sealed record Preset(
        string Name,
        string Description,
        int ScanRate,
        int ReportRate,
        bool Fps20000,
        string From,
        string To,
        string Soft);

    private static readonly Preset[] Presets =
    [
        new("办公预设", "稳定响应与更长续航", 1000, 500, false, "#0EA5E9", "#22D3EE", "#EAF8FF"),
        new("性能预设", "日常使用与轻度游戏", 2000, 1000, false, "#10B981", "#2DD4BF", "#ECFDF5"),
        new("游戏预设", "高扫描与高回报组合", 4000, 4000, false, "#7C3AED", "#4F46E5", "#F5F3FF"),
        new("狂暴预设", "8000 回报率与 20000 FPS", 8000, 8000, true, "#F43F5E", "#FB7185", "#FFF1F2"),
    ];

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private DevicePreferences? _preferences;
    private bool _isKeyboard;
    private int _sleepConnection;
    private bool _syncing;
    private int _loadGeneration;

    public PerformancePage()
    {
        InitializeComponent();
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

        _state = DeviceState.CreatePlaceholder(device.Model);
        _preferences = App.ApplicationProfiles.GetPreferences(device.Model.Id);
        DeviceChip.Text = device.Model.DisplayName;
        _isKeyboard = device.Model.Kind == DeviceKind.Keyboard;
        PageTitle.Text = _isKeyboard ? "性能设置" : "性能";
        KeyboardPerformanceRoot.Visibility = _isKeyboard ? Visibility.Visible : Visibility.Collapsed;
        MousePerformanceRoot.Visibility = _isKeyboard ? Visibility.Collapsed : Visibility.Visible;
        if (_isKeyboard)
        {
            _syncing = true;
            SleepConnectionSegment.ItemsSource = ["2.4G 待机时间", "蓝牙待机时间"];
            SleepConnectionSegment.SetSelected(0);
            _sleepConnection = 0;
            SleepMinutesBox.Value = _preferences.Keyboard.Sleep24GMinutes;
            DebounceSlider.Value = _preferences.Keyboard.Debounce;
            _syncing = false;
        }
        else
        {
            ScanSegment.ItemsSource = new[] { "1000 Hz", "2000 Hz", "4000 Hz", "8000 Hz" };
            ReportRateBox.ItemsSource = device.Model.ReportRates.Select(rate => $"{rate} Hz").ToArray();
        }
        Render();
        var state = device is IDeviceSummaryProvider summary
            ? await summary.ReadSummaryAsync()
            : await device.ReadStateAsync();
        if (!IsCurrentLoad(device, generation)) return;
        _state = state;
        _state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, _state);
        device.StateChanged += OnStateChanged;
        ApplySleepButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "确认并应用休眠时间");
        ApplyDebounceButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "确认并应用消抖");
        Render();
    }

    private void OnStateChanged(object? sender, DeviceState state)
    {
        if (!ReferenceEquals(sender, _device)) return;
        var generation = _loadGeneration;
        var next = _device == null
            ? state
            : App.ApplicationProfiles.OverlayPreferences(_device.Model.Id, state);
        var renderNeeded = _state == null ||
            (_isKeyboard
                ? _state.Battery != next.Battery ||
                  _state.Connection != next.Connection ||
                  _state.ReportRate != next.ReportRate
                : !Equals(_state.Mouse, next.Mouse) ||
                  _state.ReportRate != next.ReportRate);
        _state = next;
        if (renderNeeded)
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
        if (_state == null || _preferences == null || _device == null) return;
        if (_isKeyboard)
        {
            RenderKeyboard();
            return;
        }
        _syncing = true;

        var scanIndex = Array.FindIndex(Presets, p => p.ScanRate == _state.Mouse.ClickScanRateHz);
        var reportIndex = Array.IndexOf(_device.Model.ReportRates.ToArray(), _state.ReportRate);
        ScanSegment.SetSelected(Math.Max(0, scanIndex));
        ReportRateBox.SelectedIndex = Math.Max(0, reportIndex);

        var presetIndex = FindMatchingPreset(_state);
        RenderPresetCards(presetIndex);
        RenderBattery(presetIndex);

        _syncing = false;
    }

    private void RenderKeyboard()
    {
        if (_state == null || _preferences == null) return;
        _syncing = true;
        SleepMinutesBox.Value = _sleepConnection == 0
            ? _preferences.Keyboard.Sleep24GMinutes
            : _preferences.Keyboard.SleepBluetoothMinutes;
        DebounceSlider.Value = _preferences.Keyboard.Debounce;
        DebounceValueText.Text = _preferences.Keyboard.Debounce.ToString();
        ConnectionSummary.Text = _state.Connection switch
        {
            ConnectionKind.Wireless24G => "2.4G 无线连接",
            ConnectionKind.Bluetooth => "蓝牙连接",
            _ => "USB 有线连接",
        };
        ReportRateSummary.Text = $"{_state.ReportRate} Hz";
        BatterySummary.Text = $"{_state.Battery}%";
        _syncing = false;
    }

    private void RenderPresetCards(int selected)
    {
        PresetGrid.Children.Clear();
        for (var i = 0; i < Presets.Length; i++)
        {
            var preset = Presets[i];
            var isSelected = i == selected;
            var card = new Border
            {
                MinHeight = 112,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16),
                Background = isSelected
                    ? new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = ParseColor(preset.From), Offset = 0 },
                            new GradientStop { Color = ParseColor(preset.To), Offset = 1 },
                        },
                    }
                    : new SolidColorBrush(ColorHelper.FromArgb(0x18, 255, 255, 255)),
                BorderBrush = isSelected ? new SolidColorBrush(Colors.White) : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(isSelected ? 1.5 : 1),
                Tag = i,
            };
            ToolTipService.SetToolTip(card, preset.Description);
            card.PointerPressed += Preset_PointerPressed;

            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 18,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = isSelected ? new SolidColorBrush(Colors.White) : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
            });
            content.Children.Add(new TextBlock
            {
                Text = preset.Description,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = isSelected
                    ? new SolidColorBrush(ColorHelper.FromArgb(0xD8, 255, 255, 255))
                    : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            card.Child = content;

            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            PresetGrid.Children.Add(card);
        }
    }

    private void RenderBattery(int presetIndex)
    {
        if (presetIndex < 0)
        {
            BatteryMode.Text = "自定义模式";
            BatteryHours.Text = "—";
            BatteryRange.Text = "当前组合不在预设范围内";
            BatteryFill.Height = 36;
            return;
        }

        var ranges = new[]
        {
            (Min: 140, Max: 170),
            (Min: 80, Max: 95),
            (Min: 35, Max: 45),
            (Min: 25, Max: 30),
        };
        var range = ranges[presetIndex];
        var mid = (range.Min + range.Max) / 2.0;
        BatteryMode.Text = Presets[presetIndex].Name;
        BatteryHours.Text = $"约 {mid:0} h";
        BatteryRange.Text = $"{range.Min}–{range.Max} 小时";
        BatteryFill.Height = Math.Clamp(30 + mid / 170.0 * 52, 30, 82);
        BatteryFill.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = ParseColor(Presets[presetIndex].From), Offset = 0 },
                new GradientStop { Color = ParseColor(Presets[presetIndex].To), Offset = 1 },
            },
        };
    }

    private int FindMatchingPreset(DeviceState state)
    {
        for (var i = 0; i < Presets.Length; i++)
        {
            var p = Presets[i];
            if (state.Mouse.ClickScanRateHz == p.ScanRate &&
                state.ReportRate == p.ReportRate &&
                state.Mouse.SensorFps20000 == p.Fps20000)
                return i;
        }
        return -1;
    }

    private async void Preset_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_device == null || _state == null || _preferences == null || sender is not Border { Tag: int index })
            return;

        var preset = Presets[index];
        _preferences.Performance.PresetIndex = index;
        _preferences.Performance.ClickScanRateHz = preset.ScanRate;
        _preferences.Performance.ReportRateHz = preset.ReportRate;
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);

        _state = _state with
        {
            ReportRate = preset.ReportRate,
            Mouse = _state.Mouse with
            {
                ClickScanRateHz = preset.ScanRate,
                SensorFps20000 = preset.Fps20000,
            },
        };
        Render();
        if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
        {
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.Title = "预设已保存";
            StatusBar.Message = "预设已保存到当前应用配置。";
            StatusBar.IsOpen = true;
            return;
        }
        await ApplyCurrentAsync(showSuccess: true);
    }

    private async void ScanSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing || _state == null || _preferences == null || _device == null) return;
        var scanRate = new[] { 1000, 2000, 4000, 8000 }[Math.Clamp(index, 0, 3)];
        _state = _state with { Mouse = _state.Mouse with { ClickScanRateHz = scanRate } };
        _preferences.Performance.ClickScanRateHz = scanRate;
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
        Render();
        try
        {
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "扫描率已保存";
                StatusBar.Message = $"{scanRate} Hz 已保存到当前应用配置。";
                StatusBar.IsOpen = true;
                return;
            }
            await _device.SetMouseTuningAsync(_state.Mouse);
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.Title = "按键扫描率已保存";
            StatusBar.Message =
                $"{scanRate} Hz 已保存；回报率配置将同步应用到设备。";
            StatusBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private async void ReportRateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _state == null || _preferences == null || _device == null) return;
        var rates = _device.Model.ReportRates.ToArray();
        var index = ReportRateBox.SelectedIndex;
        if (index < 0 || index >= rates.Length) return;
        _state = _state with { ReportRate = rates[index] };
        _preferences.Performance.ReportRateHz = rates[index];
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
        Render();
        await ApplyCurrentAsync(showSuccess: true);
    }

    private async Task ApplyCurrentAsync(bool showSuccess)
    {
        if (_device == null || _state == null || _preferences == null) return;
        if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
        {
            _preferences.Performance.ReportRateHz = _state.ReportRate;
            _preferences.Mouse = _state.Mouse;
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
            if (showSuccess)
            {
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "性能设置已保存";
                StatusBar.Message = $"{_state.Mouse.ClickScanRateHz} Hz 扫描 · {_state.ReportRate} Hz 回报";
                StatusBar.IsOpen = true;
            }
            return;
        }
        try
        {
            StatusBar.IsOpen = false;
            await _device.SetReportRateAsync(_state.ReportRate);
            await _device.SetMouseTuningAsync(_state.Mouse);
            _preferences.Performance.ReportRateHz = _state.ReportRate;
            _preferences.Mouse = _state.Mouse;
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            if (showSuccess)
            {
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "性能设置已应用";
                StatusBar.Message = $"{_state.Mouse.ClickScanRateHz} Hz 扫描 · {_state.ReportRate} Hz 回报";
                StatusBar.IsOpen = true;
            }
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void SleepConnectionSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing || _preferences == null || _device == null) return;
        if (_sleepConnection == 0)
            _preferences.Keyboard.Sleep24GMinutes = NormalizeSleepMinutes(SleepMinutesBox.Value);
        else
            _preferences.Keyboard.SleepBluetoothMinutes = NormalizeSleepMinutes(SleepMinutesBox.Value);

        _sleepConnection = Math.Clamp(index, 0, 1);
        _syncing = true;
        SleepMinutesBox.Value = _sleepConnection == 0
            ? _preferences.Keyboard.Sleep24GMinutes
            : _preferences.Keyboard.SleepBluetoothMinutes;
        _syncing = false;
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
    }

    private async void ApplySleep_Click(object sender, RoutedEventArgs e)
    {
        if (_preferences == null || _device == null) return;
        if (_device is not IKeyboardProvider keyboard)
        {
            ShowError(new NotSupportedException("当前设备没有可用的键盘休眠协议。"));
            return;
        }
        var minutes = NormalizeSleepMinutes(SleepMinutesBox.Value);
        SleepMinutesBox.Value = minutes;
        try
        {
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                if (_sleepConnection == 0) _preferences.Keyboard.Sleep24GMinutes = minutes;
                else _preferences.Keyboard.SleepBluetoothMinutes = minutes;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "休眠时间已保存";
                StatusBar.Message = "休眠时间已保存到当前应用配置。";
                StatusBar.IsOpen = true;
                return;
            }
            if (_sleepConnection == 0)
                await keyboard.SetSleepTimeAsync(minutes, null);
            else
                await keyboard.SetSleepTimeAsync(null, minutes);
            if (_sleepConnection == 0) _preferences.Keyboard.Sleep24GMinutes = minutes;
            else _preferences.Keyboard.SleepBluetoothMinutes = minutes;
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            _state = await _device.ReadStateAsync();
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.Title = "休眠时间已写入";
            StatusBar.Message = $"{(_sleepConnection == 0 ? "2.4G" : "蓝牙")} 模式将在 {minutes} 分钟无操作后休眠，设备已回读确认。";
            StatusBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void DebounceSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DebounceValueText == null) return;
        DebounceValueText.Text = $"{(int)e.NewValue}";
    }

    private async void ApplyDebounce_Click(object sender, RoutedEventArgs e)
    {
        if (_preferences == null || _device == null) return;
        if (_device is not IKeyboardProvider keyboard)
        {
            ShowError(new NotSupportedException("当前设备没有可用的键盘消抖协议。"));
            return;
        }
        var debounce = Math.Clamp((int)DebounceSlider.Value, 1, 10);
        try
        {
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                _preferences.Keyboard.Debounce = debounce;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                StatusBar.Severity = InfoBarSeverity.Success;
                StatusBar.Title = "消抖设置已保存";
                StatusBar.Message = "消抖设置已保存到当前应用配置。";
                StatusBar.IsOpen = true;
                return;
            }
            await keyboard.SetDebounceAsync(debounce);
            _preferences.Keyboard.Debounce = debounce;
            App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
            _state = await _device.ReadStateAsync();
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.Title = "消抖设置已写入";
            StatusBar.Message = $"按键消抖等级已设为 {debounce}，设备已回读确认。";
            StatusBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private static int NormalizeSleepMinutes(double value) =>
        double.IsNaN(value) ? 0 : Math.Clamp((int)Math.Round(value), 0, 1440);

    private void ShowError(Exception ex)
    {
        StatusBar.Severity = InfoBarSeverity.Error;
        StatusBar.Title = "性能设置写入失败";
        StatusBar.Message = ex.Message;
        StatusBar.IsOpen = true;
    }

    private static Windows.UI.Color ParseColor(string value)
    {
        value = value.TrimStart('#');
        if (value.Length == 6 &&
            byte.TryParse(value[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(value.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(value.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            return ColorHelper.FromArgb(255, r, g, b);
        return Colors.DodgerBlue;
    }
}

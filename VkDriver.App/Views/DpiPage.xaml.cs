using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Dispatching;
using System.Globalization;
using VkDriver.Core.Devices;
using VkDriver.App.Services;

namespace VkDriver.App.Views;

public sealed partial class DpiPage : Page, IDeviceAware
{
    private static readonly (string Name, byte R, byte G, byte B)[] Palette =
    [
        ("红", 0xFF, 0x3B, 0x3B), ("绿", 0x3D, 0xDC, 0x84), ("蓝", 0x3B, 0x8B, 0xFF), ("黄", 0xFF, 0xC1, 0x3B),
        ("青", 0x00, 0xD4, 0xFF), ("紫", 0xB5, 0x6C, 0xFF), ("白", 0xFF, 0xFF, 0xFF),
    ];

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private DevicePreferences? _preferences;
    private int _selected;
    private bool _syncing;
    private bool _applying;
    private bool _refreshing;
    private bool _editingDpi;
    private int _loadGeneration;
    private readonly DispatcherQueueTimer _refreshTimer;

    public DpiPage()
    {
        InitializeComponent();
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromSeconds(2);
        _refreshTimer.IsRepeating = true;
        _refreshTimer.Tick += async (_, _) => await RefreshFromDeviceAsync();
        Unloaded += (_, _) => DetachDeviceAndInvalidateLoad();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        OnDeviceChanged(App.Devices.Current);
        _refreshTimer.Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _refreshTimer.Stop();
        DetachDeviceAndInvalidateLoad();
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        if (_device != null) _device.StateChanged -= OnStateChanged;
        var generation = ++_loadGeneration;
        _device = device;
        if (device == null) return;
        DpiSlider.Maximum = device.Model.MaxDpi;
        var state = await device.ReadStateAsync();
        if (!IsCurrentLoad(device, generation)) return;
        _state = state;
        _preferences = App.ApplicationProfiles.GetPreferences(device.Model.Id);
        _state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, _state);
        device.StateChanged += OnStateChanged;
        _selected = _state.CurrentDpiIndex;
        var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(device.Model.Id);
        ApplyButton.Content = profileMode ? "保存到配置" : "应用到档位";
        SetCurrent.Content = "设为当前档位";
        SetCurrent.Visibility = profileMode ? Visibility.Collapsed : Visibility.Visible;
        Render();
    }

    private async Task RefreshFromDeviceAsync(bool showErrors = false)
    {
        var device = _device;
        if (device == null || _refreshing || _applying || _editingDpi) return;
        var generation = _loadGeneration;
        _refreshing = true;
        try
        {
            var next = await device.ReadStateAsync();
            if (!IsCurrentLoad(device, generation)) return;
            next = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, next);
            var selected = Math.Clamp(
                _selected,
                0,
                Math.Max(0, next.Dpi.Count - 1));
            var changed =
                _state == null ||
                selected != _selected ||
                _state.CurrentDpiIndex != next.CurrentDpiIndex ||
                !_state.Dpi.SequenceEqual(next.Dpi);
            _state = next;
            _selected = selected;
            if (changed)
                Render();
        }
        catch (Exception ex)
        {
            if (showErrors)
                ShowStatus(ex.Message, InfoBarSeverity.Error, "DPI 读取失败");
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void OnStateChanged(object? sender, DeviceState st)
    {
        var device = _device;
        if (device == null || !ReferenceEquals(sender, device)) return;
        var generation = _loadGeneration;
        var next = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, st);
        var dpiChanged =
            _state == null ||
            _state.CurrentDpiIndex != next.CurrentDpiIndex ||
            !_state.Dpi.SequenceEqual(next.Dpi);
        _state = next;
        if (dpiChanged)
            DispatcherQueue.TryEnqueue(() =>
            {
                if (IsCurrentLoad(device, generation))
                    Render();
            });
    }

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) => new(ColorHelper.FromArgb(a, r, g, b));

    private void Render()
    {
        if (_state == null) return;

        SlotStrip.Items.Clear();
        foreach (var d in _state.Dpi)
        {
            var b = new Border
            {
                Width = 48, Height = 48, CornerRadius = new CornerRadius(6),
                Background = d.IsCurrent ? Brush(0xFF, 0x00, 0xA4, 0xEF) : Res<Brush>("ControlFillColorSecondaryBrush"),
                BorderBrush = d.Index == _selected ? Res<Brush>("TextFillColorPrimaryBrush") : Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(d.Index == _selected ? 2 : 1),
                Tag = d.Index,
            };
            b.Child = new TextBlock
            {
                Text = (d.Index + 1).ToString(), FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = d.IsCurrent ? new SolidColorBrush(Colors.White) : Res<Brush>("TextFillColorPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            b.PointerPressed += (_, _) => { _selected = d.Index; Render(); };
            SlotStrip.Items.Add(b);
        }

        var cur = _state.Dpi.ElementAtOrDefault(_selected);
        if (cur == null) return;
        SlotTitle.Text = $"档位 {cur.Index + 1}";
        SlotBadge.Visibility = cur.IsCurrent ? Visibility.Visible : Visibility.Collapsed;
        if (!_editingDpi)
        {
            _syncing = true;
            DpiSlider.Value = cur.Value;
            DpiBox.Text = cur.Value.ToString();
            _syncing = false;
        }

        Swatches.Children.Clear();
        foreach (var p in Palette)
        {
            var sw = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                Background = Brush(0xFF, p.R, p.G, p.B),
                BorderBrush = (p.R, p.G, p.B) == cur.Color ? Res<Brush>("TextFillColorPrimaryBrush") : Res<Brush>("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(3),
                Tag = (p.R, p.G, p.B),
            };
            ToolTipService.SetToolTip(sw, p.Name);
            sw.PointerPressed += async (_, _) =>
            {
                await ApplyDpiColorAsync(_selected, (p.R, p.G, p.B));
            };
            Swatches.Children.Add(sw);
        }

        SlotSummary.Items.Clear();
        foreach (var d in _state.Dpi)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            sp.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Brush(0xFF, d.Color.R, d.Color.G, d.Color.B), VerticalAlignment = VerticalAlignment.Center });
            var t = new TextBlock { Text = $"{d.Index + 1}: {d.Value}", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] };
            if (d.IsCurrent) t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            sp.Children.Add(t);
            SlotSummary.Items.Add(sp);
        }
    }

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    private bool IsCurrentLoad(IDeviceProvider device, int generation) =>
        generation == _loadGeneration && ReferenceEquals(device, _device);

    private void DetachDeviceAndInvalidateLoad()
    {
        _loadGeneration++;
        if (_device == null) return;
        _device.StateChanged -= OnStateChanged;
        _device = null;
    }

    private void DpiSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _state == null) return;
        DpiBox.Text = ((int)e.NewValue).ToString();
    }

    private void DpiBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || _state == null) return;
        if (!TryReadDpiValue(out var value)) return;
        _syncing = true;
        DpiSlider.Value = value;
        _syncing = false;
    }

    private void DpiBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        _ = ApplyDpiFromInputAsync(showSuccess: true);
        e.Handled = true;
    }

    private void DpiBox_GotFocus(object sender, RoutedEventArgs e) =>
        _editingDpi = true;

    private void DpiBox_LostFocus(object sender, RoutedEventArgs e) =>
        _editingDpi = false;

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        await ApplyDpiFromInputAsync(showSuccess: true);
    }

    private async void SetCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        try
        {
            StatusBar.IsOpen = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                if (_preferences != null)
                {
                    _preferences.Dpi.CurrentIndex = _selected;
                    App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                }
                _state = _state! with
                {
                    CurrentDpiIndex = _selected,
                    Dpi = _state.Dpi.Select(slot => slot with { IsCurrent = slot.Index == _selected }).ToList(),
                };
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                ShowStatus("当前 DPI 档位已保存到应用配置。", InfoBarSeverity.Success);
                return;
            }
            await _device.SetCurrentDpiAsync(_selected);
            ShowStatus("当前 DPI 档位已切换。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "DPI 切换失败");
        }
    }

    private async Task ApplyDpiAsync(int value, bool showSuccess = false)
    {
        if (_device == null || _state == null || _applying) return;
        var index = _selected;
        _applying = true;
        ApplyButton.IsEnabled = false;
        try
        {
            StatusBar.IsOpen = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var profileSlots = _state.Dpi.ToList();
                if (index >= 0 && index < profileSlots.Count)
                    profileSlots[index] = profileSlots[index] with { Value = value };
                _state = _state with
                {
                    CurrentDpiIndex = index,
                    Dpi = profileSlots
                        .Select(slot => slot with { IsCurrent = slot.Index == index })
                        .ToList(),
                };
                if (_preferences != null)
                {
                    _preferences.Dpi.Normalize(profileSlots.Count);
                    _preferences.Dpi.CurrentIndex = index;
                    if (index >= 0 && index < _preferences.Dpi.Slots.Count)
                        _preferences.Dpi.Slots[index].Value = value;
                    App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                }
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                if (showSuccess)
                    ShowStatus(
                        $"DPI {value} 与档位 {index + 1} 已保存到当前应用配置。",
                        InfoBarSeverity.Success);
                return;
            }
            await _device.SetDpiAsync(index, value);
            var slots = _state.Dpi.ToList();
            if (index >= 0 && index < slots.Count)
                slots[index] = slots[index] with { Value = value };
            _state = _state with { Dpi = slots };
            if (showSuccess)
                ShowStatus($"DPI {value} 已写入档位 {index + 1}，当前档位保持不变。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "DPI 写入失败");
        }
        finally
        {
            _applying = false;
            ApplyButton.IsEnabled = true;
        }
    }

    private async Task ApplyDpiFromInputAsync(bool showSuccess)
    {
        if (!TryReadDpiValue(out var value))
        {
            ShowStatus($"请输入 50 到 {_device?.Model.MaxDpi ?? 26000} 之间的 DPI。", InfoBarSeverity.Warning, "DPI 数值无效");
            return;
        }
        _syncing = true;
        DpiSlider.Value = value;
        DpiBox.Text = value.ToString(CultureInfo.InvariantCulture);
        _syncing = false;
        await ApplyDpiAsync(value, showSuccess);
    }

    private bool TryReadDpiValue(out int value)
    {
        if (!int.TryParse(DpiBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return false;
        var maximum = _device?.Model.MaxDpi ?? 26000;
        var clamped = Math.Clamp(value, 50, maximum);
        if (clamped != value) return false;
        value = clamped;
        return true;
    }

    private async Task ApplyDpiColorAsync(int index, (byte R, byte G, byte B) color)
    {
        if (_device == null || _state == null) return;
        var previous = _state.Dpi.ElementAtOrDefault(index)?.Color ?? color;
        var list = _state.Dpi.ToList();
        if (index < 0 || index >= list.Count) return;
        list[index] = list[index] with { Color = color };
        _state = _state with { Dpi = list };
        Render();
        try
        {
            StatusBar.IsOpen = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                if (_preferences != null)
                {
                    _preferences.Dpi.Normalize(list.Count);
                    if (index >= 0 && index < _preferences.Dpi.Slots.Count)
                    {
                        _preferences.Dpi.Slots[index].Red = color.R;
                        _preferences.Dpi.Slots[index].Green = color.G;
                        _preferences.Dpi.Slots[index].Blue = color.B;
                    }
                    App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                }
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                ShowStatus("DPI 颜色标识已保存到应用配置。", InfoBarSeverity.Success);
                return;
            }
            await _device.SetDpiColorAsync(index, color);
            ShowStatus("DPI 颜色标识已写入。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            var rollback = _state.Dpi.ToList();
            if (index >= 0 && index < rollback.Count)
                rollback[index] = rollback[index] with { Color = previous };
            _state = _state with { Dpi = rollback };
            Render();
            ShowStatus(ex.Message, InfoBarSeverity.Error, "DPI 颜色写入失败");
        }
    }

    private void ShowStatus(string message, InfoBarSeverity severity, string title = "DPI 设置")
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}

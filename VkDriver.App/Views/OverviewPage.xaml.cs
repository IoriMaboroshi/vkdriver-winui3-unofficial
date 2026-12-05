using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using VkDriver.App.Devices;
using VkDriver.App.Services;
using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public sealed partial class OverviewPage : Page, IDeviceAware
{
    private static readonly string[] M2ProScreenModes = ["时钟", "图片/GIF"];

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private bool _lightOn = true;
    private bool _screenEnabled = true;
    private int _loadGeneration;

    public OverviewPage()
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
        Render();
        try
        {
            var state = device is IDeviceSummaryProvider summary
                ? await summary.ReadSummaryAsync()
                : await device.ReadStateAsync();
            if (!IsCurrentLoad(device, generation)) return;
            _state = state;
        }
        catch (Exception ex)
        {
            if (!IsCurrentLoad(device, generation)) return;
            _state = _state with { ReadError = ex.Message };
        }
        device.StateChanged += OnStateChanged;
        _state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, _state);
        Render();
    }

    private void OnStateChanged(object? s, DeviceState st)
    {
        if (!ReferenceEquals(s, _device)) return;
        var generation = _loadGeneration;
        _state = st;
        if (_device != null)
            _state = App.ApplicationProfiles.OverlayPreferences(_device.Model.Id, st);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _loadGeneration &&
                ReferenceEquals(s, _device))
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
        if (_device == null || _state == null) return;
        var m = _device.Model;

        DeviceName.Text = m.DisplayName;
        ProtoText.Text = m.Protocol == "legacy64" ? "Legacy HID" : "RongYuan HID";

        var cur = _state.Dpi.FirstOrDefault(d => d.IsCurrent);
        var isMouse = m.Kind == DeviceKind.Mouse;
        DpiLabel.Text = isMouse
            ? m.Protocol == "legacy64" ? "最近确认 DPI" : "当前 DPI"
            : "当前配置";
        DpiValue.Text = isMouse && cur != null ? cur.Value.ToString() : $"板载 1";
        DpiSlot.Text = isMouse
            ? cur != null ? $"档位 {cur.Index + 1}" : "不适用"
            : $"{m.Layers} 层 · 磁轴";
        CycleDpiButton.Visibility = isMouse && m.DpiSlots > 0 ? Visibility.Visible : Visibility.Collapsed;
        RateValue.Text = $"{_state.ReportRate} Hz";
        BatteryLine.Text = _state.ReadError != null && _state.Battery == 0
            ? "电量 — · 状态未知"
            : _state.IsSleeping
                ? $"电量 {_state.Battery}% · 休眠"
                : $"电量 {_state.Battery}% · 唤醒";
        LightSwatch.Background = new SolidColorBrush(ColorHelper.FromArgb(255, _state.Light.Color.R, _state.Light.Color.G, _state.Light.Color.B));
        LightLine.Text = $"{_state.Light.Mode} · 亮度 {_state.Light.Brightness}% · 速度 {_state.Light.Speed}";
        var hasLight = m.Kind == DeviceKind.Keyboard;
        LightRow.Visibility = hasLight ? Visibility.Visible : Visibility.Collapsed;
        LightToggle.Visibility = hasLight ? Visibility.Visible : Visibility.Collapsed;
        CapLightRow.Visibility = hasLight ? Visibility.Visible : Visibility.Collapsed;
        CapScreenRow.Visibility = m.HasScreen ? Visibility.Visible : Visibility.Collapsed;
        ScreenRow.Visibility = m.HasScreen ? Visibility.Visible : Visibility.Collapsed;
        ScreenToggle.Visibility = m.HasScreen ? Visibility.Visible : Visibility.Collapsed;
        ScreenLine.Text = m.Id == "m2pro"
            ? $"显示内容 · {M2ProScreenModes[_state.Screen.Mode == ScreenMode.Clock ? 0 : 1]}"
            : ModeLabel(_state.Screen.Mode) + $" · 亮度 {_state.Screen.Brightness}%";
        var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(m.Id);
        CycleDpiButton.Content = profileMode ? "保存 DPI 档位" : "切换 DPI";
        ScreenToggle.Content = profileMode ? "保存屏幕设置" : "屏幕切换";
        ConnLine.Text = _state.IsSleeping
            ? $"{Conn(_state.Connection)} · 设备休眠"
            : Conn(_state.Connection);
        if (!string.IsNullOrWhiteSpace(_state.ReadError))
            ConnLine.Text += $" · 读取受限";
        LightToggle.Content = profileMode
            ? "保存灯光配置"
            : _state.IsSleeping
                ? "键盘休眠"
                : _lightOn
                    ? "关闭灯光"
                    : "开启灯光";
        LightToggle.IsEnabled = !_state.IsSleeping;
        CycleDpiButton.IsEnabled = !_state.IsSleeping;
        ScreenToggle.IsEnabled = !_state.IsSleeping;

        CapDpi.Text = m.DpiSlots > 0 ? $"{m.DpiSlots} 档 DPI · 最高 {m.ReportRates.Max()} Hz" : $"{m.ReportRates.Max()} Hz";
        CapScreen.Text = m.HasScreen ? $"接收器屏幕 {m.ScreenSize!.Value.W}×{m.ScreenSize.Value.H}" : "无屏幕";
        CapLight.Text = "多区 RGB · 6 种灯效";
        CapMacro.Text = "宏录制 · 回放";
        CapProto.Text = m.Protocol == "legacy64" ? "Legacy 64 字节 Feature" : "RongYuan 9 字节 Feature";
        CapIds.Text = $"VID 0x{m.VendorId:X4} · PID 0x{m.ProductIds.Usb:X4} / 0x{m.ProductIds.Wireless:X4}";

        var productAsset = m.Id switch
        {
            "m5pro" => "ms-appx:///Assets/M5Pro.png",
            "m2pro" => "ms-appx:///Assets/M2Pro.png",
            "mag75max" => "ms-appx:///Assets/Mag75Max.png",
            _ => null,
        };
        ProductImage.Visibility = productAsset != null ? Visibility.Visible : Visibility.Collapsed;
        DeviceCanvas.Visibility = productAsset == null ? Visibility.Visible : Visibility.Collapsed;
        ProductImage.ClearValue(FrameworkElement.MaxWidthProperty);
        ProductImage.ClearValue(FrameworkElement.MaxHeightProperty);
        ProductCard.Width = isMouse ? 360 : 420;
        if (isMouse)
        {
            ProductImage.MaxWidth = 240;
            ProductImage.MaxHeight = 360;
            ProductImage.HorizontalAlignment = HorizontalAlignment.Center;
            ProductImage.VerticalAlignment = VerticalAlignment.Center;
        }
        if (productAsset != null)
        {
            ProductImage.Source = new BitmapImage(new Uri(productAsset));
            DeviceCanvas.Children.Clear();
        }
        else
        {
            DrawDevice(m);
        }
    }

    private static string Conn(ConnectionKind c) => c switch
    {
        ConnectionKind.Usb => "USB 有线",
        ConnectionKind.Wireless24G => "2.4G 无线",
        _ => "蓝牙",
    };

    private static string ModeLabel(ScreenMode m) => m switch
    {
        ScreenMode.Clock => "时钟", ScreenMode.Image => "图片", ScreenMode.Gif => "GIF",
        ScreenMode.Monitor => "系统监控", ScreenMode.Canvas => "自定义画布", _ => "关闭",
    };

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) => new(ColorHelper.FromArgb(a, r, g, b));
    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    private void DrawDevice(DeviceModel m)
    {
        DeviceCanvas.Children.Clear();
        if (m.Kind == DeviceKind.Keyboard) DrawKeyboard();
        else DrawMouse();
    }

    private void DrawMouse()
    {
        // Unified 360x400 coordinate space, centered horizontally.
        var cx = 150.0;
        var body = new Microsoft.UI.Xaml.Shapes.Path
        {
            Fill = Brush(0xFF, 0x26, 0x2B, 0x34),
            Stroke = Brush(0xFF, 0x45, 0x4E, 0x5C),
            StrokeThickness = 1.5,
            Data = new GeometryGroup
            {
                Children =
                {
                    new PathGeometry
                    {
                        Figures =
                        {
                            new PathFigure
                            {
                                StartPoint = new Windows.Foundation.Point(cx, 30),
                                Segments =
                                {
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx + 70, 30), Point2 = new Windows.Foundation.Point(cx + 90, 95), Point3 = new Windows.Foundation.Point(cx + 90, 170) },
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx + 90, 255), Point2 = new Windows.Foundation.Point(cx + 65, 340), Point3 = new Windows.Foundation.Point(cx, 355) },
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx - 65, 340), Point2 = new Windows.Foundation.Point(cx - 90, 255), Point3 = new Windows.Foundation.Point(cx - 90, 170) },
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx - 90, 95), Point2 = new Windows.Foundation.Point(cx - 70, 30), Point3 = new Windows.Foundation.Point(cx, 30) },
                                },
                                IsClosed = true,
                            },
                        },
                    },
                },
            },
        };
        Canvas.SetLeft(body, 0); Canvas.SetTop(body, 10);
        DeviceCanvas.Children.Add(body);

        // Left/right button split.
        var split = new Line { X1 = cx, Y1 = 45, X2 = cx, Y2 = 195, Stroke = Brush(0x80, 0x45, 0x4E, 0x5C), StrokeThickness = 1 };
        Canvas.SetTop(split, 10);
        DeviceCanvas.Children.Add(split);

        // Scroll wheel.
        var wheel = new Border { Width = 18, Height = 52, CornerRadius = new CornerRadius(9), Background = Brush(0xFF, 0x14, 0x18, 0x1E), BorderBrush = Brush(0xFF, 0x45, 0x4E, 0x5C), BorderThickness = new Thickness(1) };
        Canvas.SetLeft(wheel, cx - 9); Canvas.SetTop(wheel, 112);
        DeviceCanvas.Children.Add(wheel);

        var keys = _state?.Keys.Where(k => k.KeyId is "left" or "right" or "middle" or "side1" or "side2" or "dpi").ToList() ?? [];
        foreach (var k in keys)
        {
            var (x, y, bw, bh) = k.KeyId switch
            {
                "left" => (cx - 86.0, 48.0, 82.0, 60.0),
                "right" => (cx + 4.0, 48.0, 82.0, 60.0),
                "middle" => (cx - 9.0, 112.0, 18.0, 52.0),
                "side1" => (cx - 98.0, 142.0, 14.0, 44.0),
                "side2" => (cx - 98.0, 190.0, 14.0, 44.0),
                _ => (0.0, 0.0, 0.0, 0.0),
            };
            if (bw == 0) continue;
            var b = new Border
            {
                Width = bw, Height = bh, CornerRadius = new CornerRadius(4),
                Background = Brush(0x2E, 0x00, 0xA4, 0xEF),
                BorderBrush = Brush(0x99, 0x00, 0xA4, 0xEF),
                BorderThickness = new Thickness(1),
                Tag = k.KeyId,
            };
            Canvas.SetLeft(b, x); Canvas.SetTop(b, y);
            b.PointerPressed += (_, _) => (App.Main as MainWindow)?.NavigateTo("keys");
            DeviceCanvas.Children.Add(b);
        }
    }

    private void DrawKeyboard()
    {
        double pad = 12, gw = (420 - pad * 2) / 18, gh = 30;
        for (var r = 0; r < 6; r++)
            for (var c = 0; c < 18; c++)
            {
                var k = new Border
                {
                    Width = gw - 3, Height = gh - 3, CornerRadius = new CornerRadius(3),
                    Background = Brush(0xFF, 0x1E, 0x22, 0x2A),
                    BorderBrush = Brush(0xFF, 0x3E, 0x46, 0x54),
                    BorderThickness = new Thickness(1),
                };
                Canvas.SetLeft(k, pad + c * gw); Canvas.SetTop(k, pad + r * gh);
                DeviceCanvas.Children.Add(k);
            }
    }

    private async void CycleDpi_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null) return;
        var next = (_state.CurrentDpiIndex + 1) % Math.Max(1, _state.Dpi.Count);
        try
        {
            CycleDpiButton.IsEnabled = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var preferences = App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                preferences.Dpi.CurrentIndex = next;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, preferences);
                _state = _state with
                {
                    CurrentDpiIndex = next,
                    Dpi = _state.Dpi.Select(slot => slot with { IsCurrent = slot.Index == next }).ToList(),
                };
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                ShowOverviewStatus("DPI 已保存", $"档位 {next + 1} 已保存到应用配置。", InfoBarSeverity.Success);
                return;
            }
            await _device.SetCurrentDpiAsync(next);
            await _device.ReadStateAsync();
            ShowOverviewStatus("DPI 已切换", $"档位 {next + 1} 已应用。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowOverviewStatus("DPI 切换失败", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            CycleDpiButton.IsEnabled = _state?.IsSleeping != true;
        }
    }

    private async void LightToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null || _state.IsSleeping) return;
        _lightOn = !_lightOn;
        try
        {
            var light = _state.Light with { Mode = _lightOn ? "波纹" : "关闭" };
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                _state = _state with { Light = light };
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                return;
            }
            await _device.SetLightAsync(light);
            _state = _state with { Light = light };
            Render();
        }
        catch
        {
            _lightOn = !_lightOn;
        }
    }

    private async void ScreenToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null) return;
        try
        {
            ScreenToggle.IsEnabled = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                if (_device.Model.Id == "m2pro")
                {
                    _state = _state with
                    {
                        Screen = _state.Screen with
                        {
                            Mode = _state.Screen.Mode == ScreenMode.Clock
                                ? ScreenMode.Image
                                : ScreenMode.Clock,
                        },
                    };
                }
                else
                {
                    _screenEnabled = !_screenEnabled;
                    _state = _state with
                    {
                        Screen = _state.Screen with { IsLiveSync = _screenEnabled },
                    };
                }
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                ShowOverviewStatus("屏幕切换", "屏幕设置已保存到应用配置。", InfoBarSeverity.Success);
                return;
            }
            if (_device is not RongYuanProvider rongYuan)
                throw new NotSupportedException("当前设备不支持接收器屏幕切换。");
            if (_device.Model.Id == "m2pro")
            {
                var nextMode = _state.Screen.Mode == ScreenMode.Clock ? 1 : 0;
                await rongYuan.SetScreenModeAsync((byte)nextMode);
                _state = _state with
                {
                    Screen = _state.Screen with
                    {
                        Mode = nextMode == 0 ? ScreenMode.Clock : ScreenMode.Image,
                    },
                };
                Render();
                ShowOverviewStatus(
                    "屏幕切换",
                    "已发送传感器屏幕切换命令。",
                    InfoBarSeverity.Success);
            }
            else
            {
                var next = !_screenEnabled;
                await rongYuan.SetScreenMenuAsync(next, 1);
                _screenEnabled = next;
                ShowOverviewStatus(
                    "屏幕切换",
                    "已发送传感器屏幕切换命令。",
                    InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowOverviewStatus("屏幕切换失败", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            ScreenToggle.IsEnabled = _state?.IsSleeping != true;
        }
    }

    private void ShowOverviewStatus(string title, string message, InfoBarSeverity severity)
    {
        OverviewStatusBar.Title = title;
        OverviewStatusBar.Message = message;
        OverviewStatusBar.Severity = severity;
        OverviewStatusBar.IsOpen = true;
    }
}

using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System.Runtime.InteropServices;
using Windows.Storage;
using Windows.Storage.Streams;
using VkDriver.App.Devices;
using VkDriver.App.Services;
using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public sealed partial class ScreenPage : Page, IDeviceAware
{
    private static readonly string[] Modes = ["图片", "GIF"];
    private static readonly string[] Templates = ["极简", "仪表", "双栏", "霓虹", "自由"];
    private static readonly (string Label, string Type)[] WidgetTypes =
    [
        ("时钟", "Time"),
        ("日期", "Date"),
        ("电量", "Battery"),
        ("DPI", "Dpi"),
        ("CPU", "Cpu"),
        ("GPU", "Gpu"),
        ("内存", "Memory"),
        ("文字", "Text"),
    ];
    private static readonly string[] BackgroundStyles = ["纯色", "渐变", "网格"];
    private static readonly string[] Alignments = ["左", "居中", "右"];
    private static readonly string[] Fonts = ["Bahnschrift", "Microsoft YaHei UI", "Consolas"];
    private static readonly string[] DateFormats = ["MM-dd", "MM/dd", "M月d日"];
    private static readonly string[] AccentColors = ["#25D9F8", "#2DD4BF", "#F59E0B", "#FB7185", "#A78BFA", "#FFFFFF"];
    private static readonly string[] BackgroundColors = ["#07131F", "#101014", "#0B132B", "#101A1A", "#17130F", "#000000"];
    private static readonly string[] TextColors = ["#F7FBFF", "#D8E7F5", "#FFFFFF", "#A7F3D0", "#FDE68A", "#FCA5A5"];
    private static readonly string[] BackdropColors = ["#07131F", "#0B1722", "#111827", "#1F2937", "#3B0764", "#000000"];

    private readonly SystemMonitor _monitor = new();
    private readonly List<byte[]> _imageFrames = [];
    private readonly List<byte[]> _gifFrames = [];
    private readonly List<byte[]> _m2ProFrames = [];
    private IDeviceProvider? _device;
    private DeviceState? _state;
    private DevicePreferences? _preferences;
    private string _mode = "图片";
    private (int W, int H) _size = (160, 80);
    private StorageFile? _staticFile;
    private StorageFile? _gifFile;
    private BitmapImage? _staticPreview;
    private BitmapImage? _gifPreview;
    private byte[] _lastFrame = [];
    private int _gifFrameDelayMs = 66;
    private int _previewVersion;
    private int _m2ProSelectedFrame = -1;
    private bool _syncing;
    private bool _pushing;
    private bool _pushAgain;
    private DateTime _lastPush = DateTime.MinValue;
    private DateTime _lastClockSync = DateTime.MinValue;
    private int _loadGeneration;
    private readonly Dictionary<string, WidgetVisual> _widgetVisuals = new();
    private ScreenWidgetSettings? _selectedWidget;
    private WidgetDragMode _widgetDragMode;
    private Windows.Foundation.Point _widgetDragStart;
    private (double X, double Y, double W, double H) _widgetStartRect;

    public ScreenPage()
    {
        InitializeComponent();
        _syncing = true;
        TimeScaleSlider.Maximum = 1.3;
        TimeScaleSlider.Minimum = 0.75;
        WidgetWidthBox.Maximum = 160;
        WidgetWidthBox.Minimum = 10;
        WidgetHeightBox.Maximum = 80;
        WidgetHeightBox.Minimum = 8;
        WidgetTextScaleSlider.Minimum = 0.6;
        WidgetTextScaleSlider.Maximum = 1.8;
        _syncing = false;
        Unloaded += (_, _) => DetachDeviceAndInvalidateLoad();
    }

    private ScreenDesignSettings Design => _preferences!.Screen;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.ScreenClockAutoSync.StatusChanged += ScreenClockAutoSync_StatusChanged;
        OnDeviceChanged(App.Devices.Current);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        App.ScreenClockAutoSync.StatusChanged -= ScreenClockAutoSync_StatusChanged;
        DetachDeviceAndInvalidateLoad();
        base.OnNavigatedFrom(e);
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        if (_device != null) _device.StateChanged -= OnStateChanged;
        var generation = ++_loadGeneration;
        _device = device;
        if (device == null) return;
        var isM2Pro = string.Equals(device.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase);
        _imageFrames.Clear();
        _gifFrames.Clear();
        _m2ProFrames.Clear();
        _staticPreview = null;
        _gifPreview = null;

        try
        {
            _state = DeviceState.CreatePlaceholder(device.Model) with
            {
                Screen = new ScreenState(
                    isM2Pro ? ScreenMode.Clock : ScreenMode.Image,
                    70,
                    false),
            };
            _preferences = App.ApplicationProfiles.GetPreferences(device.Model.Id);
            _state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, _state);
            var profileMode =
                App.ApplicationProfiles.IsApplicationProfileActive(device.Model.Id);
            ApplyReceiverButton.Content =
                profileMode ? "保存到配置" : "写入接收器";
            M2ProWriteButton.Content =
                profileMode ? "保存到配置" : "写入接收器";
            SyncClockButton.Content =
                profileMode ? "保存到配置" : "同步时间";
            _size = device.Model.ScreenSize ?? (160, 80);
            PageTitle.Text = isM2Pro ? "接收器屏幕" : "屏幕";
            // The page-level save button already persists the full screen state.
            // Hide the two specialized hardware actions in profile mode so there
            // is only one configuration-save control.
            SyncClockButton.Visibility =
                profileMode ? Visibility.Collapsed : Visibility.Visible;
            M2ProWriteButton.Visibility =
                profileMode ? Visibility.Collapsed : Visibility.Visible;
            SwitchScreenButton.Visibility = Visibility.Visible;
            SwitchScreenButton.Content = "屏幕切换";
            DesignSummaryCard.Visibility = isM2Pro ? Visibility.Collapsed : Visibility.Visible;
            M2ProScreenWorkspace.Visibility = isM2Pro ? Visibility.Visible : Visibility.Collapsed;
            GenericScreenWorkspace.Visibility = isM2Pro ? Visibility.Collapsed : Visibility.Visible;
            WidgetHeightBox.Maximum = _size.H;
            WidgetWidthBox.Maximum = _size.W;
            Design.Normalize(_size.W, _size.H);
            _mode = _state.Screen.Mode == ScreenMode.Gif ? "GIF" : "图片";
            _monitor.Sample();
            SwitchScreenButton.IsEnabled = device is RongYuanProvider;

            CapsText.Text = $"{_size.W}×{_size.H} · {device.Model.Protocol}";
            ModeSegment.ItemsSource = Modes;
            TemplateSegment.ItemsSource = Templates;
            BackgroundSegment.ItemsSource = BackgroundStyles;
            AlignmentSegment.ItemsSource = Alignments;
            WidgetFontBox.ItemsSource = Fonts;
            WidgetAlignSegment.ItemsSource = Alignments;
            WidgetTypeBox.ItemsSource = WidgetTypes.Select(item => item.Label).ToArray();
            WidgetTypeBox.SelectedIndex = 0;
            BuildColorSwatches();
            BuildWidgetSwatches();
            Render();
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "vkdriver-screen.log"),
                    $"{DateTimeOffset.Now:O} init failed{Environment.NewLine}{ex}{Environment.NewLine}");
            }
            catch
            {
            }
            WarnBar.Severity = InfoBarSeverity.Error;
            WarnBar.Title = "屏幕编辑初始化失败";
            WarnBar.Message = ex.Message;
            WarnBar.IsOpen = true;
            return;
        }

        try
        {
            var state = device is IDeviceSummaryProvider summary
                ? await summary.ReadSummaryAsync()
                : await device.ReadStateAsync();
            if (!IsCurrentLoad(device, generation)) return;
            _state = state;
            _state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, _state);
            _mode = _state.Screen.Mode == ScreenMode.Gif ? "GIF" : "图片";
            await RestoreCachedScreenFramesAsync(isM2Pro, device, generation);
            if (!IsCurrentLoad(device, generation)) return;
            device.StateChanged += OnStateChanged;
            Render();
            if (isM2Pro) UpdateM2ProFrameList();
        }
        catch (Exception ex)
        {
            if (!IsCurrentLoad(device, generation)) return;
            WarnBar.Severity = InfoBarSeverity.Warning;
            WarnBar.Title = "屏幕状态读取受限";
            WarnBar.Message = ex.Message;
            WarnBar.IsOpen = true;
        }
    }

    private void OnStateChanged(object? sender, DeviceState state)
    {
        if (!ReferenceEquals(sender, _device)) return;
        var generation = _loadGeneration;
        _state = _device == null
            ? state
            : App.ApplicationProfiles.OverlayPreferences(_device.Model.Id, state);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _loadGeneration &&
                ReferenceEquals(sender, _device))
            {
                Render();
            }
        });
    }

    private async Task RestoreCachedScreenFramesAsync(
        bool isM2Pro,
        IDeviceProvider device,
        int generation)
    {
        var frames = _preferences?.ScreenFrames;
        if (frames == null || frames.Count == 0) return;
        try
        {
            if (isM2Pro)
            {
                _m2ProFrames.Clear();
                _m2ProFrames.AddRange(frames.Select(frame => frame.ToArray()));
                _m2ProSelectedFrame = 0;
                var delay = Math.Clamp(_preferences!.ScreenFrameDelayMs, 10, 255);
                M2ProPlaybackDelayBox.Value = delay;
                UpdateM2ProFrameList();
                return;
            }

            var target = _mode == "GIF" ? _gifFrames : _imageFrames;
            target.Clear();
            target.AddRange(frames.Select(frame => frame.ToArray()));
            if (_mode == "GIF")
                _gifFrameDelayMs = Math.Clamp(_preferences!.ScreenFrameDelayMs, 10, 255);
            using var bitmap = Rgb565ToBitmap(target[0], _size.W, _size.H);
            var preview = await BitmapToBitmapImageAsync(bitmap);
            if (!IsCurrentLoad(device, generation)) return;
            if (_mode == "GIF") _gifPreview = preview;
            else _staticPreview = preview;
            _lastFrame = target[0];
        }
        catch
        {
        }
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
        _syncing = true;
        Design.Normalize(_size.W, _size.H);

        ModeSegment.SetSelected(Math.Max(0, Array.IndexOf(Modes, _mode)));
        TemplateSegment.SetSelected(Math.Max(0, Array.IndexOf(Templates, Design.Template)));
        BackgroundSegment.SetSelected(Math.Max(0, Array.IndexOf(BackgroundStyles, Design.BackgroundStyle)));
        AlignmentSegment.SetSelected(Math.Max(0, Array.IndexOf(Alignments, Design.Alignment)));
        TimeScaleSlider.Value = Design.TimeScale;
        DateFormatBox.SelectedIndex = Math.Max(0, Array.IndexOf(DateFormats, Design.DateFormat));
        ShowDate.IsChecked = Design.ShowDate;
        ShowWeek.IsChecked = Design.ShowWeek;
        ShowBattery.IsChecked = Design.ShowBattery;
        ShowDpi.IsChecked = Design.ShowDpi;
        ShowSeconds.IsChecked = Design.ShowSeconds;
        ShowAccentLine.IsChecked = Design.ShowAccentLine;
        MonCpu.IsChecked = Design.ShowCpu;
        MonGpu.IsChecked = Design.ShowGpu;
        MonMem.IsChecked = Design.ShowMemory;
        AutoSyncClockToggle.IsOn = Design.AutoSyncClockEnabled;
        AutoSyncIntervalBox.Value =
            Math.Clamp(Design.AutoSyncClockIntervalMinutes, 1, 1440);
        AutoSyncIntervalBox.IsEnabled = Design.AutoSyncClockEnabled;
        UpdateAutoSyncStatus();
        AccentHexBox.Text = Design.AccentColor;
        BackgroundHexBox.Text = Design.BackgroundColor;
        TextHexBox.Text = Design.TextColor;

        var designVisible = _mode is "时钟" or "监控";
        var isFree = Design.Template == "自由";
        DesignCard.Visibility = designVisible ? Visibility.Visible : Visibility.Collapsed;
        ContentCard.Visibility = designVisible && !isFree ? Visibility.Visible : Visibility.Collapsed;
        ImagePanel.Visibility = _mode == "图片" ? Visibility.Visible : Visibility.Collapsed;
        GifPanel.Visibility = _mode == "GIF" ? Visibility.Visible : Visibility.Collapsed;
        MonitorPanel.Visibility = _mode == "监控" ? Visibility.Visible : Visibility.Collapsed;
        LiveSync.Visibility = _mode == "监控" ? Visibility.Visible : Visibility.Collapsed;
        FreeCanvasTools.Visibility = designVisible && isFree
            ? Visibility.Visible
            : Visibility.Collapsed;
        GlobalAlignmentRow.Visibility = designVisible && !isFree ? Visibility.Visible : Visibility.Collapsed;
        GlobalTimeScaleRow.Visibility = designVisible && !isFree ? Visibility.Visible : Visibility.Collapsed;
        GlobalDateFormatRow.Visibility = designVisible && !isFree ? Visibility.Visible : Visibility.Collapsed;
        GlobalTextColorPanel.Visibility = designVisible && !isFree ? Visibility.Visible : Visibility.Collapsed;

        DesignSummary.Text = $"{Design.Template} · {Design.BackgroundStyle} · {Design.Alignment}";
        DesignSubSummary.Text = $"{_size.W}×{_size.H} RGB565 · {Design.AccentColor}";
        ImageResolutionHint.Text = $"支持 PNG、JPG、BMP。图像会缩放到 {_size.W}×{_size.H} 后写入。";
        ScreenPreviewHost.Width = _size.W;
        ScreenPreviewHost.Height = _size.H;
        UpdateSwatchSelection();
        _syncing = false;
        RebuildWidgetEditor(designVisible && Design.Template == "自由" && WidgetGuidesToggle.IsOn);
        DrawPreview();
    }

    private async void DrawPreview()
    {
        if (_preferences == null || _state == null) return;
        var version = ++_previewVersion;

        if (_mode is "图片" or "GIF")
        {
            ScreenPreviewImage.Source = _mode == "图片" ? _staticPreview : _gifPreview;
            var frames = _mode == "图片" ? _imageFrames : _gifFrames;
            if (frames.Count > 0) _lastFrame = frames[0];
            ScreenMeta.Text = _mode == "图片"
                ? (_imageFrames.Count > 0 ? "单帧图片 · 等待写入" : "尚未选择图片")
                : (_gifFrames.Count > 0 ? $"{_gifFrames.Count} 帧 · {1000.0 / _gifFrameDelayMs:0.#} fps" : "尚未选择 GIF");
            return;
        }

        using var bitmap = _mode == "关闭"
            ? ScreenRenderer.Blank()
            : ScreenRenderer.RenderDesign(
                Design,
                ModeEnum(_mode),
                _state.Battery,
                _state.Dpi.FirstOrDefault(d => d.IsCurrent)?.Value ?? 0,
                _monitor.Cpu,
                _monitor.Gpu,
                _monitor.Memory,
                DateTime.Now,
                _size.W,
                _size.H);
        _lastFrame = ScreenRenderer.ToRgb565(bitmap, _size.W, _size.H);
        var image = await BitmapToBitmapImageAsync(bitmap);
        if (version != _previewVersion) return;
        ScreenPreviewImage.Source = image;
        ScreenMeta.Text = _mode switch
        {
            "时钟" => "内置时钟已同步 · 本地预览自动更新",
            "监控" => $"{SelectedMonitorSeconds()} 秒刷新 · 本地渲染",
            "关闭" => "屏幕关闭",
            _ => "",
        };
    }

    private async Task Push(bool force = false)
    {
        if (_device == null || _state == null || _preferences == null) return;
        if (!force && !LiveSync.IsOn) return;
        if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
        {
            _state = _state with
            {
                Screen = _state.Screen with
                {
                    Mode = ModeEnum(_mode),
                    Brightness = _state.Screen.Brightness,
                },
            };
            App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
            var frames = _mode == "图片" ? _imageFrames : _mode == "GIF" ? _gifFrames : [];
            if (frames.Count > 0)
            {
                App.ApplicationProfiles.CaptureScreenFrames(
                    _device.Model.Id,
                    frames,
                    _size.W,
                    _size.H,
                    _mode == "GIF" ? _gifFrameDelayMs : 100);
            }
            WarnBar.Severity = InfoBarSeverity.Success;
            WarnBar.Title = "已保存到配置";
            WarnBar.Message = "屏幕画面与显示模式已保存到当前应用配置。";
            WarnBar.IsOpen = true;
            return;
        }
        if (_pushing)
        {
            if (force) _pushAgain = true;
            return;
        }

        _pushing = true;
        WarnBar.IsOpen = false;
        try
        {
            await _device.SetScreenAsync(_state.Screen with
            {
                Mode = ModeEnum(_mode),
                Brightness = _state.Screen.Brightness,
            });

            if (_mode is "图片" or "GIF")
            {
                var frames = _mode == "图片" ? _imageFrames : _gifFrames;
                if (frames.Count == 0) throw new InvalidOperationException($"请选择{(_mode == "图片" ? "图片" : " GIF")}。");
                if (_device is RongYuanProvider rongYuan)
                {
                    var frameCount = frames.Count;
                    var progress = new Progress<double>(value =>
                        ScreenMeta.Text = $"写入中 {value:P0} · {frameCount} 帧");
                    await rongYuan.PushAnimationAsync(
                        frames,
                        _size.W,
                        _size.H,
                        _mode == "GIF" ? _gifFrameDelayMs : 0,
                        progress);
                }
                else
                {
                    await _device.PushFrameAsync(frames[0], _size.W, _size.H);
                }
                App.ApplicationProfiles.CaptureScreenFrames(
                    _device.Model.Id,
                    frames,
                    _size.W,
                    _size.H,
                    _mode == "GIF" ? _gifFrameDelayMs : 100);
            }
            else
            {
                if (_device is RongYuanProvider rongYuan && _mode == "时钟")
                    await rongYuan.SyncScreenClockAsync();
                await _device.PushFrameAsync(_lastFrame, _size.W, _size.H);
            }

            ScreenMeta.Text = _mode switch
            {
                "图片" => "图片已写入",
                "GIF" => "GIF 已写入",
                "监控" => "监控画面已写入",
                "关闭" => "屏幕已关闭",
                _ => "时钟画面已写入",
            };
        }
        catch (Exception ex)
        {
            WarnBar.Severity = InfoBarSeverity.Error;
            WarnBar.Title = "屏幕写入失败";
            WarnBar.Message = ex.Message;
            WarnBar.IsOpen = true;
        }
        finally
        {
            _lastPush = DateTime.Now;
            _pushing = false;
            if (_pushAgain)
            {
                _pushAgain = false;
                await Push(force: true);
            }
        }
    }

    private async void PickImage_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickFileAsync("图片", ".png", ".jpg", ".jpeg", ".bmp");
        if (file == null) return;
        try
        {
            _staticFile = file;
            await LoadStaticImageAsync();
            DrawPreview();
        }
        catch (Exception ex)
        {
            ShowError("图片载入失败", ex);
        }
    }

    private async void PickGif_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickFileAsync("GIF", ".gif");
        if (file == null) return;
        try
        {
            _gifFile = file;
            await LoadGifAsync();
            DrawPreview();
        }
        catch (Exception ex)
        {
            ShowError("GIF 载入失败", ex);
        }
    }

    private async Task<StorageFile?> PickFileAsync(string label, params string[] filters)
    {
        if (App.Main is not MainWindow window) return null;
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
        };
        foreach (var filter in filters) picker.FileTypeFilter.Add(filter);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.WindowHwnd);
        try
        {
            return await picker.PickSingleFileAsync();
        }
        catch (Exception ex)
        {
            ShowError($"{label}选择失败", ex);
            return null;
        }
    }

    private async Task LoadStaticImageAsync()
    {
        if (_staticFile == null) return;
        var decoded = await DecodeImageAsync(
            await File.ReadAllBytesAsync(_staticFile.Path),
            SelectedImageScaleMode(),
            maxFrames: 1,
            forceFirstFrame: false);
        _imageFrames.Clear();
        _imageFrames.AddRange(decoded.Frames);
        _staticPreview = await PngToBitmapImageAsync(decoded.PreviewPng);
        ImageInfo.Text = $"{_staticFile.Name} · {ImageScaleBox.SelectedIndex switch { 1 => "填充", 2 => "拉伸", _ => "适配" }}";
    }

    private async Task LoadGifAsync()
    {
        if (_gifFile == null) return;
        _gifFrameDelayMs = SelectedGifDelay();
        var decoded = await DecodeImageAsync(
            await File.ReadAllBytesAsync(_gifFile.Path),
            ScreenScaleMode.Fit,
            MaxAnimationFrames(),
            forceFirstFrame: true);
        _gifFrames.Clear();
        _gifFrames.AddRange(decoded.Frames);
        _gifPreview = new BitmapImage();
        using var stream = await _gifFile.OpenReadAsync();
        await _gifPreview.SetSourceAsync(stream);
        GifInfo.Text = $"{_gifFile.Name} · {_gifFrames.Count} 帧 · {1000.0 / _gifFrameDelayMs:0.#} fps";
    }

    private static async Task<DecodedImage> DecodeImageAsync(
        byte[] bytes,
        ScreenScaleMode scaleMode,
        int maxFrames,
        bool forceFirstFrame,
        int width = ScreenRenderer.Width,
        int height = ScreenRenderer.Height)
    {
        return await Task.Run(() =>
        {
            using var stream = new MemoryStream(bytes);
            using var image = System.Drawing.Image.FromStream(
                stream,
                useEmbeddedColorManagement: false,
                validateImageData: true);
            var count = 1;
            if (forceFirstFrame)
            {
                try { count = image.GetFrameCount(FrameDimension.Time); }
                catch { count = 1; }
            }
            count = Math.Clamp(count, 1, maxFrames);
            var frames = new List<byte[]>(count);
            byte[] previewPng = [];
            for (var i = 0; i < count; i++)
            {
                if (count > 1) image.SelectActiveFrame(FrameDimension.Time, i);
                using var resized = ScreenRenderer.Resize(image, scaleMode, width, height);
                frames.Add(ScreenRenderer.ToRgb565(resized, width, height));
                if (i == 0)
                {
                    using var png = new MemoryStream();
                    resized.Save(png, ImageFormat.Png);
                    previewPng = png.ToArray();
                }
            }
            return new DecodedImage(frames, previewPng, count);
        });
    }

    private static async Task<BitmapImage> PngToBitmapImageAsync(byte[] png)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    private static async Task<BitmapImage> BitmapToBitmapImageAsync(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return await PngToBitmapImageAsync(stream.ToArray());
    }

    private async void ApplyToReceiver_Click(object sender, RoutedEventArgs e)
    {
        if (_device != null &&
            _state != null &&
            App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
        {
            if (string.Equals(_device.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase))
                M2ProWrite_Click(sender, e);
            else
                await Push(force: true);
            return;
        }
        if (string.Equals(_device?.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase))
        {
            M2ProWrite_Click(sender, e);
            return;
        }
        await Push(force: true);
    }

    private async void SyncClockOnly_Click(object sender, RoutedEventArgs e) =>
        await SyncReceiverClockAsync(showError: true);

    private async void SwitchScreen_Click(object sender, RoutedEventArgs e)
    {
        var device = _device;
        if (device is not RongYuanProvider rongYuan)
        {
            ShowError("当前设备不支持此操作。", new NotSupportedException());
            return;
        }

        try
        {
            SwitchScreenButton.IsEnabled = false;
            WarnBar.IsOpen = false;
            var isM2Pro = string.Equals(device.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase);
            if (App.ApplicationProfiles.IsApplicationProfileActive(device.Model.Id) &&
                _state != null)
            {
                if (isM2Pro)
                {
                    var nextMode = _state.Screen.Mode == ScreenMode.Clock ? 1 : 0;
                    _state = _state with
                    {
                        Screen = _state.Screen with
                        {
                            Mode = nextMode == 0 ? ScreenMode.Clock : ScreenMode.Image,
                        },
                    };
                    if (_preferences != null)
                        _preferences.Screen.Legacy64ScreenMode = nextMode;
                }
                else
                {
                    var nextLiveSync = !_state.Screen.IsLiveSync;
                    _state = _state with
                    {
                        Screen = _state.Screen with { IsLiveSync = nextLiveSync },
                    };
                }
                if (_preferences != null)
                    App.ApplicationProfiles.SavePreferences(device.Model.Id, _preferences);
                App.ApplicationProfiles.CaptureState(device.Model.Id, _state);
                Render();
                WarnBar.Severity = InfoBarSeverity.Success;
                WarnBar.Title = "已保存到配置";
                WarnBar.Message = "屏幕切换设置已保存到当前应用配置。";
                WarnBar.IsOpen = true;
                return;
            }
            if (isM2Pro)
            {
                var nextMode = _state?.Screen.Mode == ScreenMode.Clock ? 1 : 0;
                await rongYuan.SetScreenModeAsync((byte)nextMode);
            }
            else
            {
                await rongYuan.SetScreenMenuAsync(false, 1);
            }
            WarnBar.Severity = InfoBarSeverity.Success;
            WarnBar.Title = "屏幕切换";
            WarnBar.Message = "已发送传感器屏幕切换命令。";
            WarnBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowError("屏幕切换失败", ex);
        }
        finally
        {
            SwitchScreenButton.IsEnabled = _device is RongYuanProvider;
        }
    }

    private async Task SyncReceiverClockAsync(bool showError)
    {
        if (_device is not RongYuanProvider rongYuan) return;
        if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
        {
            if (_state != null)
            {
                _mode = "时钟";
                _state = _state with
                {
                    Screen = _state.Screen with { Mode = ScreenMode.Clock },
                };
                if (_preferences != null)
                    _preferences.Screen.Legacy64ScreenMode = 0;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences!);
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
            }
            if (showError)
            {
                WarnBar.Severity = InfoBarSeverity.Success;
                WarnBar.Title = "已保存到配置";
                WarnBar.Message = "时钟显示设置已保存到当前应用配置。";
                WarnBar.IsOpen = true;
            }
            return;
        }

        var isM2Pro = string.Equals(_device.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase);
        if (!isM2Pro && _mode != "时钟") return;
        try
        {
            await rongYuan.SyncScreenClockAsync();
            _lastClockSync = DateTime.Now;
            App.ScreenClockAutoSync.RecordManualSync(_device.Model.Id);
            if (!showError) return;
            WarnBar.Severity = InfoBarSeverity.Success;
            WarnBar.Title = "时间同步";
            WarnBar.Message = $"已同步为 {DateTime.Now:yyyy-MM-dd HH:mm:ss}。";
            WarnBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            if (!showError) return;
            WarnBar.Severity = InfoBarSeverity.Error;
            WarnBar.Title = "时钟同步失败";
            WarnBar.Message = ex.Message;
            WarnBar.IsOpen = true;
        }
    }

    private void RefreshPreview_Click(object sender, RoutedEventArgs e) => DrawPreview();

    private void ModeSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing || index < 0 || index >= Modes.Length) return;
        _mode = Modes[index];
        Render();
        if (_mode == "时钟" || _mode == "监控") DrawPreview();
    }

    private void TemplateSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing || index < 0 || index >= Templates.Length) return;
        Design.Template = Templates[index];
        SaveDesign();
    }

    private void BackgroundSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing || index < 0 || index >= BackgroundStyles.Length) return;
        Design.BackgroundStyle = BackgroundStyles[index];
        SaveDesign();
    }

    private void AlignmentSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing || index < 0 || index >= Alignments.Length) return;
        Design.Alignment = Alignments[index];
        SaveDesign();
    }

    private void TimeScaleSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _preferences == null) return;
        Design.TimeScale = Math.Round(e.NewValue, 2);
        SaveDesign();
    }

    private void AutoSyncClockToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || _preferences == null || _device == null) return;
        AutoSyncIntervalBox.IsEnabled = AutoSyncClockToggle.IsOn;
        _preferences.Screen.AutoSyncClockEnabled = AutoSyncClockToggle.IsOn;
        _preferences.Screen.AutoSyncClockIntervalMinutes =
            Math.Clamp((int)Math.Round(AutoSyncIntervalBox.Value), 1, 1440);
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
        App.ScreenClockAutoSync.RefreshSchedule(
            syncImmediately: AutoSyncClockToggle.IsOn);
    }

    private void AutoSyncIntervalBox_ValueChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || _preferences == null || _device == null || double.IsNaN(args.NewValue))
            return;
        var interval = Math.Clamp((int)Math.Round(args.NewValue), 1, 1440);
        _preferences.Screen.AutoSyncClockIntervalMinutes = interval;
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
        if (_preferences.Screen.AutoSyncClockEnabled)
            App.ScreenClockAutoSync.RefreshSchedule(syncImmediately: true);
    }

    private void ScreenClockAutoSync_StatusChanged(
        object? sender,
        ScreenClockSyncStatus status)
    {
        DispatcherQueue.TryEnqueue(() => RenderAutoSyncStatus(status));
    }

    private void UpdateAutoSyncStatus()
    {
        if (_device == null) return;
        RenderAutoSyncStatus(App.ScreenClockAutoSync.GetStatus(_device.Model.Id));
    }

    private void RenderAutoSyncStatus(ScreenClockSyncStatus status)
    {
        if (_device == null ||
            !string.Equals(
                _device.Model.Id,
                status.DeviceId,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!status.Enabled)
        {
            AutoSyncStatusText.Text = "自动同步已关闭";
            return;
        }
        if (status.IsSynchronizing)
        {
            AutoSyncStatusText.Text = "正在向接收器同步时间…";
            return;
        }
        if (status.LastSuccessAt is { } successAt)
        {
            var next = status.NextSyncAt is { } nextAt
                ? $" · 下次 {nextAt:HH:mm:ss}"
                : string.Empty;
            AutoSyncStatusText.Text =
                $"上次{status.LastTrigger ?? "自动"}同步 {successAt:HH:mm:ss}{next}";
            return;
        }
        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            AutoSyncStatusText.Text = $"同步失败：{status.LastError}";
            return;
        }
        AutoSyncStatusText.Text = $"已启用 · 每 {status.IntervalMinutes} 分钟同步";
    }

    private void DateFormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || DateFormatBox.SelectedIndex < 0) return;
        Design.DateFormat = DateFormats[Math.Clamp(DateFormatBox.SelectedIndex, 0, DateFormats.Length - 1)];
        SaveDesign();
    }

    private void DisplayOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing || _preferences == null) return;
        Design.ShowDate = ShowDate.IsChecked == true;
        Design.ShowWeek = ShowWeek.IsChecked == true;
        Design.ShowBattery = ShowBattery.IsChecked == true;
        Design.ShowDpi = ShowDpi.IsChecked == true;
        Design.ShowSeconds = ShowSeconds.IsChecked == true;
        Design.ShowAccentLine = ShowAccentLine.IsChecked == true;
        Design.ShowCpu = MonCpu.IsChecked == true;
        Design.ShowGpu = MonGpu.IsChecked == true;
        Design.ShowMemory = MonMem.IsChecked == true;
        SaveDesign();
    }

    private async void ImageScaleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _staticFile == null) return;
        try
        {
            await LoadStaticImageAsync();
            DrawPreview();
        }
        catch (Exception ex)
        {
            ShowError("图片缩放失败", ex);
        }
    }

    private void GifFpsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _gifFile == null) return;
        _gifFrameDelayMs = SelectedGifDelay();
        GifInfo.Text = $"{_gifFile.Name} · {_gifFrames.Count} 帧 · {1000.0 / _gifFrameDelayMs:0.#} fps";
    }

    private void MonRateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        DrawPreview();
    }

    private void RebuildWidgetEditor(bool enabled)
    {
        EditorCanvas.Children.Clear();
        _widgetVisuals.Clear();
        EditorCanvas.IsHitTestVisible = enabled;
        if (!enabled)
        {
            _selectedWidget = null;
            return;
        }

        Design.Normalize(_size.W, _size.H);
        if (_selectedWidget == null || Design.Widgets.All(w => w.Id != _selectedWidget.Id))
            _selectedWidget = Design.Widgets.FirstOrDefault();

        var accent = ParseColor(Design.AccentColor);
        foreach (var widget in Design.Widgets)
        {
            var handle = new Border
            {
                Width = 8,
                Height = 8,
                Background = new SolidColorBrush(accent),
                BorderBrush = new SolidColorBrush(Colors.White),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -4, -4),
                Visibility = Visibility.Collapsed,
            };
            ToolTipService.SetToolTip(handle, "拖动调整控件大小");
            handle.PointerPressed += WidgetResize_PointerPressed;

            var label = new TextBlock
            {
                Text = WidgetLabel(widget),
                FontSize = 6,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(2, 1, 0, 0),
                IsHitTestVisible = false,
            };
            var content = new Grid { Background = new SolidColorBrush(ColorHelper.FromArgb(20, 255, 255, 255)) };
            content.Children.Add(label);
            content.Children.Add(handle);

            var box = new Border
            {
                Width = widget.Width,
                Height = widget.Height,
                Tag = widget,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(150, accent.R, accent.G, accent.B)),
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(ColorHelper.FromArgb(35, accent.R, accent.G, accent.B)),
                Child = content,
            };
            ToolTipService.SetToolTip(box, "拖动移动控件");
            box.PointerPressed += WidgetMove_PointerPressed;
            Canvas.SetLeft(box, widget.X);
            Canvas.SetTop(box, widget.Y);
            EditorCanvas.Children.Add(box);
            _widgetVisuals[widget.Id] = new WidgetVisual(box, handle, label);
        }
        UpdateWidgetSelectionVisuals();
        UpdateWidgetSizeControls();
    }

    private void WidgetMove_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { Tag: ScreenWidgetSettings widget } box) return;
        BeginWidgetDrag(box, widget, WidgetDragMode.Move, e);
    }

    private void WidgetResize_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border handle ||
            handle.Parent is not Grid grid ||
            grid.Parent is not Border { Tag: ScreenWidgetSettings widget } box)
            return;
        BeginWidgetDrag(box, widget, WidgetDragMode.Resize, e);
    }

    private void BeginWidgetDrag(
        Border box,
        ScreenWidgetSettings widget,
        WidgetDragMode mode,
        PointerRoutedEventArgs e)
    {
        _selectedWidget = widget;
        _widgetDragMode = mode;
        _widgetDragStart = e.GetCurrentPoint(EditorCanvas).Position;
        _widgetStartRect = (widget.X, widget.Y, widget.Width, widget.Height);
        box.CapturePointer(e.Pointer);
        UpdateWidgetSelectionVisuals();
        UpdateWidgetSizeControls();
        e.Handled = true;
    }

    private void EditorCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_selectedWidget == null || _widgetDragMode == WidgetDragMode.None) return;
        var point = e.GetCurrentPoint(EditorCanvas).Position;
        var dx = point.X - _widgetDragStart.X;
        var dy = point.Y - _widgetDragStart.Y;

        if (_widgetDragMode == WidgetDragMode.Move)
        {
            _selectedWidget.X = Math.Clamp(_widgetStartRect.X + dx, 0, _size.W - _selectedWidget.Width);
            _selectedWidget.Y = Math.Clamp(_widgetStartRect.Y + dy, 0, _size.H - _selectedWidget.Height);
        }
        else
        {
            _selectedWidget.Width = Math.Round(Math.Clamp(
                _widgetStartRect.W + dx,
                10,
                _size.W - _selectedWidget.X));
            _selectedWidget.Height = Math.Round(Math.Clamp(
                _widgetStartRect.H + dy,
                8,
                _size.H - _selectedWidget.Y));
        }

        if (_widgetVisuals.TryGetValue(_selectedWidget.Id, out var visual))
        {
            Canvas.SetLeft(visual.Box, _selectedWidget.X);
            Canvas.SetTop(visual.Box, _selectedWidget.Y);
            visual.Box.Width = _selectedWidget.Width;
            visual.Box.Height = _selectedWidget.Height;
        }
        UpdateWidgetSizeControls();
        e.Handled = true;
    }

    private void EditorCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_widgetDragMode == WidgetDragMode.None) return;
        _widgetDragMode = WidgetDragMode.None;
        EditorCanvas.ReleasePointerCaptures();
        SaveWidgetLayout();
        e.Handled = true;
    }

    private void AddWidget_Click(object sender, RoutedEventArgs e)
    {
        if (WidgetTypeBox.SelectedIndex < 0 || WidgetTypeBox.SelectedIndex >= WidgetTypes.Length) return;
        var item = WidgetTypes[WidgetTypeBox.SelectedIndex];
        var widget = new ScreenWidgetSettings
        {
            Id = Guid.NewGuid().ToString("N"),
            Type = item.Type,
            Text = item.Type == "Text" ? "自定义文字" : item.Label,
            X = 8,
            Y = 8,
            Width = item.Type is "Time" ? 76 : 54,
            Height = item.Type is "Time" ? 28 : 14,
        };
        Design.Widgets.Add(widget);
        _selectedWidget = widget;
        SaveWidgetLayout(rebuildEditor: true);
    }

    private void DeleteWidget_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedWidget == null) return;
        Design.Widgets.RemoveAll(widget => widget.Id == _selectedWidget.Id);
        _selectedWidget = Design.Widgets.FirstOrDefault();
        SaveWidgetLayout(rebuildEditor: true);
    }

    private void ResetWidgets_Click(object sender, RoutedEventArgs e)
    {
        Design.Widgets = ScreenDesignSettings.CreateDefaultWidgets();
        _selectedWidget = Design.Widgets.FirstOrDefault();
        SaveWidgetLayout(rebuildEditor: true);
    }

    private void WidgetSize_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || _selectedWidget == null || double.IsNaN(args.NewValue)) return;
        _selectedWidget.Width = Math.Clamp(args.NewValue, 10, _size.W - _selectedWidget.X);
        _selectedWidget.Height = Math.Clamp(
            WidgetHeightBox.Value is double height && !double.IsNaN(height) ? height : _selectedWidget.Height,
            8,
            _size.H - _selectedWidget.Y);
        SaveWidgetLayout();
    }

    private void WidgetText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || _selectedWidget?.Type != "Text") return;
        _selectedWidget.Text = WidgetTextBox.Text;
        SaveWidgetLayout();
    }

    private void WidgetFont_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _selectedWidget == null || WidgetFontBox.SelectedItem is not string font) return;
        _selectedWidget.FontFamily = font;
        SaveWidgetLayout();
    }

    private void WidgetAlign_SelectionChanged(object? sender, int index)
    {
        if (_syncing || _selectedWidget == null || index < 0 || index >= Alignments.Length) return;
        _selectedWidget.Alignment = Alignments[index];
        SaveWidgetLayout();
    }

    private void WidgetTextScale_ValueChanged(
        object sender,
        Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _selectedWidget == null) return;
        _selectedWidget.TextScale = Math.Round(e.NewValue, 2);
        SaveWidgetLayout();
    }

    private void WidgetBackdrop_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || _selectedWidget == null) return;
        _selectedWidget.ShowBackdrop = WidgetBackdropToggle.IsOn;
        WidgetBackdropColorPanel.Visibility = WidgetBackdropToggle.IsOn
            ? Visibility.Visible
            : Visibility.Collapsed;
        SaveWidgetLayout();
    }

    private void WidgetDateFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _selectedWidget?.Type != "Date" || WidgetDateFormatBox.SelectedIndex < 0) return;
        Design.DateFormat = DateFormats[
            Math.Clamp(WidgetDateFormatBox.SelectedIndex, 0, DateFormats.Length - 1)];
        SaveWidgetLayout();
    }

    private void WidgetGuides_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || _preferences == null || _state == null) return;
        RebuildWidgetEditor(
            Design.Template == "自由" &&
            (_mode is "时钟" or "监控") &&
            WidgetGuidesToggle.IsOn);
    }

    private void WidgetColorHex_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: string kind } box) return;
        ApplyWidgetColor(kind, box.Text);
    }

    private void WidgetColorHex_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter ||
            sender is not TextBox { Tag: string kind } box)
            return;
        ApplyWidgetColor(kind, box.Text);
        e.Handled = true;
    }

    private void ApplyWidgetColor(string kind, string value)
    {
        if (_selectedWidget == null) return;
        var normalized = "";
        if (!string.IsNullOrWhiteSpace(value))
        {
            if (!IsHexColor(value)) return;
            normalized = value.StartsWith('#')
                ? value.ToUpperInvariant()
                : "#" + value.ToUpperInvariant();
        }
        switch (kind)
        {
            case "Text":
                _selectedWidget.TextColor = normalized;
                break;
            case "Accent":
                _selectedWidget.AccentColor = normalized;
                break;
            case "Backdrop":
                _selectedWidget.BackdropColor = string.IsNullOrWhiteSpace(normalized)
                    ? "#0B1722"
                    : normalized;
                break;
        }
        SaveWidgetLayout();
    }

    private void SaveWidgetLayout(bool rebuildEditor = false)
    {
        if (_device == null || _preferences == null) return;
        Design.Normalize(_size.W, _size.H);
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
        if (rebuildEditor) Render();
        else
        {
            DrawPreview();
            UpdateWidgetSizeControls();
            UpdateWidgetSelectionVisuals();
        }
    }

    private void UpdateWidgetSelectionVisuals()
    {
        if (_preferences == null) return;
        var accent = ParseColor(Design.AccentColor);
        foreach (var widget in Design.Widgets)
        {
            if (!_widgetVisuals.TryGetValue(widget.Id, out var visual)) continue;
            var selected = widget == _selectedWidget;
            visual.Box.BorderBrush = new SolidColorBrush(
                selected ? accent : ColorHelper.FromArgb(130, accent.R, accent.G, accent.B));
            visual.Box.BorderThickness = new Thickness(selected ? 2 : 1);
            visual.Box.Background = new SolidColorBrush(
                selected
                    ? ColorHelper.FromArgb(45, accent.R, accent.G, accent.B)
                    : ColorHelper.FromArgb(5, 255, 255, 255));
            visual.Handle.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            visual.Label.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
        SelectedWidgetText.Text = _selectedWidget == null
            ? "未选择控件"
            : $"{WidgetLabel(_selectedWidget)} · {_selectedWidget.X:0},{_selectedWidget.Y:0} · " +
              $"{_selectedWidget.Width:0}×{_selectedWidget.Height:0}";
        _syncing = true;
        WidgetTextBox.Visibility = _selectedWidget?.Type == "Text"
            ? Visibility.Visible
            : Visibility.Collapsed;
        WidgetTextBox.Text = _selectedWidget?.Text ?? "";
        WidgetFontBox.SelectedItem = _selectedWidget?.FontFamily ?? Fonts[0];
        WidgetAlignSegment.SetSelected(Math.Max(0, Array.IndexOf(
            Alignments,
            _selectedWidget?.Alignment ?? "居中")));
        WidgetTextColorBox.Text = _selectedWidget?.TextColor ?? "";
        WidgetAccentColorBox.Text = _selectedWidget?.AccentColor ?? "";
        WidgetTextScaleSlider.Value = _selectedWidget?.TextScale ?? 1;
        WidgetBackdropToggle.IsOn = _selectedWidget?.ShowBackdrop == true;
        WidgetBackdropColorBox.Text = _selectedWidget?.BackdropColor ?? "#0B1722";
        var widgetType = _selectedWidget?.Type;
        WidgetAccentColorPanel.Visibility = widgetType is "Battery" or "Dpi" or "Cpu" or "Gpu" or "Memory"
            ? Visibility.Visible
            : Visibility.Collapsed;
        WidgetBackdropColorPanel.Visibility = _selectedWidget?.ShowBackdrop == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        WidgetDateFormatPanel.Visibility = widgetType == "Date"
            ? Visibility.Visible
            : Visibility.Collapsed;
        WidgetDateFormatBox.SelectedIndex = Math.Max(
            0,
            Array.IndexOf(DateFormats, Design.DateFormat));
        UpdateWidgetSwatchSelection();
        _syncing = false;
    }

    private void UpdateWidgetSizeControls()
    {
        _syncing = true;
        WidgetWidthBox.Value = _selectedWidget?.Width ?? double.NaN;
        WidgetHeightBox.Value = _selectedWidget?.Height ?? double.NaN;
        _syncing = false;
    }

    private static string WidgetLabel(ScreenWidgetSettings widget) => widget.Type switch
    {
        "Time" => "时钟",
        "Date" => "日期",
        "Battery" => "电量",
        "Dpi" => "DPI",
        "Cpu" => "CPU",
        "Gpu" => "GPU",
        "Memory" => "内存",
        _ => string.IsNullOrWhiteSpace(widget.Text) ? "文字" : widget.Text,
    };

    private enum WidgetDragMode { None, Move, Resize }

    private void BuildColorSwatches()
    {
        BuildSwatches(AccentSwatches, AccentColors, "Accent");
        BuildSwatches(BackgroundSwatches, BackgroundColors, "Background");
        BuildSwatches(TextSwatches, TextColors, "Text");
    }

    private void BuildWidgetSwatches()
    {
        BuildSwatches(WidgetTextSwatches, TextColors, "WidgetText", 20);
        BuildSwatches(WidgetAccentSwatches, AccentColors, "WidgetAccent", 20);
        BuildSwatches(WidgetBackdropSwatches, BackdropColors, "WidgetBackdrop", 20);
    }

    private void BuildSwatches(StackPanel panel, string[] colors, string kind, double size = 24)
    {
        panel.Children.Clear();
        foreach (var color in colors)
        {
            var swatch = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 4),
                Background = new SolidColorBrush(ParseColor(color)),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                Tag = $"{kind}:{color}",
            };
            swatch.PointerPressed += Swatch_PointerPressed;
            ToolTipService.SetToolTip(swatch, color);
            panel.Children.Add(swatch);
        }
    }

    private void UpdateSwatchSelection()
    {
        UpdateSwatchSelection(AccentSwatches, $"Accent:{Design.AccentColor}");
        UpdateSwatchSelection(BackgroundSwatches, $"Background:{Design.BackgroundColor}");
        UpdateSwatchSelection(TextSwatches, $"Text:{Design.TextColor}");
    }

    private static void UpdateSwatchSelection(StackPanel panel, string selectedTag)
    {
        foreach (var child in panel.Children.OfType<Border>())
        {
            var selected = string.Equals(child.Tag as string, selectedTag, StringComparison.OrdinalIgnoreCase);
            child.BorderBrush = selected
                ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["VkAccentBrush"]
                : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
            child.BorderThickness = new Thickness(selected ? 3 : 1);
        }
    }

    private void Swatch_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { Tag: string tag }) return;
        var parts = tag.Split(':', 2);
        if (parts.Length != 2) return;
        if (parts[0] is "WidgetText" or "WidgetAccent" or "WidgetBackdrop")
        {
            var widgetKind = parts[0] switch
            {
                "WidgetText" => "Text",
                "WidgetAccent" => "Accent",
                _ => "Backdrop",
            };
            ApplyWidgetColor(widgetKind, parts[1]);
            return;
        }
        ApplyColor(parts[0], parts[1]);
    }

    private void UpdateWidgetSwatchSelection()
    {
        UpdateSwatchSelection(
            WidgetTextSwatches,
            string.IsNullOrWhiteSpace(_selectedWidget?.TextColor)
                ? ""
                : $"WidgetText:{_selectedWidget.TextColor}");
        UpdateSwatchSelection(
            WidgetAccentSwatches,
            string.IsNullOrWhiteSpace(_selectedWidget?.AccentColor)
                ? ""
                : $"WidgetAccent:{_selectedWidget.AccentColor}");
        UpdateSwatchSelection(
            WidgetBackdropSwatches,
            $"WidgetBackdrop:{_selectedWidget?.BackdropColor ?? "#0B1722"}");
    }

    private void ColorHex_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: string kind } box) return;
        ApplyColor(kind, box.Text);
    }

    private void ColorHex_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || sender is not TextBox { Tag: string kind } box) return;
        ApplyColor(kind, box.Text);
        e.Handled = true;
    }

    private void ApplyColor(string kind, string value)
    {
        if (!IsHexColor(value)) return;
        value = value.StartsWith('#') ? value.ToUpperInvariant() : "#" + value.ToUpperInvariant();
        switch (kind)
        {
            case "Accent": Design.AccentColor = value; break;
            case "Background": Design.BackgroundColor = value; break;
            case "Text": Design.TextColor = value; break;
        }
        AccentHexBox.Text = Design.AccentColor;
        BackgroundHexBox.Text = Design.BackgroundColor;
        TextHexBox.Text = Design.TextColor;
        SaveDesign();
    }

    private void SaveDesign()
    {
        if (_device == null || _preferences == null) return;
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
        Render();
    }

    private void ShowError(string title, Exception ex)
    {
        WarnBar.Severity = InfoBarSeverity.Error;
        WarnBar.Title = title;
        WarnBar.Message = ex.Message;
        WarnBar.IsOpen = true;
    }

    private int SelectedMonitorSeconds() =>
        new[] { 1, 2, 5 }[Math.Clamp(MonRateBox.SelectedIndex, 0, 2)];

    private ScreenScaleMode SelectedImageScaleMode() => ImageScaleBox.SelectedIndex switch
    {
        1 => ScreenScaleMode.Fill,
        2 => ScreenScaleMode.Stretch,
        _ => ScreenScaleMode.Fit,
    };

    private int SelectedGifDelay()
    {
        var fps = new[] { 5, 10, 15, 20 }[Math.Clamp(GifFpsBox.SelectedIndex, 0, 3)];
        return Math.Clamp(1000 / fps, 1, byte.MaxValue);
    }

    private void M2ProNewFrame_Click(object sender, RoutedEventArgs e)
    {
        _m2ProFrames.Add(new byte[_size.W * _size.H * 2]);
        UpdateM2ProFrameList(selectLast: true);
    }

    private async void M2ProImportImage_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickFileAsync("图片", ".png", ".jpg", ".jpeg", ".bmp");
        if (file == null) return;
        try
        {
            var decoded = await DecodeImageAsync(
                await File.ReadAllBytesAsync(file.Path),
                ScreenScaleMode.Fit,
                maxFrames: 1,
                forceFirstFrame: false,
                width: _size.W,
                height: _size.H);
            _m2ProFrames.Add(decoded.Frames[0]);
            UpdateM2ProFrameList(selectLast: true);
            M2ProFrameInfo.Text = $"{file.Name} · {_size.W}×{_size.H}";
        }
        catch (Exception ex)
        {
            ShowError("M2 Pro 图片载入失败", ex);
        }
    }

    private async void M2ProImportGif_Click(object sender, RoutedEventArgs e)
    {
        var file = await PickFileAsync("GIF", ".gif");
        if (file == null) return;
        try
        {
            var decoded = await DecodeImageAsync(
                await File.ReadAllBytesAsync(file.Path),
                ScreenScaleMode.Fit,
                MaxAnimationFrames(),
                forceFirstFrame: true,
                width: _size.W,
                height: _size.H);
            _m2ProFrames.AddRange(decoded.Frames);
            UpdateM2ProFrameList(selectLast: true);
            M2ProFrameInfo.Text = $"{file.Name} · {decoded.Frames.Count} 帧";
        }
        catch (Exception ex)
        {
            ShowError("M2 Pro GIF 载入失败", ex);
        }
    }

    private async void M2ProRestoreClock_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not RongYuanProvider rongYuan ||
            !string.Equals(_device.Model.Id, "m2pro", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            WarnBar.IsOpen = false;
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "M2ProClock.gif");
            if (!File.Exists(path))
                throw new FileNotFoundException("未找到随驱动附带的时钟动画资源。", path);

            var decoded = await DecodeImageAsync(
                await File.ReadAllBytesAsync(path),
                ScreenScaleMode.Fit,
                MaxAnimationFrames(),
                forceFirstFrame: true,
                width: _size.W,
                height: _size.H);
            _m2ProFrames.Clear();
            _m2ProFrames.AddRange(decoded.Frames);
            _m2ProSelectedFrame = 0;
            UpdateM2ProFrameList();
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                App.ApplicationProfiles.CaptureScreenFrames(
                    _device.Model.Id,
                    _m2ProFrames,
                    _size.W,
                    _size.H,
                    80);
                if (_state != null)
                {
                    _state = _state with
                    {
                        Screen = _state.Screen with { Mode = ScreenMode.Image },
                    };
                    App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                }
                M2ProFrameInfo.Text = $"原厂动画已保存到配置 · {_m2ProFrames.Count} 帧";
                WarnBar.Severity = InfoBarSeverity.Success;
                WarnBar.Title = "已保存到配置";
                WarnBar.Message = "原厂动画已保存到当前应用配置。";
                WarnBar.IsOpen = true;
                return;
            }
            M2ProFrameInfo.Text = $"正在恢复原厂动画 · {_m2ProFrames.Count} 帧";

            var progress = new Progress<double>(value =>
                M2ProFrameInfo.Text = $"正在写入原厂动画 {value:P0} · {_m2ProFrames.Count} 帧");
            await rongYuan.PushAnimationAsync(
                _m2ProFrames,
                _size.W,
                _size.H,
                80,
                progress);
            await rongYuan.SetScreenModeAsync(1);
            App.ApplicationProfiles.CaptureScreenFrames(
                _device.Model.Id,
                _m2ProFrames,
                _size.W,
                _size.H,
                80);
            M2ProFrameInfo.Text = $"原厂动画已恢复 · {_m2ProFrames.Count} 帧";
            WarnBar.Severity = InfoBarSeverity.Success;
            WarnBar.Title = "原厂动画已恢复";
            WarnBar.Message = "已写入原厂动画并切换到图片/GIF 显示。";
            WarnBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowError("恢复原厂动画失败", ex);
        }
    }

    private void M2ProDeleteFrame_Click(object sender, RoutedEventArgs e)
    {
        if (_m2ProSelectedFrame < 0 || _m2ProSelectedFrame >= _m2ProFrames.Count) return;
        _m2ProFrames.RemoveAt(_m2ProSelectedFrame);
        UpdateM2ProFrameList(selectLast: false);
    }

    private void M2ProFrameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = M2ProFrameList.SelectedIndex;
        if (index < 0 || index >= _m2ProFrames.Count) return;
        _m2ProSelectedFrame = index;
        _ = ShowM2ProFrameAsync();
    }

    private void UpdateM2ProFrameList(bool? selectLast = null)
    {
        var target = selectLast == true
            ? _m2ProFrames.Count - 1
            : Math.Min(_m2ProSelectedFrame, _m2ProFrames.Count - 1);
        M2ProFrameList.ItemsSource = Enumerable.Range(1, _m2ProFrames.Count)
            .Select(index => $"帧 {index}")
            .ToList();
        M2ProFrameCountText.Text = $"{_m2ProFrames.Count} 帧";
        _m2ProSelectedFrame = target;
        M2ProFrameList.SelectedIndex = target;
        if (target >= 0) _ = ShowM2ProFrameAsync();
        else
        {
            M2ProPreviewImage.Source = null;
            M2ProFrameInfo.Text = "请导入图片或新建空白帧";
        }
    }

    private async Task ShowM2ProFrameAsync()
    {
        if (_m2ProSelectedFrame < 0 || _m2ProSelectedFrame >= _m2ProFrames.Count) return;
        using var bitmap = Rgb565ToBitmap(_m2ProFrames[_m2ProSelectedFrame], _size.W, _size.H);
        M2ProPreviewImage.Source = await BitmapToBitmapImageAsync(bitmap);
        M2ProFrameInfo.Text = $"帧 {_m2ProSelectedFrame + 1} / {_m2ProFrames.Count} · {_size.W}×{_size.H}";
    }

    private async void M2ProWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        var profileMode =
            App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id);
        if (profileMode && _m2ProFrames.Count == 0 &&
            _state?.Screen.Mode != ScreenMode.Clock)
        {
            ShowError("请先导入至少一帧图片。", new InvalidOperationException("图片数据为空"));
            return;
        }
        if (!profileMode && _m2ProFrames.Count == 0)
        {
            ShowError("请先导入至少一帧图片。", new InvalidOperationException("图片数据为空"));
            return;
        }
        if (profileMode)
        {
            if (_state != null)
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
            App.ApplicationProfiles.CaptureScreenFrames(
                _device.Model.Id,
                _m2ProFrames,
                _size.W,
                _size.H,
                Math.Clamp((int)Math.Round(M2ProPlaybackDelayBox.Value), 10, 255));
            M2ProFrameInfo.Text = _m2ProFrames.Count > 0
                ? $"已保存到配置 · {_m2ProFrames.Count} 帧"
                : "已保存到配置 · 时钟模式";
            WarnBar.Severity = InfoBarSeverity.Success;
            WarnBar.Title = "已保存到配置";
            WarnBar.Message = _m2ProFrames.Count > 0
                ? "接收器画面设置已保存到当前应用配置。"
                : "时钟显示设置已保存到当前应用配置。";
            WarnBar.IsOpen = true;
            return;
        }
        try
        {
            M2ProFrameInfo.Text = "正在写入接收器…";
            if (_device is RongYuanProvider rongYuan)
            {
                var delay = Math.Clamp((int)Math.Round(M2ProPlaybackDelayBox.Value), 10, 255);
                var progress = new Progress<double>(value =>
                    M2ProFrameInfo.Text = $"正在写入 {value:P0} · {_m2ProFrames.Count} 帧");
                await rongYuan.PushAnimationAsync(
                    _m2ProFrames,
                    _size.W,
                    _size.H,
                    delay,
                    progress);
                await rongYuan.SetScreenModeAsync(1);
                App.ApplicationProfiles.CaptureScreenFrames(
                    _device.Model.Id,
                    _m2ProFrames,
                    _size.W,
                    _size.H,
                    delay);
            }
            else
            {
                throw new NotSupportedException("当前设备不支持接收器屏幕写入。");
            }
            M2ProFrameInfo.Text = $"已写入 {_m2ProFrames.Count} 帧";
            WarnBar.Severity = InfoBarSeverity.Success;
            WarnBar.Title = "屏幕已写入";
            WarnBar.Message = $"接收器画面已更新，共 {_m2ProFrames.Count} 帧。";
            WarnBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            ShowError("M2 Pro 屏幕写入失败", ex);
        }
    }

    private static Bitmap Rgb565ToBitmap(byte[] frame, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        var bits = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[Math.Abs(bits.Stride)];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var offset = (y * width + x) * 2;
                    var value = (ushort)((frame[offset] << 8) | frame[offset + 1]);
                    row[x * 3] = (byte)((value & 0x1F) * 255 / 31);
                    row[x * 3 + 1] = (byte)(((value >> 5) & 0x3F) * 255 / 63);
                    row[x * 3 + 2] = (byte)(((value >> 11) & 0x1F) * 255 / 31);
                }
                Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, row.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(bits);
        }
        return bitmap;
    }

    private int MaxAnimationFrames()
    {
        var memory = Math.Max(1, _device?.Model.ScreenMemorySize ?? 5) * 1024 * 1024;
        var frameBytes = _size.W * _size.H * 2;
        const int block = 4 * 1024;
        var frameMemory = (int)Math.Ceiling(frameBytes / (double)block) * block;
        return Math.Clamp((memory - block) / Math.Max(1, frameMemory) - 5, 1, byte.MaxValue);
    }

    private static ScreenMode ModeEnum(string mode) => mode switch
    {
        "图片" => ScreenMode.Image,
        "GIF" => ScreenMode.Gif,
        "监控" => ScreenMode.Monitor,
        "关闭" => ScreenMode.Off,
        _ => ScreenMode.Clock,
    };

    private static string ModeName(ScreenMode mode) => mode switch
    {
        ScreenMode.Image => "图片",
        ScreenMode.Gif => "GIF",
        ScreenMode.Monitor => "监控",
        ScreenMode.Off => "关闭",
        _ => "时钟",
    };

    private static bool IsHexColor(string value)
    {
        value = value.TrimStart('#');
        return value.Length == 6 && value.All(c => Uri.IsHexDigit(c));
    }

    private static Windows.UI.Color ParseColor(string value)
    {
        value = value.TrimStart('#');
        return value.Length == 6 &&
               byte.TryParse(value[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
               byte.TryParse(value.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) &&
               byte.TryParse(value.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)
            ? ColorHelper.FromArgb(255, r, g, b)
            : ColorHelper.FromArgb(255, 37, 217, 248);
    }

    private sealed record DecodedImage(IReadOnlyList<byte[]> Frames, byte[] PreviewPng, int SourceFrames);
    private sealed record WidgetVisual(Border Box, Border Handle, TextBlock Label);
}

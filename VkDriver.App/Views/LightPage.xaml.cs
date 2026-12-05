using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Controls;
using VkDriver.App.Devices;
using VkDriver.App.Services;
using VkDriver.Core.Devices;
using VkDriver.Core.Protocols;
using Windows.UI;

namespace VkDriver.App.Views;

public sealed partial class LightPage : Page, IDeviceAware
{
    private static readonly string[] Effects =
    [
        "关闭", "常亮", "呼吸", "波纹", "随波逐流", "繁星点点", "川流不息", "如影随形", "峰峦叠嶂", "正弦波",
        "彩云流动", "百花争艳", "一石二鸟", "峰回路转", "多彩纵横", "漫天飞雪",
        "流星", "动态呼吸", "光谱循环", "自定义", "音乐律动",
    ];

    private static readonly Color[] Palette =
    [
        ColorHelper.FromArgb(0xFF, 0x00, 0xD4, 0xFF),
        ColorHelper.FromArgb(0xFF, 0x21, 0xD4, 0x9C),
        ColorHelper.FromArgb(0xFF, 0xFF, 0xC8, 0x33),
        ColorHelper.FromArgb(0xFF, 0xFF, 0x66, 0x7A),
        ColorHelper.FromArgb(0xFF, 0xAE, 0x7C, 0xFF),
        ColorHelper.FromArgb(0xFF, 0x4E, 0x8B, 0xFF),
        ColorHelper.FromArgb(0xFF, 0xF0, 0xF4, 0xFA),
    ];

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private bool _initialized;
    private bool _editorMode;
    private bool _syncing;
    private Color _accent = ColorHelper.FromArgb(0xFF, 0x00, 0xA4, 0xEF);
    private Color _brush = ColorHelper.FromArgb(0xFF, 0x00, 0xD4, 0xFF);
    private string _effect = "常亮";
    private bool _dazzle;
    private readonly Random _random = new(17);
    private readonly Dictionary<string, Color> _customColors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _effectButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Dictionary<string, Color>> _customLayerCache = [];
    private DispatcherQueueTimer? _previewTimer;
    private double _previewPhase;
    private double _triggerPhase;
    private string? _triggerKeyId;
    private CancellationTokenSource? _readCancellation;
    private ReadProgressAnimator? _readProgressAnimator;

    public LightPage()
    {
        InitializeComponent();
        _initialized = true;
        BuildEffectButtons();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => OnDeviceChanged(App.Devices.Current);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _readCancellation?.Cancel();
        _readProgressAnimator?.Dispose();
        _previewTimer?.Stop();
        base.OnNavigatedFrom(e);
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        _device = device;
        if (device == null) return;
        _customLayerCache.Clear();
        DeviceState state;
        try
        {
            state = device is Ry5088Provider keyboard
                ? DeviceState.CreatePlaceholder(device.Model) with
                {
                    Light = await keyboard.ReadLightStateAsync(),
                }
                : device is IDeviceSummaryProvider summary
                    ? await summary.ReadSummaryAsync()
                    : await device.ReadStateAsync();
        }
        catch (Exception ex)
        {
            state = App.ApplicationProfiles.OverlayPreferences(
                device.Model.Id,
                DeviceState.CreatePlaceholder(device.Model));
            RenderDeviceState(device, state);
            ShowStatus(
                $"暂时无法读取键盘灯光：{ex.Message}",
                InfoBarSeverity.Warning,
                "灯光读取失败");
            return;
        }

        state = App.ApplicationProfiles.OverlayPreferences(device.Model.Id, state);
        RenderDeviceState(device, state);
    }

    private void RenderDeviceState(IDeviceProvider device, DeviceState state)
    {
        _state = state;
        ApplyLightButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "应用到设备");
        ApplyCustomLayerButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "写入自定义层");
        DeviceChip.Text = $"{device.Model.DisplayName} · {device.Model.Layers} 个灯光层";
        ModeSegment.ItemsSource = ["灯光", "灯光编辑"];
        _syncing = true;
        ModeSegment.SetSelected(0);
        _effect = state.Light.Mode;
        UpdateEffectSelection();
        EffectChip.Text = _effect;
        BrightnessSlider.Value = state.Light.Brightness;
        SpeedSlider.Value = state.Light.Speed;
        _accent = ColorHelper.FromArgb(0xFF, state.Light.Color.R, state.Light.Color.G, state.Light.Color.B);
        _dazzle = state.Light.Dazzle;
        DazzleToggle.IsOn = _dazzle;
        _syncing = false;
        BuildColorRows();
        RenderMode();
        ApplyAccent(_accent);
        UpdatePreviewPlayback();
    }

    private void BuildColorRows()
    {
        PresetColorRow.Children.Clear();
        EditorColorRow.Children.Clear();
        foreach (var color in Palette)
        {
            var preset = new Button
            {
                Width = 38,
                Height = 38,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(19),
                Background = new SolidColorBrush(color),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x80, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Tag = color,
            };
            preset.Click += (_, _) => SetAccent(color);
            PresetColorRow.Children.Add(preset);

            var editor = new Button
            {
                Width = 38,
                Height = 38,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(19),
                Background = new SolidColorBrush(color),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x80, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Tag = color,
            };
            editor.Click += (_, _) => SetBrush(color);
            EditorColorRow.Children.Add(editor);
        }
        UpdateColorChips();
    }

    private void BuildEffectButtons()
    {
        _effectButtons.Clear();
        EffectGridPanel.Children.Clear();
        for (var index = 0; index < Effects.Length; index++)
        {
            var effect = Effects[index];
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = effect,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                Tag = effect,
                Height = 38,
                MinHeight = 38,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(4),
            };
            button.Click += (_, _) =>
            {
                if (button.Tag is not string selected) return;
                _effect = selected;
                UpdateEffectSelection();
                EffectChip.Text = selected;
                _previewPhase = 0;
                _triggerPhase = 0;
                UpdatePreviewPlayback();
            };
            Grid.SetRow(button, index / 4);
            Grid.SetColumn(button, index % 4);
            EffectGridPanel.Children.Add(button);
            _effectButtons[effect] = button;
        }
        UpdateEffectSelection();
    }

    private void UpdateEffectSelection()
    {
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var normal = (Brush)Application.Current.Resources["ControlFillColorDefaultBrush"];
        var accentText = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
        var normalText = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        foreach (var (effect, button) in _effectButtons)
        {
            var selected = string.Equals(effect, _effect, StringComparison.Ordinal);
            button.Background = selected ? accent : normal;
            if (button.Content is TextBlock label)
                label.Foreground = selected ? accentText : normalText;
        }
    }

    private void RenderMode()
    {
        PresetPanel.Visibility = _editorMode ? Visibility.Collapsed : Visibility.Visible;
        EditorPanel.Visibility = _editorMode ? Visibility.Visible : Visibility.Collapsed;
        EditorHint.Visibility = _editorMode ? Visibility.Visible : Visibility.Collapsed;
        KeyboardBoard.VisualMode = _editorMode
            ? MagKeyboardVisualMode.LightingEditor
            : MagKeyboardVisualMode.Lighting;
        KeyboardBoard.IsMultiSelect = false;
        KeyboardBoard.SetSelection(KeyboardBoard.SelectedKeyId ?? "k32");
        UpdatePreviewPlayback();
    }

    private async void ModeSegment_SelectionChanged(object? sender, int index)
    {
        if (!_initialized || _syncing) return;
        _editorMode = index == 1;
        RenderMode();
        if (_editorMode) await LoadCustomLayerAsync();
    }

    private void SetAccent(Color color)
    {
        _accent = color;
        ApplyAccent(color);
        UpdateColorChips();
    }

    private void ApplyAccent(Color color)
    {
        UpdateColorChips();
        EffectChip.Text = _effect;
        if (!_syncing) UpdatePreviewPlayback();
    }

    private void SetBrush(Color color)
    {
        _brush = color;
        UpdateColorChips();
    }

    private void UpdateColorChips()
    {
        CurrentColorChip.Background = new SolidColorBrush(_accent);
        BrushColorChip.Background = new SolidColorBrush(_brush);
        if (AccentColorPicker != null && AccentColorPicker.Color != _accent)
        {
            _syncing = true;
            AccentColorPicker.Color = _accent;
            ColorHexBox.Text = ToHex(_accent);
            BrushHexBox.Text = ToHex(_brush);
            _syncing = false;
        }
        if (ColorHexBox != null && ColorHexBox.Text != ToHex(_accent))
        {
            _syncing = true;
            ColorHexBox.Text = ToHex(_accent);
            _syncing = false;
        }
        if (BrushHexBox != null && BrushHexBox.Text != ToHex(_brush))
        {
            _syncing = true;
            BrushHexBox.Text = ToHex(_brush);
            _syncing = false;
        }
        if (AccentRedBox != null)
        {
            _syncing = true;
            AccentRedBox.Value = _accent.R;
            AccentGreenBox.Value = _accent.G;
            AccentBlueBox.Value = _accent.B;
            _syncing = false;
        }
        var accentEnabled = !_dazzle;
        if (AccentColorPicker != null) AccentColorPicker.IsEnabled = accentEnabled;
        if (PresetColorRow != null)
        {
            PresetColorRow.IsHitTestVisible = accentEnabled;
            PresetColorRow.Opacity = accentEnabled ? 1 : 0.45;
        }
        if (AccentColorControls != null)
        {
            AccentColorControls.IsHitTestVisible = accentEnabled;
            AccentColorControls.Opacity = accentEnabled ? 1 : 0.45;
        }
    }

    private void KeyboardBoard_KeyClicked(object? sender, string keyId)
    {
        if (!_editorMode)
        {
            _triggerKeyId = keyId;
            _triggerPhase = 0;
            UpdatePreviewPlayback();
            ApplyPresetPreviewFrame();
            return;
        }
        KeyboardBoard.SetLighting(keyId, _brush);
        _customColors[keyId] = _brush;
        CacheCurrentLayer();
    }

    private void AccentColorPicker_ColorChanged(object sender, ColorChangedEventArgs args)
    {
        if (_syncing || _dazzle) return;
        SetAccent(args.NewColor);
    }

    private void DazzleToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _dazzle = DazzleToggle.IsOn;
        UpdatePreviewPlayback();
    }

    private void BrushHueSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || BrushColorChip == null) return;
        SetBrush(HsvToRgb((int)e.NewValue, 0.80, 1.0));
    }

    private void BrightnessSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (!_initialized || BrightnessValueText == null) return;
        var level = (int)Math.Round(e.NewValue / 25d, MidpointRounding.AwayFromZero);
        BrightnessValueText.Text = $"{(int)e.NewValue}% · {level}档";
        if (!_syncing) UpdatePreviewPlayback();
    }

    private void SpeedSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (!_initialized || SpeedValueText == null) return;
        SpeedValueText.Text = $"{(int)e.NewValue} 级";
        if (!_syncing) UpdatePreviewPlayback();
    }

    private void DirectionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized && !_syncing) UpdatePreviewPlayback();
    }

    private void LivePreviewToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initialized && !_syncing) UpdatePreviewPlayback();
    }

    private void ColorHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || ColorHexBox == null) return;
        if (TryParseHex(ColorHexBox.Text, out var color)) SetAccent(color);
    }

    private void RgbInput_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || AccentRedBox == null || AccentGreenBox == null || AccentBlueBox == null) return;
        SetAccent(ColorHelper.FromArgb(
            0xFF,
            ToColorChannel(AccentRedBox.Value),
            ToColorChannel(AccentGreenBox.Value),
            ToColorChannel(AccentBlueBox.Value)));
    }

    private void BrushHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || BrushHexBox == null) return;
        if (TryParseHex(BrushHexBox.Text, out var color)) SetBrush(color);
    }

    private void RandomizeColors_Click(object sender, RoutedEventArgs e)
    {
        var ids = KeyboardBoard.KeyIds.ToArray();
        for (var index = 0; index < ids.Length; index++)
        {
            var color = HsvToRgb((index * 47 + _random.Next(0, 30)) % 360, 0.78, 1.0);
            KeyboardBoard.SetLighting(ids[index], color);
        }
        SyncCustomColorsFromBoard();
        CacheCurrentLayer();
        ShowStatus("已生成一组随机逐键颜色。", InfoBarSeverity.Success, "颜色已生成");
    }

    private void FillSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = KeyboardBoard.SelectedKeys.ToList();
        if (selected.Count == 0)
        {
            ShowStatus("请先选择至少一个键位。", InfoBarSeverity.Warning);
            return;
        }
        KeyboardBoard.SetLighting(selected, _brush);
        SyncCustomColorsFromBoard();
        CacheCurrentLayer();
        ShowStatus($"已填充 {selected.Count} 个键位。", InfoBarSeverity.Success);
    }

    private void ClearLayer_Click(object sender, RoutedEventArgs e)
    {
        KeyboardBoard.ClearLighting();
        _customColors.Clear();
        CacheCurrentLayer();
        ShowStatus("当前自定义灯光层已清空。", InfoBarSeverity.Success);
    }

    private async void ShowEyedropperInfo_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "取色器",
            Content = "可从当前键盘预览中拾取颜色。该交互将在逐键灯效协议接入后启用。",
            CloseButtonText = "知道了",
            DefaultButton = ContentDialogButton.Close,
        };
        await dialog.ShowAsync();
    }

    private async void ReadLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        var readProgress = BeginReadProgress(out var cancellation);
        ReadLightButton.IsEnabled = false;
        var readCompleted = false;
        try
        {
            if (_device != null)
            {
                var state = _device is Ry5088Provider keyboard
                    ? DeviceState.CreatePlaceholder(_device.Model) with
                    {
                        Light = await keyboard.ReadLightStateAsync(cancellation.Token),
                    }
                    : _device is IDeviceSummaryProvider summary
                        ? await summary.ReadSummaryAsync(cancellation.Token)
                        : await _device.ReadStateAsync(cancellation.Token);
                _state = state;
                _syncing = true;
                BrightnessSlider.Value = state.Light.Brightness;
                SpeedSlider.Value = state.Light.Speed;
                _effect = state.Light.Mode;
                _accent = ColorHelper.FromArgb(0xFF, state.Light.Color.R, state.Light.Color.G, state.Light.Color.B);
                _dazzle = state.Light.Dazzle;
                DazzleToggle.IsOn = _dazzle;
                _syncing = false;
                ApplyAccent(_accent);
                var customLayerRead = !_editorMode ||
                    await LoadCustomLayerAsync(cancellation.Token, force: true);
                readCompleted =
                    !state.IsSleeping &&
                    string.IsNullOrWhiteSpace(state.ReadError) &&
                    customLayerRead;
            }
            if (_state?.IsSleeping == true)
                ShowStatus("键盘处于休眠状态，请先唤醒键盘。", InfoBarSeverity.Warning, "键盘休眠");
            else if (readCompleted)
                ShowStatus("已读取当前灯光状态。", InfoBarSeverity.Success, "读取完成");
            if (readCompleted)
                await readProgress.CompleteAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "读取失败");
        }
        finally
        {
            _syncing = false;
            readProgress.Dispose();
            EndReadProgress(readProgress, cancellation);
            ReadLightButton.IsEnabled = true;
        }
    }

    private ReadProgressAnimator BeginReadProgress(out CancellationTokenSource cancellation)
    {
        _readCancellation?.Cancel();
        _readCancellation?.Dispose();
        _readProgressAnimator?.Dispose();

        cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        _readProgressAnimator = new ReadProgressAnimator(ReadProgressBar);
        _readProgressAnimator.Start();
        return _readProgressAnimator;
    }

    private void EndReadProgress(ReadProgressAnimator progress, CancellationTokenSource cancellation)
    {
        if (ReferenceEquals(_readProgressAnimator, progress))
            _readProgressAnimator = null;
        if (ReferenceEquals(_readCancellation, cancellation))
            _readCancellation = null;
        cancellation.Dispose();
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        try
        {
            var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id);
            LightState applied;
            if (_editorMode)
            {
                if (_device is not IKeyboardProvider keyboard)
                    throw new NotSupportedException("当前设备没有逐键灯光协议。");
                var colors = KeyboardBoard.LightingColors.ToDictionary(
                    pair => pair.Key,
                    pair => (pair.Value.R, pair.Value.G, pair.Value.B));
                if (colors.Count == 0)
                    throw new InvalidOperationException("当前自定义灯光层为空。");
                var brightness = Math.Clamp((int)BrightnessSlider.Value, 0, 100);
                var speed = Math.Clamp((int)SpeedSlider.Value, 0, 4);
                if (!profileMode)
                {
                    await keyboard.SetPerKeyLightAsync(
                        Math.Clamp(CustomLayerBox.SelectedIndex, 0, 4),
                        colors,
                        brightness,
                        speed);
                }
                else
                {
                    App.ApplicationProfiles.CapturePerKeyLightLayer(
                        _device.Model.Id,
                        Math.Clamp(CustomLayerBox.SelectedIndex, 0, 4),
                        colors,
                        brightness,
                        speed);
                }
                applied = new LightState(
                    "自定义",
                    (0, 200, 200),
                    brightness,
                    speed)
                {
                    Dazzle = false,
                };
            }
            else
            {
                applied = new LightState(
                    _effect,
                    (_accent.R, _accent.G, _accent.B),
                    (int)BrightnessSlider.Value,
                    Math.Clamp((int)SpeedSlider.Value, 0, 4))
                {
                    Dazzle = _dazzle,
                };
                if (!profileMode)
                    await _device.SetLightAsync(applied);
            }

            if (_state != null)
                _state = _state with { Light = applied };
            if (_state != null)
            {
                var preferences = App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                preferences.Light = applied;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, preferences);
                if (profileMode)
                    App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
            }
            if (_editorMode) CacheCurrentLayer();
            _effect = applied.Mode;
            EffectChip.Text = _effect;
            _accent = ColorHelper.FromArgb(0xFF, applied.Color.R, applied.Color.G, applied.Color.B);
            ApplyAccent(_accent);
            ShowStatus(
                profileMode
                    ? $"已把“{(_editorMode ? "逐键自定义层" : _effect)}”保存到当前应用配置。"
                    : $"已把“{(_editorMode ? "逐键自定义层" : _effect)}”发送到设备。需要核对时可点击“读取灯光”。",
                InfoBarSeverity.Success,
                profileMode ? "已保存到配置" : "灯光已写入");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "灯光写入失败");
        }
    }

    private async void CustomLayerBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !_editorMode) return;
        await LoadCustomLayerAsync();
    }

    private async Task<bool> LoadCustomLayerAsync(
        CancellationToken cancellationToken = default,
        bool force = false)
    {
        if (_device is not IKeyboardProvider keyboard) return false;
        try
        {
            var layer = Math.Clamp(CustomLayerBox.SelectedIndex, 0, 4);
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var saved = App.ApplicationProfiles.GetPerKeyLightLayer(_device.Model.Id, layer);
                _customColors.Clear();
                if (saved != null)
                {
                    foreach (var (keyId, rgb) in saved.Colors)
                    {
                        _customColors[keyId] = ColorHelper.FromArgb(0xFF, rgb.R, rgb.G, rgb.B);
                    }
                }
                KeyboardBoard.SetLightingColors(_customColors);
                return true;
            }
            if (!force && _customLayerCache.TryGetValue(layer, out var cached))
            {
                _customColors.Clear();
                foreach (var pair in cached) _customColors[pair.Key] = pair.Value;
                KeyboardBoard.SetLightingColors(_customColors);
                return true;
            }
            var colors = await keyboard.ReadPerKeyLightAsync(layer, cancellationToken);
            _customColors.Clear();
            foreach (var (keyId, color) in colors)
            {
                _customColors[keyId] = ColorHelper.FromArgb(0xFF, color.R, color.G, color.B);
            }
            _customLayerCache[layer] = new Dictionary<string, Color>(
                _customColors,
                StringComparer.Ordinal);
            KeyboardBoard.SetLightingColors(_customColors);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Warning, "自定义层读取失败");
            return false;
        }
    }

    private void SyncCustomColorsFromBoard()
    {
        _customColors.Clear();
        foreach (var (keyId, color) in KeyboardBoard.LightingColors)
            _customColors[keyId] = color;
    }

    private void CacheCurrentLayer()
    {
        if (!_editorMode) return;
        var layer = Math.Clamp(CustomLayerBox.SelectedIndex, 0, 4);
        _customLayerCache[layer] = new Dictionary<string, Color>(
            _customColors,
            StringComparer.Ordinal);
    }

    private void ShowStatus(string message, InfoBarSeverity severity, string title = "灯光设置")
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static bool TryParseHex(string? value, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim().TrimStart('#');
        if (text.Length != 6 ||
            !byte.TryParse(text[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) ||
            !byte.TryParse(text.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) ||
            !byte.TryParse(text.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            return false;
        color = ColorHelper.FromArgb(0xFF, r, g, b);
        return true;
    }

    private static Color HsvToRgb(int hue, double saturation, double value)
    {
        var h = hue / 60.0;
        var index = (int)h % 6;
        var fraction = h - (int)h;
        var p = value * (1 - saturation);
        var q = value * (1 - fraction * saturation);
        var t = value * (1 - (1 - fraction) * saturation);
        var (r, g, b) = index switch
        {
            0 => (value, t, p),
            1 => (q, value, p),
            2 => (p, value, t),
            3 => (p, q, value),
            4 => (t, p, value),
            _ => (value, p, q),
        };
        return ColorHelper.FromArgb(0xFF, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    private static byte ToColorChannel(double value) =>
        (byte)Math.Clamp(double.IsNaN(value) ? 0 : Math.Round(value), 0, 255);

    private void UpdatePreviewPlayback()
    {
        if (_editorMode || !LivePreviewToggle.IsOn || _effect is "关闭" or "常亮" or "未知")
        {
            _previewTimer?.Stop();
            if (!_editorMode) ApplyPresetPreviewFrame();
            return;
        }

        EnsurePreviewTimer();
        ApplyPresetPreviewFrame();
        _previewTimer?.Start();
    }

    private void EnsurePreviewTimer()
    {
        if (_previewTimer != null) return;
        _previewTimer = DispatcherQueue.CreateTimer();
        _previewTimer.Interval = TimeSpan.FromMilliseconds(80);
        _previewTimer.Tick += (_, _) =>
        {
            if (_editorMode || !LivePreviewToggle.IsOn) return;
            var speed = Math.Clamp((int)SpeedSlider.Value, 1, 5);
            _previewPhase += 0.11 * (0.35 + speed * 0.28);
            _triggerPhase += 0.11 * (0.35 + speed * 0.28);
            ApplyPresetPreviewFrame();
        };
    }

    private void ApplyPresetPreviewFrame()
    {
        var keys = new List<(string Id, int Row, int Column, int RowLength)>();
        foreach (var keyId in KeyboardBoard.KeyIds)
        {
            if (KeyboardBoard.TryGetKeyCell(keyId, out var row, out var column, out var rowLength))
                keys.Add((keyId, row, column, rowLength));
        }
        if (keys.Count == 0) return;

        var rowCount = keys.Max(item => item.Row) + 1;
        var pathIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var row = 0; row < rowCount; row++)
        {
            var rowKeys = keys.Where(item => item.Row == row).OrderBy(item => item.Column).ToList();
            var start = keys.Count(item => item.Row < row);
            for (var index = 0; index < rowKeys.Count; index++)
            {
                pathIndexes[rowKeys[index].Id] = start +
                    (row % 2 == 0 ? index : rowKeys.Count - 1 - index);
            }
        }

        var brightness = Math.Clamp(BrightnessSlider.Value / 100d, 0, 1);
        var colors = new Dictionary<string, Color>(keys.Count, StringComparer.Ordinal);
        var trigger = GetTriggerCell(keys);
        for (var index = 0; index < keys.Count; index++)
        {
            var key = keys[index];
            if (_effect is "关闭" or "未知" || brightness <= 0)
            {
                colors[key.Id] = ColorHelper.FromArgb(0xFF, 0, 0, 0);
                continue;
            }
            if (_effect == "自定义" && _customColors.TryGetValue(key.Id, out var custom))
            {
                colors[key.Id] = ScaleColor(custom, brightness, 1);
                continue;
            }

            colors[key.Id] = PreviewColor(
                key,
                index,
                keys.Count,
                rowCount,
                pathIndexes[key.Id],
                trigger,
                brightness);
        }
        KeyboardBoard.SetLightingColors(colors);
    }

    private (int Row, int Column, int RowLength) GetTriggerCell(
        IReadOnlyList<(string Id, int Row, int Column, int RowLength)> keys)
    {
        if (_triggerKeyId != null)
        {
            var selected = keys.FirstOrDefault(item => item.Id == _triggerKeyId);
            if (!string.IsNullOrWhiteSpace(selected.Id))
                return (selected.Row, selected.Column, selected.RowLength);
        }
        return (2, 7, 14);
    }

    private Color PreviewColor(
        (string Id, int Row, int Column, int RowLength) key,
        int index,
        int count,
        int rowCount,
        int pathIndex,
        (int Row, int Column, int RowLength) trigger,
        double brightness)
    {
        var phase = _previewPhase;
        var triggerPhase = _triggerPhase;
        var column = key.Column / (double)Math.Max(1, key.RowLength - 1);
        var row = key.Row / (double)Math.Max(1, rowCount - 1);
        var centerColumn = (key.RowLength - 1) / 2d;
        var centerRow = (rowCount - 1) / 2d;
        var dx = (key.Column - centerColumn) / Math.Max(1, centerColumn);
        var dy = (key.Row - centerRow) / Math.Max(1, centerRow);
        var centerDistance = Math.Sqrt(dx * dx + dy * dy);
        var triggerDx = (key.Column - trigger.Column) / Math.Max(1d, trigger.RowLength - 1);
        var triggerDy = (key.Row - trigger.Row) / Math.Max(1d, rowCount - 1);
        var triggerDistance = Math.Sqrt(triggerDx * triggerDx + triggerDy * triggerDy);
        static double Wave(double input) => (Math.Sin(input) + 1) / 2;

        var multicolor = _dazzle || _effect is
            "随波逐流" or "川流不息" or "峰峦叠嶂" or "彩云流动" or
            "一石二鸟" or "多彩纵横" or "流星" or "动态呼吸" or
            "光谱循环" or "音乐律动";

        Color Colored(int hue, double intensity, double saturation = 0.86) =>
            HsvToRgb((int)((hue % 360 + 360) % 360), saturation, brightness * intensity);

        Color Single(double intensity) => ScaleColor(_accent, brightness, intensity);

        switch (_effect)
        {
            case "常亮":
                return multicolor
                    ? Colored((int)(index * 360d / count + phase * 45), 1)
                    : Single(1);
            case "呼吸":
                return Single(0.08 + 0.92 * Wave(phase * 1.4));
            case "波纹":
            {
                var radius = phase * 0.22 % 1.45;
                var intensity = 0.06 + 0.94 *
                    Math.Exp(-Math.Pow((triggerDistance - radius) * 8, 2));
                return Single(intensity);
            }
            case "随波逐流":
            {
                var hue = column * 220 + phase * 90;
                var intensity = 0.42 + 0.58 * Wave(column * Math.PI * 2 - phase * 2.8);
                return Colored((int)hue, intensity);
            }
            case "繁星点点":
                return Wave(phase * 2.8 + index * 2.37) > 0.78
                    ? Single(0.92)
                    : Single(0.05);
            case "川流不息":
            {
                var head = phase * 3.4 % count;
                var forward = (pathIndex - head + count) % count;
                var intensity = forward < 6 ? Math.Exp(-forward * 0.55) : 0.03;
                return Colored((int)(pathIndex * 15 + phase * 70), intensity);
            }
            case "如影随形":
            {
                var active = string.Equals(_triggerKeyId, key.Id, StringComparison.Ordinal);
                return Single(active ? Math.Exp(-triggerPhase * 0.55) : 0.025);
            }
            case "峰峦叠嶂":
            case "重峦叠嶂":
            {
                var incoming = Wave(centerDistance * 9 - phase * 3.1);
                var outgoing = Wave(centerDistance * 7 + phase * 2.1);
                var centerPulse = centerDistance < 0.18
                    ? 0.75 + 0.25 * Wave(phase * 8)
                    : 0;
                var intensity = Math.Max(centerPulse, Math.Max(incoming, outgoing) * 0.9);
                return Colored((int)(centerDistance * 190 + phase * 110), intensity);
            }
            case "正弦波":
                return Single(
                    0.08 + 0.92 * Wave(
                        key.Column * 1.15 + key.Row * 0.48 - phase * 3.4));
            case "彩云流动":
            {
                var intensity = 0.25 + 0.75 * Wave(centerDistance * 7 - phase * 2.2);
                return Colored((int)(centerDistance * 210 + phase * 95), intensity);
            }
            case "百花争艳":
                return Colored((int)(index * 1.7 + phase * 62), 0.55 + 0.45 * Wave(phase * 2));
            case "一石二鸟":
            {
                var sameRow = key.Row == trigger.Row;
                var distance = Math.Abs(key.Column - trigger.Column);
                var front = triggerPhase * 4.5 % Math.Max(2, trigger.RowLength);
                var intensity = sameRow
                    ? 0.08 + 0.92 * Math.Exp(-Math.Pow(distance - front, 2) * 0.55)
                    : 0.04;
                return Single(intensity);
            }
            case "峰回路转":
                return Colored((int)(centerDistance * 160 + phase * 120),
                    0.18 + 0.82 * Wave(centerDistance * 8 + phase * 2));
            case "多彩纵横":
                return Colored((int)(index * 43 + phase * 22),
                    0.58 + 0.42 * Wave(phase * 0.8 + index * 0.31));
            case "漫天飞雪":
                return Wave(phase * 3.4 + key.Row * 1.1 + key.Column * 0.8) > 0.82
                    ? Single(0.95)
                    : Single(0.04);
            case "流星":
            {
                var cycle = (int)(phase / 2.6);
                var meteorRow = Math.Abs(cycle * 37 + 11) % rowCount;
                if (key.Row != meteorRow) return Single(0.025);
                var head = phase * 4.2 % key.RowLength;
                var distance = head - key.Column;
                var intensity = distance is >= 0 and < 3
                    ? Math.Exp(-distance * 0.65)
                    : 0.02;
                return Colored((int)(cycle * 83 + phase * 45), intensity);
            }
            case "动态呼吸":
                return Colored((int)(phase * 68), 0.48 + 0.52 * Wave(phase * 1.9));
            case "光谱循环":
                return Colored((int)(phase * 72), 0.86);
            case "音乐律动":
                return Colored(
                    (int)(phase * 110 + column * 80),
                    0.18 + 0.82 * Math.Pow(Wave(phase * 4.2 + column * 2), 2));
            case "自定义":
                return Single(0.4);
            default:
            {
                var intensity = 0.55 + 0.45 * Wave(phase * 2 + index * 0.4);
                return multicolor
                    ? Colored((int)(index * 360d / count + phase * 50), intensity)
                    : Single(intensity);
            }
        }
    }

    private static Color ScaleColor(Color color, double brightness, double intensity) =>
        ColorHelper.FromArgb(
            0xFF,
            (byte)Math.Clamp(color.R * brightness * intensity, 0, 255),
            (byte)Math.Clamp(color.G * brightness * intensity, 0, 255),
            (byte)Math.Clamp(color.B * brightness * intensity, 0, 255));
}

using Microsoft.UI.Input;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using VkDriver.App.Controls;
using VkDriver.App.Services;
using VkDriver.Core.Devices;
using VkDriver.Core.Protocols;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace VkDriver.App.Views;

public sealed partial class MagneticPage : Page, IDeviceAware
{
    private sealed record AxisPreset(string Name, string Guide, Color Color);

    private static readonly IReadOnlyDictionary<int, string> KeyIdBySlot =
        Ry5088KeyCodec.Keys.ToDictionary(key => key.Slot, key => key.KeyId);

    private static readonly AxisPreset[] AxisPresets =
    [
        new("高特", "线性 35g", ColorHelper.FromArgb(0xFF, 0xF2, 0xD1, 0x2D)),
        new("翠玉", "线性 40g", ColorHelper.FromArgb(0xFF, 0x7B, 0xC9, 0x43)),
        new("磁玉 Pro", "线性 42g", ColorHelper.FromArgb(0xFF, 0x33, 0xD6, 0xCF)),
        new("磁玉 Gaming", "快速回弹", ColorHelper.FromArgb(0xFF, 0xAC, 0x72, 0xEA)),
        new("天王", "线性 45g", ColorHelper.FromArgb(0xFF, 0xF0, 0x5A, 0x38)),
        new("万磁王", "重压力", ColorHelper.FromArgb(0xFF, 0x3E, 0x9C, 0xEB)),
    ];

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private string _subpage = "travel";
    private int _axisPreset;
    private bool _rtStabEnabled = true;
    private bool _syncing;
    private bool _deviceAntiMistouch;
    private IKeyboardProvider? _liveProvider;
    private DevicePreferences? _preferences;
    private string _lastKeyTestLabel = "等待按键";
    private readonly Dictionary<string, double> _pressTravelByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MagneticKeyState> _draftByKey = new(StringComparer.Ordinal);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _magneticUiTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _draftSaveTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _magneticVisualTimer;
    private readonly object _magneticReadingGate = new();
    private MagneticTestReading? _pendingMagneticReading;
    private int _hasPendingMagneticReading;
    private CancellationTokenSource? _readCancellation;
    private ReadProgressAnimator? _readProgressAnimator;
    private ReadProgressAnimator? _writeProgressAnimator;
    private Border? _simulationRail;
    private Border? _simulationFill;
    private Border? _simulationTopDead;
    private Border? _simulationBottomDead;
    private Line? _simulationCurrentMarker;
    private Line? _simulationTriggerMarker;
    private IReadOnlyList<string>? _pendingVisualKeys;

    public MagneticPage()
    {
        InitializeComponent();
        PressSlider.Minimum = 0.1;
        CombinedRapidSlider.Minimum = 0.05;
        RapidPressSlider.Minimum = 0.05;
        RapidReleaseSlider.Minimum = 0.05;
        PressSlider.Value = 2.0;
        CombinedRapidSlider.Value = 0.20;
        RapidPressSlider.Value = 0.20;
        RapidReleaseSlider.Value = 0.15;
        BuildAxisGrid();
        DrawTravelVisualization();
        DrawSimulation(0);
        UpdateRapidTriggerVisibility();
        KeyDown += MagneticPage_KeyDown;
        KeyUp += MagneticPage_KeyUp;
        _magneticUiTimer = DispatcherQueue.CreateTimer();
        _magneticUiTimer.Interval = TimeSpan.FromMilliseconds(16);
        _magneticUiTimer.IsRepeating = true;
        _magneticUiTimer.Tick += (_, _) => FlushMagneticReading();
        _draftSaveTimer = DispatcherQueue.CreateTimer();
        _draftSaveTimer.Interval = TimeSpan.FromMilliseconds(500);
        _draftSaveTimer.IsRepeating = false;
        _draftSaveTimer.Tick += (_, _) => SaveDraftNow();
        _magneticVisualTimer = DispatcherQueue.CreateTimer();
        _magneticVisualTimer.Interval = TimeSpan.FromMilliseconds(40);
        _magneticVisualTimer.IsRepeating = false;
        _magneticVisualTimer.Tick += (_, _) => FlushMagneticVisuals();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _magneticUiTimer.Start();
        OnDeviceChanged(App.Devices.Current);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _readCancellation?.Cancel();
        _readProgressAnimator?.Dispose();
        _writeProgressAnimator?.Dispose();
        _magneticUiTimer.Stop();
        _draftSaveTimer.Stop();
        _magneticVisualTimer.Stop();
        _pendingVisualKeys = null;
        SaveDraftNow();
        if (_liveProvider != null)
        {
            _liveProvider.MagneticTestReading -= OnMagneticTestReading;
            _ = _liveProvider.SetMagneticTestReportingAsync(false);
            _liveProvider = null;
        }
        base.OnNavigatedFrom(e);
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        _device = device;
        if (device == null) return;
        if (_liveProvider != null)
            _liveProvider.MagneticTestReading -= OnMagneticTestReading;
        _liveProvider = device as IKeyboardProvider;
        if (_liveProvider != null)
            _liveProvider.MagneticTestReading += OnMagneticTestReading;
            _preferences = App.ApplicationProfiles.GetPreferences(device.Model.Id);
            MagneticSaveText.Text = App.ApplicationProfiles.WriteButtonText(
                device.Model.Id,
                "保存到键盘");
        var hardwareState = await device.ReadStateAsync();
        _deviceAntiMistouch = hardwareState.Keyboard.AntiMistouch;
        var state = ApplyDraftToState(hardwareState);
        LoadStateIntoPage(state, resetSelection: true, showTravel: true);
        if (state.IsSleeping)
            ShowStatus("键盘当前处于休眠状态，请按任意键唤醒后点击“读取设备”。", InfoBarSeverity.Warning, "键盘休眠");
        else if (!string.IsNullOrWhiteSpace(state.ReadError))
            ShowStatus(state.ReadError, InfoBarSeverity.Warning, "读取受限");
        else if (_preferences.MagneticDraft.Keys.Count > 0)
            ShowStatus("已读取设备，并恢复本地未写入的磁轴草稿。", InfoBarSeverity.Success, "读取完成");
    }

    private DeviceState ApplyDraftToState(DeviceState state)
    {
        if (_preferences == null) return state;
        var magneticKeys = state.MagneticKeys
            .Select(key => _preferences.MagneticDraft.Keys.TryGetValue(key.KeyId, out var draft)
                ? draft with { DisplayName = key.DisplayName }
                : key)
            .ToList();
        return state with
        {
            MagneticKeys = magneticKeys,
            Keyboard = state.Keyboard with
            {
                AntiMistouch = _preferences.MagneticDraft.AntiMistouch ?? state.Keyboard.AntiMistouch,
            },
        };
    }

    private void LoadStateIntoPage(DeviceState state, bool resetSelection, bool showTravel)
    {
        _state = state;
        _draftByKey.Clear();
        foreach (var key in state.MagneticKeys)
            _draftByKey[key.KeyId] = key;

        _syncing = true;
        try
        {
            SelectionSegment.ItemsSource = ["点选", "多选"];
            SelectionSegment.SetSelected(0);
            KeyboardBoard.VisualMode = MagKeyboardVisualMode.Magnetic;
            KeyboardBoard.SelectionFilter = keyId =>
                !keyId.StartsWith("knob-", StringComparison.Ordinal);
            KeyboardBoard.ShowTravelReadouts = true;
            if (resetSelection || KeyboardBoard.SelectedKeyId == null)
                KeyboardBoard.SetSelection("k32");
            _pressTravelByKey.Clear();
            foreach (var key in _draftByKey.Values)
                _pressTravelByKey[key.KeyId] = key.PressMm;
            foreach (var keyId in KeyboardBoard.KeyIds.Where(keyId =>
                         !keyId.StartsWith("knob-", StringComparison.Ordinal) &&
                         !_pressTravelByKey.ContainsKey(keyId)))
                _pressTravelByKey[keyId] = 2.0;

            _rtStabEnabled = state.Keyboard.RtStabPercent > 0;
            AntiMistouchToggle.IsOn = state.Keyboard.AntiMistouch;
            foreach (var key in _draftByKey.Values)
            {
                var axisIndex = Array.FindIndex(AxisPresets, preset =>
                    string.Equals(preset.Name, key.AxleType, StringComparison.OrdinalIgnoreCase));
                KeyboardBoard.SetAxisPreset(key.KeyId, Math.Max(0, axisIndex));
            }
            LoadSelectedMagnetics();
            DeviceChip.Text = $"{_device?.Model.DisplayName ?? "MAG75 Max"} · 磁轴 · RT";
            UpdateSelectionSummary();
            DraftStatusText.Text = "本地草稿已保留";
            if (showTravel) ShowSubpage("travel");
        }
        finally
        {
            _syncing = false;
        }
        RefreshTravelReadouts();
    }

    private void BuildAxisGrid()
    {
        for (var index = 0; index < AxisPresets.Length; index++)
        {
            var preset = AxisPresets[index];
            var button = new Button
            {
                Width = 126,
                Height = 132,
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(7),
                Tag = index,
                Background = new SolidColorBrush(ColorHelper.FromArgb(0x18, preset.Color.R, preset.Color.G, preset.Color.B)),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0x80, preset.Color.R, preset.Color.G, preset.Color.B)),
                BorderThickness = new Thickness(1),
            };
            var content = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new Border
            {
                Width = 58,
                Height = 58,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(preset.Color),
                Child = new TextBlock
                {
                    Text = (index + 1).ToString(),
                    FontSize = 22,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(ColorHelper.FromArgb(0xCC, 0, 0, 0)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
            content.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            content.Children.Add(new TextBlock
            {
                Text = preset.Guide,
                FontSize = 11,
                TextWrapping = TextWrapping.NoWrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            button.Content = content;
            button.Click += AxisPreset_Click;
            Grid.SetColumn(button, index);
            AxisGrid.Children.Add(button);
        }
    }

    private void AxisPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int preset }) return;
        _axisPreset = preset;
        ApplyAxisPreset(preset);
    }

    private void ApplyAxisPreset(int preset)
    {
        var selected = KeyboardBoard.SelectedKeys.ToList();
        if (selected.Count == 0)
        {
            ShowStatus("请先在键盘上选择需要设置的按键。", InfoBarSeverity.Warning);
            return;
        }
        foreach (var keyId in selected)
        {
            if (_draftByKey.TryGetValue(keyId, out var key))
                _draftByKey[keyId] = key with { AxleType = AxisPresets[preset].Name };
        }
        KeyboardBoard.SetAxisPreset(selected, preset);
        ScheduleDraftSave();
        ShowStatus(
            $"{AxisPresets[preset].Name} 已更新到 {selected.Count} 个按键的本地草稿，点击“保存到键盘”后写入设备。",
            InfoBarSeverity.Success,
            "草稿已更新");
    }

    private void SelectionSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing) return;
        KeyboardBoard.IsMultiSelect = index == 1;
        if (index == 0 && KeyboardBoard.SelectedKeys.Count > 1)
            KeyboardBoard.SetSelection(KeyboardBoard.SelectedKeyId);
        UpdateSelectionSummary();
    }

    private void KeyboardBoard_KeyClicked(object? sender, string keyId)
    {
        UpdateSelectionSummary();
        var selected = KeyboardBoard.SelectedKeys.ToList();
        if (selected.Count == 1 &&
            _pressTravelByKey.TryGetValue(selected[0], out var press))
        {
            PressSlider.Value = press;
            PressValueText.Text = $"{press:0.0} mm";
            DrawTravelVisualization();
        }
        if (selected.Count == 1)
            LoadSelectedMagnetics();
        RefreshTravelReadouts();
    }

    private void RefreshTravelReadouts()
    {
        UpdateTravelReadouts(_draftByKey.Keys);
    }

    private void UpdateTravelReadouts(IEnumerable<string> keyIds)
    {
        if (KeyboardBoard == null) return;
        KeyboardBoard.BeginUpdate();
        try
        {
            foreach (var keyId in keyIds)
            {
                if (!_draftByKey.TryGetValue(keyId, out var key)) continue;
                KeyboardBoard.SetTravelReadout(
                    key.KeyId,
                    key.PressMm,
                    key.RapidTrigger ? key.RapidPressMm : 0,
                    key.RapidTrigger ? key.RapidReleaseMm : 0,
                    key.RapidTrigger);
            }
        }
        finally
        {
            KeyboardBoard.EndUpdate();
        }
    }

    private (double Press, double Release) GetRtDistances()
    {
        if (!RapidTriggerToggle.IsOn) return (0, 0);
        return SingleKeyToggle.IsOn
            ? (RapidPressSlider.Value, RapidReleaseSlider.Value)
            : (CombinedRapidSlider.Value, CombinedRapidSlider.Value);
    }

    private void LoadSelectedMagnetics()
    {
        var keyId = KeyboardBoard.SelectedKeyId;
        var key = keyId != null && _draftByKey.TryGetValue(keyId, out var draft)
            ? draft
            : null;
        if (key == null) return;
        _syncing = true;
        try
        {
            PressSlider.Value = key.PressMm;
            TopDeadSlider.Value = key.TopDeadZoneMm;
            BottomDeadSlider.Value = key.BottomDeadZoneMm;
            RapidTriggerToggle.IsOn = key.RapidTrigger;
            CombinedRapidSlider.Value = key.RapidPressMm;
            RapidPressSlider.Value = key.RapidPressMm;
            RapidReleaseSlider.Value = key.RapidReleaseMm;
            SingleKeyToggle.IsOn =
                key.SeparateRapidTrigger ??
                Math.Abs(key.RapidPressMm - key.RapidReleaseMm) >= 0.005;
            _axisPreset = Array.FindIndex(AxisPresets, preset =>
                string.Equals(preset.Name, key.AxleType, StringComparison.OrdinalIgnoreCase));
            if (_axisPreset < 0) _axisPreset = 0;
            UpdateRapidTriggerVisibility();
        }
        finally
        {
            _syncing = false;
        }
        var (rtPress, rtRelease) = GetRtDistances();
        KeyboardBoard.SetTravelReadout(
            keyId!,
            PressSlider.Value,
            RapidTriggerToggle.IsOn ? rtPress : 0,
            RapidTriggerToggle.IsOn ? rtRelease : 0,
            RapidTriggerToggle.IsOn);
        UpdateTravelLegend(key);
        DrawTravelVisualization();
        if (_subpage == "test")
            DrawSimulation((float)TravelProgress.Value);
    }

    private void UpdateTravelLegend(MagneticKeyState key)
    {
        TravelLegendText.Text =
            $"顶部死区 {key.TopDeadZoneMm:0.00} · 触发 {key.PressMm:0.00} · 底部死区 {key.BottomDeadZoneMm:0.00}";
        TestTopDeadText.Text = $"顶部死区 {key.TopDeadZoneMm:0.00}";
        TestTriggerText.Text = $"触发 {key.PressMm:0.00}";
        TestBottomDeadText.Text = $"底部死区 {key.BottomDeadZoneMm:0.00}";
    }

    private void UpdateSelectionSummary()
    {
        var count = KeyboardBoard.SelectedKeys.Count;
        SelectionSummary.Text = count == 0
            ? "尚未选择键位"
            : $"已选择 {count} 个键位";
    }

    private string KeyDisplayName(string id)
        => KeyboardBoard.GetKeyDisplayName(id);

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        KeyboardBoard.SelectAll();
        UpdateSelectionSummary();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        KeyboardBoard.ClearSelection();
        UpdateSelectionSummary();
    }

    private async void ReadDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        var readProgress = BeginReadProgress(out var cancellation);
        ReadDeviceButton.IsEnabled = false;
        var readCompleted = false;
        try
        {
            var state = await _device.ReadStateAsync(cancellation.Token);
            _deviceAntiMistouch = state.Keyboard.AntiMistouch;
            if (_preferences != null)
            {
                // The firmware cannot distinguish combined RT mode from two
                // equal split distances. Preserve that UI-only choice when the
                // user refreshes the hardware-backed values.
                var previousKeys = _preferences.MagneticDraft.Keys;
                var mergedKeys = state.MagneticKeys
                    .Select(key => key with
                    {
                        SeparateRapidTrigger = previousKeys.TryGetValue(key.KeyId, out var previous)
                            ? previous.SeparateRapidTrigger
                            : key.SeparateRapidTrigger,
                    })
                    .ToList();
                state = state with { MagneticKeys = mergedKeys };
                _preferences.MagneticDraft.Keys = mergedKeys.ToDictionary(
                    key => key.KeyId,
                    key => key,
                    StringComparer.Ordinal);
                _preferences.MagneticDraft.AntiMistouch = state.Keyboard.AntiMistouch;
            }
            LoadStateIntoPage(state, resetSelection: false, showTravel: false);
            SaveDraftNow();
            readCompleted = !state.IsSleeping && string.IsNullOrWhiteSpace(state.ReadError);
            if (state.IsSleeping)
                ShowStatus("键盘处于休眠状态，请先唤醒键盘。", InfoBarSeverity.Warning, "读取失败");
            else if (!string.IsNullOrWhiteSpace(state.ReadError))
                ShowStatus(state.ReadError, InfoBarSeverity.Warning, "读取不完整");
            else
                ShowStatus(
                    $"已读取 {state.MagneticKeys.Count} 个键位，当前键行程 {state.MagneticKeys.FirstOrDefault(key => key.KeyId == KeyboardBoard.SelectedKeyId)?.PressMm:0.00} mm。",
                    InfoBarSeverity.Success,
                    "读取完成");
            if (readCompleted)
                await readProgress.CompleteAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _syncing = false;
        }
        catch (Exception ex)
        {
            _syncing = false;
            ShowStatus(ex.Message, InfoBarSeverity.Error, "读取失败");
        }
        finally
        {
            readProgress.Dispose();
            EndReadProgress(readProgress, cancellation);
            ReadDeviceButton.IsEnabled = true;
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

    private async void OpenRtStab_Click(object sender, RoutedEventArgs e)
    {
        var toggle = new ToggleSwitch
        {
            Header = "启用 RTStab",
            IsOn = _rtStabEnabled,
            OnContent = "开",
            OffContent = "关",
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "RTStab（RT 增稳算法）",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = "稳定快速触发判定，减少连续按压时的抖动与误触。",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    toggle,
                },
            },
            PrimaryButtonText = "应用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            if (_device is not IKeyboardProvider keyboard)
                throw new NotSupportedException("当前设备没有 RTStab 配置协议。");
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                if (_preferences != null)
                {
                    _preferences.Keyboard.RtStab = toggle.IsOn;
                    App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                }
                _rtStabEnabled = toggle.IsOn;
                if (_state != null)
                {
                    _state = _state with
                    {
                        Keyboard = _state.Keyboard with
                        {
                            RtStabPercent = toggle.IsOn ? 100 : 0,
                        },
                    };
                    App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                }
                ShowStatus("RTStab 设置已保存到当前应用配置。", InfoBarSeverity.Success);
                return;
            }
            await keyboard.SetKeyboardOptionsAsync(rtStabPercent: toggle.IsOn ? 100 : 0);
            _rtStabEnabled = toggle.IsOn;
            ShowStatus("RTStab 设置已写入设备。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "RTStab 写入失败");
        }
    }

    private void AntiMistouchToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        ScheduleDraftSave();
    }

    private void PressSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (PressValueText == null || _syncing) return;
        PressValueText.Text = $"{e.NewValue:0.0} mm";
        UpdateDraftFromControls();
        DrawTravelVisualization();
    }

    private void RapidTriggerToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (RapidTriggerDetails == null || _syncing) return;
        UpdateRapidTriggerVisibility();
        UpdateDraftFromControls();
    }

    private void SingleKeyToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (CombinedRapidPanel == null || _syncing) return;
        if (!SingleKeyToggle.IsOn)
        {
            _syncing = true;
            RapidPressSlider.Value = CombinedRapidSlider.Value;
            RapidReleaseSlider.Value = CombinedRapidSlider.Value;
            _syncing = false;
        }
        UpdateRapidTriggerVisibility();
        UpdateDraftFromControls();
    }

    private void UpdateRapidTriggerVisibility()
    {
        if (RapidTriggerDetails == null || CombinedRapidPanel == null || SplitRapidPanel == null) return;
        RapidTriggerDetails.Visibility = RapidTriggerToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (!RapidTriggerToggle.IsOn) return;
        CombinedRapidPanel.Visibility = SingleKeyToggle.IsOn ? Visibility.Collapsed : Visibility.Visible;
        SplitRapidPanel.Visibility = SingleKeyToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (!SingleKeyToggle.IsOn)
        {
            CombinedRapidSlider.Value = RapidPressSlider.Value;
            CombinedRapidValueText.Text = $"{CombinedRapidSlider.Value:0.00} mm";
        }
    }

    private void CombinedRapidSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || CombinedRapidValueText == null) return;
        _syncing = true;
        RapidPressSlider.Value = e.NewValue;
        RapidReleaseSlider.Value = e.NewValue;
        _syncing = false;
        CombinedRapidValueText.Text = $"{e.NewValue:0.00} mm";
        RapidPressValueText.Text = $"{e.NewValue:0.00} mm";
        RapidReleaseValueText.Text = $"{e.NewValue:0.00} mm";
        UpdateDraftFromControls();
    }

    private void RapidPressSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (RapidPressValueText == null || _syncing) return;
        RapidPressValueText.Text = $"{e.NewValue:0.00} mm";
        if (SingleKeyToggle.IsOn) UpdateDraftFromControls();
    }

    private void RapidReleaseSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (RapidReleaseValueText == null || _syncing) return;
        RapidReleaseValueText.Text = $"{e.NewValue:0.00} mm";
        if (SingleKeyToggle.IsOn) UpdateDraftFromControls();
    }

    private void DeadZone_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (TopDeadValue == null || _syncing) return;
        TopDeadValue.Text = $"{TopDeadSlider.Value:0.00} mm";
        BottomDeadValue.Text = $"{BottomDeadSlider.Value:0.00} mm";
        UpdateDraftFromControls();
        DrawTravelVisualization();
    }

    private void UpdateDraftFromControls()
    {
        if (_syncing || KeyboardBoard.SelectedKeys.Count == 0) return;
        var controls = GetRtDistances();
        var selected = KeyboardBoard.SelectedKeys.ToList();
        foreach (var keyId in selected)
        {
            if (!_draftByKey.TryGetValue(keyId, out var key)) continue;
            var (rtPress, rtRelease) = RapidTriggerToggle.IsOn
                ? controls
                : (key.RapidPressMm, key.RapidReleaseMm);
            var updated = key with
            {
                RapidTrigger = RapidTriggerToggle.IsOn,
                PressMm = PressSlider.Value,
                RapidPressMm = rtPress,
                RapidReleaseMm = rtRelease,
                TopDeadZoneMm = TopDeadSlider.Value,
                BottomDeadZoneMm = BottomDeadSlider.Value,
                SeparateRapidTrigger = SingleKeyToggle.IsOn,
            };
            _draftByKey[keyId] = updated;
            _pressTravelByKey[keyId] = updated.PressMm;
        }
        QueueMagneticVisuals(selected);
        ScheduleDraftSave();
    }

    private void QueueMagneticVisuals(IReadOnlyList<string> keyIds)
    {
        _pendingVisualKeys = keyIds.ToList();
        _magneticVisualTimer.Stop();
        _magneticVisualTimer.Start();
    }

    private void FlushMagneticVisuals()
    {
        var keyIds = _pendingVisualKeys;
        _pendingVisualKeys = null;
        if (keyIds == null || keyIds.Count == 0) return;

        KeyboardBoard.BeginUpdate();
        try
        {
            foreach (var keyId in keyIds)
            {
                if (!_draftByKey.TryGetValue(keyId, out var key)) continue;
                KeyboardBoard.SetTravel(keyId, key.PressMm);
                KeyboardBoard.SetTravelReadout(
                    key.KeyId,
                    key.PressMm,
                    key.RapidTrigger ? key.RapidPressMm : 0,
                    key.RapidTrigger ? key.RapidReleaseMm : 0,
                    key.RapidTrigger);
            }
        }
        finally
        {
            KeyboardBoard.EndUpdate();
        }
    }

    private void ScheduleDraftSave()
    {
        if (_preferences == null) return;
        DraftStatusText.Text = "有尚未写入键盘的本地修改";
        _draftSaveTimer.Stop();
        _draftSaveTimer.Start();
    }

    private void SaveDraftNow()
    {
        if (_device == null || _preferences == null) return;
        _preferences.MagneticDraft.Keys = new Dictionary<string, MagneticKeyState>(
            _draftByKey,
            StringComparer.Ordinal);
        _preferences.MagneticDraft.AntiMistouch = AntiMistouchToggle.IsOn;
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
    }

    private void ResetTravel_Click(object sender, RoutedEventArgs e)
    {
        _syncing = true;
        PressSlider.Value = 2.0;
        TopDeadSlider.Value = 0;
        BottomDeadSlider.Value = 0.3;
        _syncing = false;
        UpdateDraftFromControls();
        DrawTravelVisualization();
        ShowStatus("已恢复默认触发行程与死区草稿，点击“保存到键盘”后写入设备。", InfoBarSeverity.Success);
    }

    private void ApplyAxis_Click(object sender, RoutedEventArgs e) => ApplyAxisPreset(_axisPreset);

    private void ResetAxis_Click(object sender, RoutedEventArgs e)
    {
        var selected = KeyboardBoard.SelectedKeys.ToList();
        if (selected.Count == 0)
        {
            ShowStatus("请先选择需要恢复的按键。", InfoBarSeverity.Warning);
            return;
        }
        foreach (var keyId in selected)
        {
            if (_draftByKey.TryGetValue(keyId, out var key))
                _draftByKey[keyId] = key with { AxleType = "高特" };
        }
        KeyboardBoard.SetAxisPreset(selected, 0);
        ScheduleDraftSave();
        ShowStatus("所选按键已恢复为高特轴草稿，点击“保存到键盘”后写入设备。", InfoBarSeverity.Success);
    }

    private void MagneticSectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || MagneticSectionList.SelectedItem is not ListViewItem { Tag: string page }) return;
        ShowSubpage(page);
    }

    private void ShowSubpage(string page)
    {
        _subpage = page;
        TravelPanel.Visibility = page == "travel" ? Visibility.Visible : Visibility.Collapsed;
        AxisPanel.Visibility = page == "axis" ? Visibility.Visible : Visibility.Collapsed;
        TestPanel.Visibility = page == "test" ? Visibility.Visible : Visibility.Collapsed;
        KeyboardBoard.VisualMode = page switch
        {
            "axis" => MagKeyboardVisualMode.Axis,
            "test" => MagKeyboardVisualMode.Magnetic,
            _ => MagKeyboardVisualMode.Magnetic,
        };
        _syncing = true;
        MagneticSectionList.SelectedIndex = page switch
        {
            "axis" => 1,
            "test" => 2,
            _ => 0,
        };
        _syncing = false;
        if (page == "test") DrawSimulation((float)TravelProgress.Value);
    }

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var selected = KeyboardBoard.SelectedKeys
            .Where(keyId => !keyId.StartsWith("knob-", StringComparison.Ordinal))
            .ToList();
        if (selected.Count == 0)
        {
            ShowStatus("请先在键盘上选择需要写入的按键。", InfoBarSeverity.Warning);
            return;
        }
        if (_device is not IKeyboardProvider keyboard)
        {
            ShowStatus("当前设备没有磁轴配置协议。", InfoBarSeverity.Error);
            return;
        }
        SaveDraftNow();
        _writeProgressAnimator?.Dispose();
        _writeProgressAnimator = new ReadProgressAnimator(SaveProgressBar);
        _writeProgressAnimator.Start();
        SaveToKeyboardButton.IsEnabled = false;
        var writeCompleted = false;
        try
        {
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                if (_state != null)
                {
                    _state = _state with
                    {
                        MagneticKeys = _draftByKey.Values.ToList(),
                        Keyboard = _state.Keyboard with { AntiMistouch = AntiMistouchToggle.IsOn },
                    };
                    App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                }
                _preferences?.MagneticDraft.Keys.Clear();
                if (_preferences != null)
                {
                    foreach (var pair in _draftByKey)
                        _preferences.MagneticDraft.Keys[pair.Key] = pair.Value;
                    _preferences.MagneticDraft.AntiMistouch = AntiMistouchToggle.IsOn;
                    App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                }
                SaveDraftNow();
                DraftStatusText.Text = "应用配置已保存";
                ShowStatus(
                    $"已将 {selected.Count} 个键位的磁轴参数保存到当前应用配置。",
                    InfoBarSeverity.Success,
                    "已保存到配置");
                writeCompleted = true;
                await _writeProgressAnimator.CompleteAsync();
                return;
            }
            await keyboard.SetMagneticConfigurationAsync(_draftByKey.Values.ToList());

            if (_deviceAntiMistouch != AntiMistouchToggle.IsOn)
            {
                await keyboard.SetKeyboardOptionsAsync(antiMistouch: AntiMistouchToggle.IsOn);
                _deviceAntiMistouch = AntiMistouchToggle.IsOn;
            }

            if (_state != null)
            {
                _state = _state with
                {
                    MagneticKeys = _draftByKey.Values.ToList(),
                    Keyboard = _state.Keyboard with { AntiMistouch = AntiMistouchToggle.IsOn },
                };
            }
            SaveDraftNow();
            DraftStatusText.Text = "本地草稿与设备一致";
            RefreshTravelReadouts();
            ShowStatus(
                $"已将 {selected.Count} 个键位的磁轴参数保存到键盘。",
                InfoBarSeverity.Success,
                "磁轴参数已写入");
            writeCompleted = true;
            await _writeProgressAnimator.CompleteAsync();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "磁轴参数写入失败");
        }
        finally
        {
            if (!writeCompleted)
                _writeProgressAnimator?.Dispose();
            _writeProgressAnimator = null;
            SaveToKeyboardButton.IsEnabled = true;
        }
    }

    private void TravelTestToggle_Toggled(object sender, RoutedEventArgs e)
    {
        _ = UpdateMagneticTestReportingAsync();
        if (!TravelTestToggle.IsOn)
        {
            TravelProgress.Value = 0;
            TravelProgressText.Text = "0.00 mm";
            InputValueText.Text = "0.00 mm";
        }
    }

    private void KeyTestToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!KeyTestToggle.IsOn)
        {
            _lastKeyTestLabel = "等待按键";
            PressedKeyText.Text = _lastKeyTestLabel;
            KeyboardBoard.SetPressedKey(null);
        }
    }

    private async Task UpdateMagneticTestReportingAsync()
    {
        if (_liveProvider == null) return;
        try
        {
            // The official key test listens to local keyboard events. Only the
            // travel test needs the keyboard's magnetic report stream.
            var enabled = TravelTestToggle.IsOn;
            await _liveProvider.SetMagneticTestReportingAsync(enabled);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "实时测试启动失败");
            _syncing = true;
            TravelTestToggle.IsOn = false;
            _syncing = false;
        }
    }

    private void MagneticPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!KeyTestToggle.IsOn) return;
        _lastKeyTestLabel = FormatKeyTestLabel(e.Key);
        PressedKeyText.Text = _lastKeyTestLabel;
        e.Handled = true;
    }

    private void MagneticPage_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!KeyTestToggle.IsOn) return;
        PressedKeyText.Text = _lastKeyTestLabel;
        e.Handled = true;
    }

    private static string FormatKeyTestLabel(VirtualKey key)
    {
        var parts = new List<string>(4);
        if (key is not (VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl) && IsDown(VirtualKey.Control))
            parts.Add("Ctrl");
        if (key is not (VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift) && IsDown(VirtualKey.Shift))
            parts.Add("Shift");
        if (key is not (VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu) && IsDown(VirtualKey.Menu))
            parts.Add("Alt");
        if (key is not (VirtualKey.LeftWindows or VirtualKey.RightWindows) &&
            (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)))
            parts.Add("Win");
        parts.Add(KeyTestName(key));
        return string.Join(" + ", parts);
    }

    private static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static string KeyTestName(VirtualKey key) => key switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => key.ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((int)key - (int)VirtualKey.Number0).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F24 => key.ToString(),
        VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl => "Ctrl",
        VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift => "Shift",
        VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu => "Alt",
        VirtualKey.LeftWindows or VirtualKey.RightWindows => "Win",
        VirtualKey.Space => "Space",
        VirtualKey.Enter => "Enter",
        VirtualKey.Tab => "Tab",
        VirtualKey.Back => "Backspace",
        VirtualKey.Delete => "Delete",
        VirtualKey.Home => "Home",
        VirtualKey.End => "End",
        VirtualKey.PageUp => "PageUp",
        VirtualKey.PageDown => "PageDown",
        VirtualKey.Left => "←",
        VirtualKey.Right => "→",
        VirtualKey.Up => "↑",
        VirtualKey.Down => "↓",
        VirtualKey.CapitalLock => "CapsLock",
        VirtualKey.NumberKeyLock => "NumLock",
        VirtualKey.Print => "PrintScreen",
        VirtualKey.Scroll => "ScrollLock",
        VirtualKey.Pause => "Pause",
        VirtualKey.Insert => "Ins",
        VirtualKey.Application => "Menu",
        _ => key.ToString(),
    };

    private void OnMagneticTestReading(object? sender, MagneticTestReading reading)
    {
        lock (_magneticReadingGate)
            _pendingMagneticReading = reading;
        Interlocked.Exchange(ref _hasPendingMagneticReading, 1);
    }

    private void FlushMagneticReading()
    {
        if (Interlocked.Exchange(ref _hasPendingMagneticReading, 0) == 0) return;
        if (!TravelTestToggle.IsOn) return;

        MagneticTestReading? reading;
        lock (_magneticReadingGate)
        {
            reading = _pendingMagneticReading;
            _pendingMagneticReading = null;
        }
        if (reading == null) return;

        TravelProgress.Value = Math.Clamp(reading.TravelMm, 0, TravelProgress.Maximum);
        TravelProgressText.Text = $"{reading.TravelMm:0.00} mm";
        InputValueText.Text = $"{reading.TravelMm:0.00} mm";
        var keyId = reading.KeyIndex >= 0 &&
                    KeyIdBySlot.TryGetValue(reading.KeyIndex, out var mappedKeyId)
            ? mappedKeyId
            : null;
        if (reading.TravelMm > 0.01)
        {
            if (!KeyTestToggle.IsOn)
                PressedKeyText.Text = keyId != null ? KeyDisplayName(keyId) : "检测到实体按键";
            KeyboardBoard.SetPressedKey(keyId);
        }
        else
        {
            if (!KeyTestToggle.IsOn) PressedKeyText.Text = "等待按键";
            KeyboardBoard.SetPressedKey(null);
        }
        DrawSimulation((float)reading.TravelMm);
    }

    private void DrawTravelVisualization()
    {
        if (TravelCanvas == null) return;
        TravelCanvas.Children.Clear();

        var accent = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x00, 0xA4, 0xEF));
        var muted = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x4B, 0x57, 0x68));
        var topDeadBrush = new SolidColorBrush(ColorHelper.FromArgb(0xCC, 0xE9, 0xB9, 0x49));
        var bottomDeadBrush = new SolidColorBrush(ColorHelper.FromArgb(0xCC, 0xE2, 0x72, 0x7A));
        const double chartTop = 22;
        const double chartHeight = 308;
        const double chartBottom = chartTop + chartHeight;
        const double maxTravel = 3.5;

        for (var index = 0; index <= 7; index++)
        {
            var y = chartTop + index * chartHeight / 7;
            TravelCanvas.Children.Add(new TextBlock
            {
                Text = $"{index * 0.5:0.0}",
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                Foreground = muted,
            });
            Canvas.SetLeft(TravelCanvas.Children[^1], 0);
            Canvas.SetTop(TravelCanvas.Children[^1], y - 7);

            var tick = new Line
            {
                X1 = 48,
                X2 = index % 2 == 0 ? 68 : 60,
                Y1 = y,
                Y2 = y,
                Stroke = muted,
                StrokeThickness = 1,
            };
            TravelCanvas.Children.Add(tick);
        }

        var rail = new Border
        {
            Width = 34,
            Height = chartHeight,
            CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x11, 0x18, 0x22)),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x33, 0x3E, 0x4E)),
            BorderThickness = new Thickness(1),
        };
        Canvas.SetLeft(rail, 82);
        Canvas.SetTop(rail, chartTop);
        TravelCanvas.Children.Add(rail);

        var triggerY = chartTop + Math.Clamp(PressSlider.Value / maxTravel, 0, 1) * chartHeight;
        var fillHeight = Math.Clamp(triggerY - chartTop, 0, chartHeight);
        var fill = new Border
        {
            Width = 26,
            Height = fillHeight,
            CornerRadius = new CornerRadius(13),
            Background = accent,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(fill, 86);
        Canvas.SetTop(fill, chartTop + 1);
        TravelCanvas.Children.Add(fill);

        var topDeadHeight = Math.Clamp(TopDeadSlider.Value / maxTravel, 0, 1) * chartHeight;
        var topDead = new Border
        {
            Width = 26,
            Height = topDeadHeight,
            CornerRadius = new CornerRadius(13, 13, 0, 0),
            Background = topDeadBrush,
            IsHitTestVisible = false,
            Visibility = topDeadHeight > 0.5 ? Visibility.Visible : Visibility.Collapsed,
        };
        Canvas.SetLeft(topDead, 86);
        Canvas.SetTop(topDead, chartTop + 1);
        TravelCanvas.Children.Add(topDead);

        var bottomDeadHeight = Math.Clamp(BottomDeadSlider.Value / maxTravel, 0, 1) * chartHeight;
        var bottomDead = new Border
        {
            Width = 26,
            Height = bottomDeadHeight,
            CornerRadius = new CornerRadius(0, 0, 13, 13),
            Background = bottomDeadBrush,
            IsHitTestVisible = false,
            Visibility = bottomDeadHeight > 0.5 ? Visibility.Visible : Visibility.Collapsed,
        };
        Canvas.SetLeft(bottomDead, 86);
        Canvas.SetTop(bottomDead, chartBottom - bottomDeadHeight - 1);
        TravelCanvas.Children.Add(bottomDead);

        TravelCanvas.Children.Add(new Line
        {
            X1 = 70,
            X2 = 128,
            Y1 = triggerY,
            Y2 = triggerY,
            Stroke = accent,
            StrokeThickness = 2,
        });

        AddTravelLabel($"触发 {PressSlider.Value:0.00}", 136, triggerY - 8, accent);
        AddTravelLabel($"顶部 {TopDeadSlider.Value:0.00}", 136,
            chartTop + Math.Min(topDeadHeight / 2, 44), topDeadBrush, 9);
        AddTravelLabel($"底部 {BottomDeadSlider.Value:0.00}", 136,
            chartBottom - Math.Min(bottomDeadHeight / 2, 44) - 10, bottomDeadBrush, 9);
        TravelLegendText.Text =
            $"顶部死区 {TopDeadSlider.Value:0.00} · 触发 {PressSlider.Value:0.00} · 底部死区 {BottomDeadSlider.Value:0.00}";

        void AddTravelLabel(string text, double left, double top, Brush brush, double fontSize = 10)
        {
            var label = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontFamily = new FontFamily("Consolas"),
                Foreground = brush,
            };
            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, Math.Clamp(top, chartTop, chartBottom - 14));
            TravelCanvas.Children.Add(label);
        }
    }

    private void DrawSimulation(float travel)
    {
        if (SimulationCanvas == null) return;
        const double chartTop = 20;
        const double chartHeight = 310;
        const double chartBottom = chartTop + chartHeight;
        const double maxTravel = 3.5;
        if (_simulationRail == null)
        {
            SimulationCanvas.Children.Clear();
            var muted = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x4B, 0x57, 0x68));
            for (var index = 0; index < 8; index++)
            {
                var y = chartTop + index * chartHeight / 7;
                SimulationCanvas.Children.Add(new TextBlock
                {
                    Text = $"{index * 0.5:0.0}",
                    FontSize = 9,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = muted,
                });
                Canvas.SetTop(SimulationCanvas.Children[^1], y - 7);
                SimulationCanvas.Children.Add(new Line
                {
                    X1 = 48,
                    X2 = index % 2 == 0 ? 66 : 58,
                    Y1 = y,
                    Y2 = y,
                    Stroke = muted,
                    StrokeThickness = 1,
                });
            }

            _simulationRail = new Border
            {
                Width = 32,
                Height = chartHeight,
                CornerRadius = new CornerRadius(16),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x11, 0x18, 0x22)),
                BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x33, 0x3E, 0x4E)),
                BorderThickness = new Thickness(1),
            };
            Canvas.SetLeft(_simulationRail, 82);
            Canvas.SetTop(_simulationRail, chartTop);
            SimulationCanvas.Children.Add(_simulationRail);
        }

        if (_simulationFill == null)
        {
            _simulationFill = new Border
            {
                Width = 24,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x00, 0xA4, 0xEF)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(_simulationFill, 86);
            SimulationCanvas.Children.Add(_simulationFill);
        }

        if (_simulationTopDead == null)
        {
            _simulationTopDead = new Border
            {
                Width = 24,
                CornerRadius = new CornerRadius(12, 12, 0, 0),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xCC, 0xE9, 0xB9, 0x49)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(_simulationTopDead, 86);
            Canvas.SetTop(_simulationTopDead, chartTop + 1);
            SimulationCanvas.Children.Add(_simulationTopDead);
        }

        if (_simulationBottomDead == null)
        {
            _simulationBottomDead = new Border
            {
                Width = 24,
                CornerRadius = new CornerRadius(0, 0, 12, 12),
                Background = new SolidColorBrush(ColorHelper.FromArgb(0xCC, 0xE2, 0x72, 0x7A)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(_simulationBottomDead, 86);
            SimulationCanvas.Children.Add(_simulationBottomDead);
        }

        if (_simulationTriggerMarker == null)
        {
            _simulationTriggerMarker = new Line
            {
                X1 = 68,
                X2 = 130,
                Stroke = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x00, 0xA4, 0xEF)),
                StrokeThickness = 2,
            };
            SimulationCanvas.Children.Add(_simulationTriggerMarker);
        }

        if (_simulationCurrentMarker == null)
        {
            _simulationCurrentMarker = new Line
            {
                X1 = 64,
                X2 = 134,
                Stroke = new SolidColorBrush(Colors.White),
                StrokeThickness = 2,
            };
            SimulationCanvas.Children.Add(_simulationCurrentMarker);
        }

        var fillHeight = Math.Clamp(travel / maxTravel, 0, 1) * chartHeight;
        _simulationFill.Height = fillHeight;
        _simulationFill.Visibility = fillHeight > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(_simulationFill, chartTop + 1);

        var topDeadHeight = Math.Clamp(TopDeadSlider.Value / maxTravel, 0, 1) * chartHeight;
        _simulationTopDead.Height = topDeadHeight;
        _simulationTopDead.Visibility = topDeadHeight > 0.5 ? Visibility.Visible : Visibility.Collapsed;

        var bottomDeadHeight = Math.Clamp(BottomDeadSlider.Value / maxTravel, 0, 1) * chartHeight;
        _simulationBottomDead.Height = bottomDeadHeight;
        _simulationBottomDead.Visibility = bottomDeadHeight > 0.5 ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(_simulationBottomDead, chartBottom - bottomDeadHeight - 1);

        var triggerY = chartTop + Math.Clamp(PressSlider.Value / maxTravel, 0, 1) * chartHeight;
        _simulationTriggerMarker.Y1 = triggerY;
        _simulationTriggerMarker.Y2 = triggerY;
        var currentY = chartTop + fillHeight;
        _simulationCurrentMarker.Y1 = currentY;
        _simulationCurrentMarker.Y2 = currentY;
        _simulationCurrentMarker.Visibility = travel > 0.005 ? Visibility.Visible : Visibility.Collapsed;

        TestTopDeadText.Text = $"顶部死区 {TopDeadSlider.Value:0.00}";
        TestTriggerText.Text = $"触发 {PressSlider.Value:0.00}";
        TestBottomDeadText.Text = $"底部死区 {BottomDeadSlider.Value:0.00}";
    }

    private void ShowStatus(string message, InfoBarSeverity severity, string title = "磁轴设置")
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}

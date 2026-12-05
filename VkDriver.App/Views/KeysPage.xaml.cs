using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using VkDriver.App.Controls;
using VkDriver.App.Devices;
using VkDriver.App.Services;
using VkDriver.Core.Devices;
using VkDriver.Core.Protocols;
using Windows.System;
using Windows.UI.Core;

namespace VkDriver.App.Views;

public sealed partial class KeysPage : Page, IDeviceAware
{
    private sealed record FunctionOption(string Token, string Display);

    private readonly record struct PendingKeyboardKey(
        string KeyId,
        int Layer,
        bool FnLayer);

    private sealed class MacroChoice
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string Summary { get; init; }
        public bool IsSelected { get; init; }
    }

    private static readonly string[] MouseTypes = ["键盘键", "鼠标键", "宏", "多媒体", "DPI", "禁用"];
    private static readonly string[] MouseFunctions = ["左键", "右键", "中键", "前进", "后退", "滚轮向上", "滚轮向下"];
    private static readonly string[] MediaFunctions = ["音量 +", "音量 -", "静音", "播放/暂停", "上一曲", "下一曲", "计算器", "邮件"];
    private static readonly string[] BasicKeys =
    [
        "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
        "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "[", "]",
        ";", "'", ",", ".", "/", "\\", "`",
    ];
    private static readonly string[] ExtendedKeys =
    [
        "LCtrl", "RCtrl", "LShift", "RShift", "LAlt", "RAlt", "LWin", "RWin",
        "Esc", "Tab", "CapsLock", "Backspace", "Enter", "Space", "PrintScreen",
        "ScrollLock", "Pause", "Insert", "Delete", "Home", "End", "PageUp", "PageDown",
        "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "F1", "F2", "F3", "F4",
        "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
    ];
    private static readonly string[] SpecialKeys =
    [
        "Fn", "宏", "音量 +", "音量 -", "静音", "播放/暂停", "上一曲", "下一曲",
        "计算器", "邮件", "浏览器", "鼠标左键", "鼠标右键", "鼠标中键", "滚轮向上",
        "滚轮向下", "DPI 循环", "禁用",
    ];
    private static readonly (string Label, string Function)[] DpiActions =
    [
        ("循环切换", "循环切换"),
        ("DPI +", "dpi+"),
        ("DPI -", "dpi-"),
    ];
    private static readonly string[] FnDefaultKeys =
    [
        "k1", "k2", "k3", "k4", "k5", "k6", "k7", "k8", "k9", "k10", "k11", "k12", "ins",
    ];
    private static readonly string[] FnLockedKeys =
    [
        "k0", "k27", "k28", "k30", "k31", "k32", "k33", "k58", "k69",
        "k70", "k71", "k72", "k73", "k74", "k75", "k76", "k77", "k78",
        "k79", "k80", "k81",
    ];
    private static readonly IReadOnlyDictionary<string, string> DefaultTopRightBindings =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["knob-counterclockwise"] = "音量 -",
            ["knob-clockwise"] = "音量 +",
            ["knob-press"] = "静音",
        };

    private IDeviceProvider? _device;
    private DeviceState? _state;
    private DevicePreferences? _preferences;
    private KeyBinding? _selected;
    private string? _selectedKeyboardKeyId = "k32";
    private int _typeIndex;
    private int _workspaceIndex;
    private string _category = "basic";
    private readonly Dictionary<string, Border> _hot = new();
    private readonly Dictionary<PendingKeyboardKey, string> _pendingKeyboardEdits = [];
    private readonly HashSet<string> _comboTokens = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedMacroId;
    private IReadOnlyList<Macro> _macros = [];
    private string _capturedKeyboardFunction = "";
    private string _pendingCombo = "";
    private bool _capturing;
    private bool _capturingCombo;
    private bool _isKeyboard;
    private bool _keyboardControlsInitialized;
    private string? _keyboardControlDeviceId;
    private bool _syncing;
    private int _loadGeneration;
    private CancellationTokenSource? _readCancellation;
    private CancellationTokenSource? _writeCancellation;
    private ReadProgressAnimator? _readProgressAnimator;

    public KeysPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => DetachDeviceAndInvalidateLoad();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => OnDeviceChanged(App.Devices.Current);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _readCancellation?.Cancel();
        _writeCancellation?.Cancel();
        _readProgressAnimator?.Dispose();
        SaveKeyboardPreferences();
        DetachDeviceAndInvalidateLoad();
        base.OnNavigatedFrom(e);
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        if (_device != null) _device.StateChanged -= OnStateChanged;
        var generation = ++_loadGeneration;
        _device = device;
        if (device == null)
        {
            M2SafeWriteNotice.IsOpen = false;
            return;
        }
        RefreshM2SafeWriteNotice(device);

        try
        {
            _state = DeviceState.CreatePlaceholder(device.Model);
            _macros = [];
            _preferences = App.ApplicationProfiles.GetPreferences(device.Model.Id);
            _isKeyboard = device.Model.Kind == DeviceKind.Keyboard;
            _comboTokens.Clear();
            _pendingKeyboardEdits.Clear();
            foreach (var edit in _preferences.Keyboard.PendingEdits)
            {
                if (string.IsNullOrWhiteSpace(edit.KeyId) ||
                    string.IsNullOrWhiteSpace(edit.Function))
                    continue;
                _pendingKeyboardEdits[new PendingKeyboardKey(
                    edit.KeyId,
                    Math.Clamp(edit.Layer, 0, 3),
                    edit.FnLayer)] = edit.Function;
            }
            _selectedMacroId = null;
            Render();

            var hardwareState = await device.ReadStateAsync();
            if (!IsCurrentLoad(device, generation)) return;
            _state = App.ApplicationProfiles.OverlayPreferences(
                device.Model.Id,
                hardwareState);
            var macros = App.ApplicationProfiles.IsApplicationProfileActive(device.Model.Id)
                ? _preferences.Macros.ToList()
                : await device.GetMacrosAsync();
            if (!IsCurrentLoad(device, generation)) return;
            _macros = macros;
            device.StateChanged += OnStateChanged;
            if (_isKeyboard)
            {
                _selectedKeyboardKeyId ??= "k32";
                _selected = null;
            }
            else
            {
                _selected = _state.Keys.FirstOrDefault(k => !k.IsReadOnly) ?? _state.Keys.FirstOrDefault();
                _typeIndex = InferTypeIndex(_selected?.Function);
            }
            Render();
            if (_isKeyboard) LoadSelectedBindingIntoEditor(_selectedKeyboardKeyId);
            var warnings = new List<string>();
            var safeWriter = device as IM2ProSideKeyWriter;
            if (safeWriter is { IsSideKeyWriteLocked: true })
                warnings.Add(
                    "M2 Pro 安全写入已锁定。请断开接收器并使用官方驱动恢复，再在“设置”中清除安全锁。");
            else if (device.Model.Protocol == "legacy64" &&
                     safeWriter is not { IsSideKeyWriteEnabled: true })
                warnings.Add(RongYuanProvider.Legacy64KeyWriteDisabledMessage);
            if (!string.IsNullOrWhiteSpace(_state.ReadError))
                warnings.Add(_state.ReadError);
            if (warnings.Count > 0)
            {
                ShowStatus(
                    string.Join(Environment.NewLine, warnings),
                    InfoBarSeverity.Warning,
                    safeWriter is { IsSideKeyWriteLocked: true }
                        ? "安全写入已锁定"
                        : safeWriter is { IsSideKeyWriteEnabled: true }
                            ? "读取受限"
                            : device.Model.Protocol == "legacy64"
                            ? "安全写入未启用"
                            : "读取受限");
            }
            else if (safeWriter is { IsSideKeyWriteEnabled: true })
            {
                ShowStatus(
                    "M2 Pro 实验性安全侧键写入已启用：仅支持逐个写入侧键，单帧发送并校验 ACK 头部、长度标记、状态与命令回显。",
                    InfoBarSeverity.Success,
                    "安全写入已启用");
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentLoad(device, generation)) return;
            LogKeyboardRead($"page-load error {ex}");
            ShowStatus(ex.Message, InfoBarSeverity.Error, "按键读取失败");
        }
    }

    private void OnStateChanged(object? sender, DeviceState state)
    {
        var device = _device;
        if (device == null || !ReferenceEquals(sender, device)) return;
        var generation = _loadGeneration;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsCurrentLoad(device, generation)) return;

            var displayed = App.ApplicationProfiles.OverlayPreferences(
                device.Model.Id,
                state);
            var previous = _state;
            _state = displayed;

            if (!_isKeyboard)
            {
                var selectedKeyId = _selected?.KeyId;
                if (selectedKeyId != null)
                {
                    _selected = displayed.Keys.FirstOrDefault(
                        key => key.KeyId == selectedKeyId);
                }
            }

            if (previous != null &&
                previous.Keys.SequenceEqual(displayed.Keys) &&
                previous.FnKeys.SequenceEqual(displayed.FnKeys) &&
                previous.Keyboard == displayed.Keyboard)
            {
                return;
            }

            Render();
        });
    }

    private bool IsCurrentLoad(IDeviceProvider? device, int generation) =>
        device != null &&
        generation == _loadGeneration &&
        ReferenceEquals(device, _device);

    private void DetachDeviceAndInvalidateLoad()
    {
        _loadGeneration++;
        if (_device == null) return;
        _device.StateChanged -= OnStateChanged;
        _device = null;
    }

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
        new(ColorHelper.FromArgb(a, r, g, b));

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    private void Render()
    {
        if (_state == null || _device == null) return;
        _syncing = true;
        try
        {
            _isKeyboard = _device.Model.Kind == DeviceKind.Keyboard;
            PageTitle.Text = _isKeyboard ? "键盘设置" : "按键";
            DeviceChip.Text = _isKeyboard
                ? $"{_device.Model.DisplayName} · {_device.Model.Layers} 层 · 磁轴"
                : _device.Model.DisplayName;
            KeyboardRoot.Visibility = _isKeyboard ? Visibility.Visible : Visibility.Collapsed;
            MouseRoot.Visibility = _isKeyboard ? Visibility.Collapsed : Visibility.Visible;
            KeyboardTopActions.Visibility = _isKeyboard ? Visibility.Visible : Visibility.Collapsed;
            LegendPanel.Visibility = _isKeyboard ? Visibility.Visible : Visibility.Collapsed;
            UpdatePendingWriteUi();
            WriteDeviceButton.Content = App.ApplicationProfiles.WriteButtonText(
                _device.Model.Id,
                "写入设备");

            if (_isKeyboard) RenderKeyboard();
            else RenderMouse();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RenderKeyboard()
    {
        if (_state == null || _device == null) return;
        var previousSyncing = _syncing;
        _syncing = true;
        try
        {
            var isFnLayer = _workspaceIndex == 1;
            var bindingSource = isFnLayer ? _state.FnKeys : _state.Keys;
            var currentLayer = Math.Clamp(_state.Keyboard.CurrentLayer, 0, Math.Max(0, (_device.Model.Layers - 1)));
            if (LayerBox.SelectedIndex != currentLayer)
                LayerBox.SelectedIndex = currentLayer;
            LegendPanel.Visibility = isFnLayer ? Visibility.Collapsed : Visibility.Visible;
            FnLegendPanel.Visibility = isFnLayer ? Visibility.Visible : Visibility.Collapsed;
            FnDefaultsText.Visibility = isFnLayer ? Visibility.Visible : Visibility.Collapsed;
            InitializeKeyboardControls();

            KeyboardBoard.BeginUpdate();
            try
            {
                KeyboardBoard.VisualMode = isFnLayer
                    ? MagKeyboardVisualMode.FnLayer
                    : MagKeyboardVisualMode.Assignment;
                KeyboardBoard.SetFnLayerStates(FnDefaultKeys, FnLockedKeys);
                var changedKeys = bindingSource
                    .Where(key => isFnLayer
                        ? !string.Equals(key.Function, "无功能", StringComparison.Ordinal)
                        : IsCustomizedBinding(key))
                    .Select(key => key.KeyId)
                    .ToHashSet(StringComparer.Ordinal);
                KeyboardBoard.SetChangedKeys(changedKeys);
                foreach (var key in bindingSource.Where(key =>
                             key.KeyId is "knob-counterclockwise" or "knob-clockwise" or "knob-press"))
                {
                    var function = GetKeyboardBinding(key.KeyId) ?? key.Function;
                    KeyboardBoard.SetKeyToolTip(
                        key.KeyId,
                        $"{key.DisplayName} · {Ry5088KeyCodec.DisplayToken(function)}");
                }
                if (_selectedKeyboardKeyId != null) KeyboardBoard.SetSelection(_selectedKeyboardKeyId);
            }
            finally
            {
                KeyboardBoard.EndUpdate();
            }

            UpdateSelectedKeyLabel();
            RenderCategory();
            RefreshMacroList();
            MacroCountText.Text = $"{_macros.Count}/40";
        }
        finally
        {
            _syncing = previousSyncing;
        }
    }

    private void InitializeKeyboardControls()
    {
        if (_device == null) return;
        if (_keyboardControlsInitialized && _keyboardControlDeviceId == _device.Model.Id)
        {
            WorkspaceSegment.SetSelected(_workspaceIndex);
            return;
        }

        _keyboardControlDeviceId = _device.Model.Id;
        WorkspaceSegment.ItemsSource = ["自定义按键", "Fn 层"];
        WorkspaceSegment.SetSelected(_workspaceIndex);
        LayerBox.ItemsSource = Enumerable.Range(1, Math.Max(1, _device.Model.Layers))
            .Select(index => $"板载层 {index}")
            .ToArray();
        LayerBox.SelectedIndex = 0;
        _keyboardControlsInitialized = true;
    }

    private void RenderCategory()
    {
        string[] tokens;
        string header;
        switch (_category)
        {
            case "extended":
                tokens = ExtendedKeys;
                header = "扩展字符";
                break;
            case "special":
                tokens = SpecialKeys;
                header = "特殊字符";
                break;
            default:
                tokens = BasicKeys;
                header = "基本字符";
                break;
        }
        var items = tokens
            .Select(token => new FunctionOption(token, DisplayFunctionToken(token)))
            .ToArray();
        CategoryHeader.Text = header;
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            FunctionGrid.ItemsSource = items;
            FunctionGrid.SelectedItems.Clear();
            foreach (var item in items.Where(item => _comboTokens.Contains(item.Token)))
                FunctionGrid.SelectedItems.Add(item);
        }
        finally
        {
            _syncing = wasSyncing;
        }
        UpdateComboPreview();
        var categoryIndex = _category switch
        {
            "extended" => 1,
            "special" => 2,
            _ => 0,
        };
        if (CharacterCategoryList.SelectedIndex != categoryIndex)
        {
            _syncing = true;
            CharacterCategoryList.SelectedIndex = categoryIndex;
            _syncing = wasSyncing;
        }
    }

    private string KeyboardKeyName(string? keyId)
        => KeyboardBoard.GetKeyDisplayName(keyId);

    private bool IsCustomizedBinding(KeyBinding key)
    {
        if (!Ry5088KeyCodec.TryGetKey(key.KeyId, out var definition))
            return !string.Equals(key.Function, key.DisplayName, StringComparison.OrdinalIgnoreCase);
        if (GetPendingBinding(key.KeyId) is { } preview)
            return !string.Equals(preview, definition.DefaultFunction, StringComparison.OrdinalIgnoreCase);
        return !string.Equals(key.Function, definition.DefaultFunction, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateSelectedKeyLabel()
    {
        if (_selectedKeyboardKeyId == null)
        {
            SelectedKeyLabel.Text = "当前选择 · 未选择";
            return;
        }
        var bindings = _workspaceIndex == 1 ? _state?.FnKeys : _state?.Keys;
        var binding = bindings?.FirstOrDefault(key => key.KeyId == _selectedKeyboardKeyId);
        var function = GetKeyboardBinding(_selectedKeyboardKeyId);
        var keyName = KeyboardKeyName(_selectedKeyboardKeyId);
        if (binding == null || string.IsNullOrWhiteSpace(function) ||
            string.Equals(keyName, Ry5088KeyCodec.DisplayToken(function), StringComparison.OrdinalIgnoreCase))
        {
            SelectedKeyLabel.Text = $"当前选择 · {keyName}";
            return;
        }
        SelectedKeyLabel.Text = $"当前选择 · {keyName} · {Ry5088KeyCodec.DisplayToken(function)}";
    }

    private void RenderMouse()
    {
        if (_state == null) return;
        _selected ??= _state.Keys.FirstOrDefault();

        KeyCanvas.Children.Clear();
        _hot.Clear();
        DrawMouse();

        SelectedTitle.Text = _selected == null ? "—" : _selected.DisplayName;
        SelectedCurrent.Text = _selected == null
            ? ""
            : $"当前：{RongYuanBindingCodec.DisplayFunction(_selected.Function, _macros)}";

        TypeSegment.ItemsSource = MouseTypes;
        if (TypeSegment.SelectedIndex != _typeIndex) TypeSegment.SetSelected(_typeIndex);

        var type = MouseTypes[Math.Clamp(_typeIndex, 0, MouseTypes.Length - 1)];
        var mouseFunctions = _device?.Model.Id == "m2pro"
            ? MouseFunctions.Where(function => function is not ("滚轮向上" or "滚轮向下")).ToArray()
            : MouseFunctions;
        var options = type switch
        {
            "鼠标键" => mouseFunctions,
            "多媒体" => MediaFunctions,
            "禁用" => ["禁用"],
            _ => Array.Empty<string>(),
        };
        FunctionBox.ItemsSource = options;
        if (_selected != null && options.Contains(RongYuanBindingCodec.DisplayFunction(_selected.Function, _macros)))
            FunctionBox.SelectedItem = RongYuanBindingCodec.DisplayFunction(_selected.Function, _macros);
        else if (options.Length > 0) FunctionBox.SelectedIndex = 0;

        FunctionPanel.Visibility = type is "鼠标键" or "多媒体" or "禁用"
            ? Visibility.Visible
            : Visibility.Collapsed;
        KeyboardExtra.Visibility = type == "键盘键" ? Visibility.Visible : Visibility.Collapsed;
        MacroExtra.Visibility = type == "宏" ? Visibility.Visible : Visibility.Collapsed;
        DpiExtra.Visibility = type == "DPI" ? Visibility.Visible : Visibility.Collapsed;

        if (type == "键盘键")
        {
            if (!_capturing)
            {
                _capturedKeyboardFunction = IsKeyboardFunction(_selected?.Function)
                    ? _selected!.Function
                    : "";
            }
            CapturedKeyText.Text = string.IsNullOrWhiteSpace(_capturedKeyboardFunction)
                ? "尚未录制"
                : _capturedKeyboardFunction;
        }

        MacroBox.Items.Clear();
        ComboBoxItem? selectedMacroItem = null;
        foreach (var macro in _macros)
        {
            var item = new ComboBoxItem { Content = macro.Name, Tag = macro.Id };
            MacroBox.Items.Add(item);
            if (_selected?.Function == RongYuanBindingCodec.FormatMacro(macro)) selectedMacroItem = item;
        }
        if (selectedMacroItem != null) MacroBox.SelectedItem = selectedMacroItem;
        else if (MacroBox.Items.Count > 0) MacroBox.SelectedIndex = 0;

        if (DpiActionBox.Items.Count == 0)
        {
            foreach (var action in DpiActions)
                DpiActionBox.Items.Add(new ComboBoxItem { Content = action.Label, Tag = action.Function });
        }
        var selectedDpi = DpiActions
            .Select((action, index) => (action.Function, index))
            .FirstOrDefault(pair => pair.Function == _selected?.Function);
        DpiActionBox.SelectedIndex = selectedDpi.Function == null ? 0 : selectedDpi.index;

        KeyList.Items.Clear();
        foreach (var key in _state.Keys)
        {
            var row = new Grid { Padding = new Thickness(12, 6, 12, 6), Tag = key.KeyId };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.Children.Add(new TextBlock
            {
                Text = key.DisplayName,
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            });
            var function = new TextBlock
            {
                Text = RongYuanBindingCodec.DisplayFunction(key.Function, _macros),
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            };
            Grid.SetColumn(function, 1);
            row.Children.Add(function);
            var mutable = new TextBlock
            {
                Text = key.IsReadOnly ? "固件锁定" : "可改",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            };
            Grid.SetColumn(mutable, 2);
            row.Children.Add(mutable);
            if (!key.IsReadOnly)
            {
                var reset = new Button
                {
                    Content = "恢复",
                    FontSize = 12,
                    Padding = new Thickness(8, 2, 8, 2),
                    Tag = key.KeyId,
                };
                reset.Click += ResetOne_Click;
                Grid.SetColumn(reset, 3);
                row.Children.Add(reset);
            }
            KeyList.Items.Add(row);
        }

        Highlight(_selected?.KeyId);
    }

    private static int InferTypeIndex(string? function)
    {
        if (string.IsNullOrWhiteSpace(function)) return 0;
        if (function.StartsWith(RongYuanBindingCodec.MacroPrefix, StringComparison.Ordinal)) return 2;
        if (MouseFunctions.Contains(function)) return 1;
        if (MediaFunctions.Contains(function)) return 3;
        if (function is "循环切换" or "dpi+" or "dpi-") return 4;
        if (function == "禁用") return 5;
        return 0;
    }

    private static bool IsKeyboardFunction(string? function) =>
        !string.IsNullOrWhiteSpace(function) &&
        !function.StartsWith(RongYuanBindingCodec.MacroPrefix, StringComparison.Ordinal) &&
        !MouseFunctions.Contains(function) &&
        !MediaFunctions.Contains(function) &&
        function is not ("循环切换" or "dpi+" or "dpi-" or "禁用");

    private void DrawMouse()
    {
        var cx = 170.0;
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
                                StartPoint = new Windows.Foundation.Point(cx, 20),
                                Segments =
                                {
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx + 70, 20), Point2 = new Windows.Foundation.Point(cx + 90, 85), Point3 = new Windows.Foundation.Point(cx + 90, 160) },
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx + 90, 245), Point2 = new Windows.Foundation.Point(cx + 65, 330), Point3 = new Windows.Foundation.Point(cx, 345) },
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx - 65, 330), Point2 = new Windows.Foundation.Point(cx - 90, 245), Point3 = new Windows.Foundation.Point(cx - 90, 160) },
                                    new BezierSegment { Point1 = new Windows.Foundation.Point(cx - 90, 85), Point2 = new Windows.Foundation.Point(cx - 70, 20), Point3 = new Windows.Foundation.Point(cx, 20) },
                                },
                                IsClosed = true,
                            },
                        },
                    },
                },
            },
        };
        Canvas.SetLeft(body, 0);
        Canvas.SetTop(body, 10);
        KeyCanvas.Children.Add(body);
        var split = new Line
        {
            X1 = cx,
            Y1 = 35,
            X2 = cx,
            Y2 = 185,
            Stroke = Brush(0x80, 0x45, 0x4E, 0x5C),
            StrokeThickness = 1,
        };
        Canvas.SetTop(split, 10);
        KeyCanvas.Children.Add(split);
        var wheel = new Border
        {
            Width = 18,
            Height = 52,
            CornerRadius = new CornerRadius(9),
            Background = Brush(0xFF, 0x14, 0x18, 0x1E),
            BorderBrush = Brush(0xFF, 0x45, 0x4E, 0x5C),
            BorderThickness = new Thickness(1),
        };
        Canvas.SetLeft(wheel, cx - 9);
        Canvas.SetTop(wheel, 102);
        KeyCanvas.Children.Add(wheel);

        var hasWheelZones = _state!.Keys.Any(key => key.KeyId is "wheelup" or "wheeldown");
        foreach (var key in _state!.Keys)
        {
            var (x, y, width, height) = key.KeyId switch
            {
                "left" => (cx - 86.0, 38.0, 82.0, 60.0),
                "right" => (cx + 4.0, 38.0, 82.0, 60.0),
                "wheelup" => (cx - 9.0, 102.0, 18.0, 23.0),
                "middle" when !hasWheelZones => (cx - 9.0, 102.0, 18.0, 52.0),
                "middle" => (cx - 9.0, 125.0, 18.0, 14.0),
                "wheeldown" => (cx - 9.0, 139.0, 18.0, 15.0),
                "side1" => (cx - 98.0, 132.0, 14.0, 44.0),
                "side2" => (cx - 98.0, 180.0, 14.0, 44.0),
                _ => (0.0, 0.0, 0.0, 0.0),
            };
            if (width == 0) continue;
            var tile = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(4),
                Background = Brush(0x2E, 0x00, 0xA4, 0xEF),
                BorderBrush = Brush(0x99, 0x00, 0xA4, 0xEF),
                BorderThickness = new Thickness(1),
                Tag = key.KeyId,
            };
            Canvas.SetLeft(tile, x);
            Canvas.SetTop(tile, y);
            tile.PointerPressed += (_, _) => SelectMouseKey(key.KeyId);
            KeyCanvas.Children.Add(tile);
            _hot[key.KeyId] = tile;
        }
    }

    private void SelectMouseKey(string id)
    {
        _selected = _state?.Keys.FirstOrDefault(key => key.KeyId == id);
        if (_selected != null) _typeIndex = InferTypeIndex(_selected.Function);
        Render();
    }

    private void Highlight(string? id)
    {
        foreach (var (keyId, border) in _hot)
        {
            var selected = keyId == id;
            border.Background = selected ? Brush(0xFF, 0x00, 0xA4, 0xEF) : Brush(0x2E, 0x00, 0xA4, 0xEF);
            border.BorderBrush = selected ? Brush(0xFF, 0x00, 0xA4, 0xEF) : Brush(0x99, 0x00, 0xA4, 0xEF);
        }
    }

    private void KeyboardBoard_KeyClicked(object? sender, string keyId)
    {
        if (_workspaceIndex == 1 && FnLockedKeys.Contains(keyId))
        {
            KeyboardBoard.SetSelection(_selectedKeyboardKeyId);
            ShowStatus(
                $"{KeyboardKeyName(keyId)} 是系统按键，无法在 Fn 层自定义。",
                InfoBarSeverity.Warning,
                "系统按键");
            return;
        }
        if (!string.Equals(_selectedKeyboardKeyId, keyId, StringComparison.Ordinal))
        {
            _selectedKeyboardKeyId = keyId;
        }
        RenderKeyboard();
        LoadSelectedBindingIntoEditor(keyId);
        UpdateSelectedKeyLabel();
    }

    private void WorkspaceSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing) return;
        _workspaceIndex = index;
        RenderKeyboard();
    }

    private void CharacterCategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || CharacterCategoryList.SelectedItem is not ListViewItem { Tag: string category }) return;
        _category = category;
        RenderCategory();
    }

    private void FunctionGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        var visibleItems = FunctionGrid.ItemsSource is IEnumerable<FunctionOption> visible
            ? visible.ToArray()
            : [];
        var selectedItems = FunctionGrid.SelectedItems.OfType<FunctionOption>()
            .Select(option => option.Token)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in visibleItems)
        {
            if (selectedItems.Contains(item.Token)) _comboTokens.Add(item.Token);
            else _comboTokens.Remove(item.Token);
        }
        if (selectedItems.Count > 0 && _selectedMacroId != null)
        {
            _selectedMacroId = null;
            _syncing = true;
            KeyboardMacroList.SelectedItem = null;
            _syncing = false;
            RefreshMacroList();
        }
        UpdateComboPreview();
    }

    private async void ApplyCombo_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedKeyboardKeyId == null)
        {
            ShowStatus("请先在键盘上选择一个按键。", InfoBarSeverity.Warning);
            return;
        }
        if (_device is not IKeyboardProvider keyboard)
        {
            ShowStatus("当前设备没有可用的键盘配置协议。", InfoBarSeverity.Error);
            return;
        }

        var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id);
        string function;
        if (_selectedMacroId != null)
        {
            var macro = _macros.FirstOrDefault(item => item.Id == _selectedMacroId);
            if (macro == null)
            {
                ShowStatus("所选宏已不存在，请重新选择。", InfoBarSeverity.Warning);
                return;
            }
            try
            {
                if (macro.Slot < 0)
                {
                    if (profileMode)
                    {
                        var preferences = App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                        var used = preferences.Macros
                            .Where(item => item.Slot >= 0)
                            .Select(item => item.Slot)
                            .ToHashSet();
                        var slot = Enumerable.Range(0, 50).FirstOrDefault(index => !used.Contains(index), -1);
                        if (slot < 0)
                            throw new InvalidOperationException("应用配置中的宏槽位已满。");
                        macro = macro with { Slot = slot };
                        preferences.Macros.RemoveAll(item => item.Id == macro.Id);
                        preferences.Macros.Add(macro);
                        App.ApplicationProfiles.SavePreferences(_device.Model.Id, preferences);
                        _macros = preferences.Macros.ToList();
                    }
                    else
                    {
                        await _device.SaveMacroAsync(macro);
                        _macros = await _device.GetMacrosAsync();
                        macro = _macros.First(item => item.Id == macro.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatus(ex.Message, InfoBarSeverity.Error, "宏写入失败");
                return;
            }
            function = $"{Ry5088KeyCodec.MacroPrefix}{macro.Slot}";
        }
        else if (_comboTokens.Count > 0)
        {
            function = string.Join("+", OrderComboTokens(_comboTokens));
        }
        else
        {
            ShowStatus("请先选择至少一个字符、修饰键或宏。", InfoBarSeverity.Warning);
            return;
        }

        try
        {
            ApplyComboButton.IsEnabled = false;
            var targetKeyId = _selectedKeyboardKeyId;
            var targetKeyName = KeyboardKeyName(targetKeyId);
            SetPendingBinding(targetKeyId, function);
            KeyboardBoard.MarkChanged(targetKeyId);
            SaveKeyboardPreferences();
            RenderKeyboard();
            if (_selectedKeyboardKeyId != null)
                LoadSelectedBindingIntoEditor(_selectedKeyboardKeyId);
            UpdateSelectedKeyLabel();
            UpdatePendingWriteUi();
            ShowStatus(
                profileMode
                    ? $"{targetKeyName} 已保存到当前应用配置。"
                    : $"{targetKeyName} 已加入本地待写入列表。点击“写入到键盘”统一提交。",
                InfoBarSeverity.Success,
                "已应用");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "按键写入失败");
        }
        finally
        {
            ApplyComboButton.IsEnabled = true;
        }
    }

    private void UpdateComboPreview()
    {
        if (_selectedMacroId != null)
        {
            var macro = _macros.FirstOrDefault(item => item.Id == _selectedMacroId);
            CapturedComboText.Text = macro == null ? "未选择" : $"宏：{macro.Name}";
            return;
        }
        CapturedComboText.Text = _comboTokens.Count == 0
            ? "未选择组合键"
            : string.Join("+", OrderComboTokens(_comboTokens).Select(DisplayFunctionToken));
    }

    private void KeyboardMacroList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || KeyboardMacroList.SelectedItem is not MacroChoice choice) return;
        _selectedMacroId = choice.Id;
        _comboTokens.Clear();
        _syncing = true;
        FunctionGrid.SelectedItems.Clear();
        _syncing = false;
        RefreshMacroList();
        UpdateComboPreview();
    }

    private void RefreshMacroList()
    {
        var selectedId = _selectedMacroId;
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            KeyboardMacroList.ItemsSource = _macros.Select(macro => new MacroChoice
            {
                Id = macro.Id,
                Name = macro.Name,
                Summary = $"{macro.Steps.Count} 步 · {macro.Loop}",
                IsSelected = string.Equals(macro.Id, selectedId, StringComparison.Ordinal),
            }).ToList();
            KeyboardMacroList.SelectedItem = (KeyboardMacroList.ItemsSource as IEnumerable<MacroChoice>)?
                .FirstOrDefault(item => item.Id == selectedId);
            KeyboardMacroList.Visibility = _macros.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            KeyboardMacroEmptyText.Visibility = _macros.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    private static IEnumerable<string> OrderComboTokens(IEnumerable<string> tokens)
    {
        string[] priority =
        [
            "LCtrl", "RCtrl", "Ctrl",
            "LShift", "RShift", "Shift",
            "LAlt", "RAlt", "Alt",
            "LWin", "RWin", "Win",
            "Fn",
        ];
        return tokens
            .OrderBy(token =>
            {
                var index = Array.FindIndex(priority, value => string.Equals(value, token, StringComparison.OrdinalIgnoreCase));
                return index < 0 ? priority.Length : index;
            })
            .ThenBy(token => token, StringComparer.OrdinalIgnoreCase);
    }

    private static string DisplayFunctionToken(string token) => token switch
    {
        "ArrowUp" => "↑",
        "ArrowDown" => "↓",
        "ArrowLeft" => "←",
        "ArrowRight" => "→",
        "LCtrl" or "ControlLeft" => "左Ctrl",
        "RCtrl" or "ControlRight" => "右Ctrl",
        "LShift" or "ShiftLeft" => "左Shift",
        "RShift" or "ShiftRight" => "右Shift",
        "LAlt" or "AltLeft" => "左Alt",
        "RAlt" or "AltRight" => "右Alt",
        "CapsLock" => "Caps",
        "Backspace" => "Backspace",
        "PrintScreen" => "PrtSc",
        "ScrollLock" => "ScrLk",
        "PageUp" => "PgUp",
        "PageDown" => "PgDn",
        "音量 +" => "音量+",
        "音量 -" => "音量-",
        "播放/暂停" => "播放/暂停",
        "上一曲" => "上一曲",
        "下一曲" => "下一曲",
        "鼠标左键" => "鼠标左键",
        "鼠标右键" => "鼠标右键",
        "鼠标中键" => "鼠标中键",
        _ => token,
    };

    private async void ReadDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null) return;
        var readProgress = BeginReadProgress(out var cancellation);
        ReadDeviceButton.IsEnabled = false;
        var readCompleted = false;
        try
        {
            var hardwareState = await _device.ReadStateAsync(cancellation.Token);
            _state = App.ApplicationProfiles.OverlayPreferences(
                _device.Model.Id,
                hardwareState);
            _macros = App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id)
                ? _preferences?.Macros.ToList() ?? []
                : await _device.GetMacrosAsync(cancellation.Token);
            if (!_isKeyboard)
            {
                var selectedKeyId = _selected?.KeyId;
                if (selectedKeyId != null)
                {
                    _selected = _state.Keys.FirstOrDefault(
                        key => key.KeyId == selectedKeyId);
                }
            }
            Render();
            LoadSelectedBindingIntoEditor(_selectedKeyboardKeyId);
            readCompleted = !_state.IsSleeping && string.IsNullOrWhiteSpace(_state.ReadError);
            if (_state.IsSleeping)
            {
                LogKeyboardRead($"sleeping battery={_state.Battery}");
                ShowStatus("接收器已检测到键盘，但键盘当前处于休眠状态。请按任意键唤醒后重试。", InfoBarSeverity.Warning, "键盘休眠");
            }
            else if (!string.IsNullOrWhiteSpace(_state.ReadError))
            {
                LogKeyboardRead($"partial {_state.ReadError}");
                ShowStatus(_state.ReadError, InfoBarSeverity.Warning, "读取不完整");
            }
            else
            {
                ShowStatus(
                    $"已读取 {_device.Model.DisplayName}：板载层 {_state.Keyboard.CurrentLayer + 1}，" +
                    $"{_state.ReportRate} Hz，电量 {_state.Battery}%。",
                    InfoBarSeverity.Success,
                    "读取完成");
                LogKeyboardRead(
                    $"ok id={_state.Serial} firmware={_state.Firmware} layer={_state.Keyboard.CurrentLayer} " +
                    $"report={_state.ReportRate} battery={_state.Battery}");
            }
            if (readCompleted)
                await readProgress.CompleteAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LogKeyboardRead($"error {ex}");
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

    private async void WriteToKeyboard_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not IKeyboardProvider keyboard || _pendingKeyboardEdits.Count == 0)
            return;

        var total = _pendingKeyboardEdits.Count;
        var system = _state?.Keyboard.System ?? "win";
        if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
        {
            SaveKeyboardPreferences();
            if (_state != null)
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
            ShowStatus(
                $"已将 {total} 个按键修改保存到当前应用配置。",
                InfoBarSeverity.Success,
                "已保存到配置");
            UpdatePendingWriteUi();
            return;
        }
        var bindings = _pendingKeyboardEdits
            .Select(pair => new KeyBindingWrite(
                pair.Key.KeyId,
                pair.Value,
                pair.Key.Layer,
                pair.Key.FnLayer,
                system))
            .ToList();

        _writeCancellation?.Cancel();
        _writeCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _writeCancellation = cancellation;
        ReadDeviceButton.IsEnabled = false;
        WriteToKeyboardButton.IsEnabled = false;
        ApplyComboButton.IsEnabled = false;
        WriteProgressBar.Value = 0;
        WriteProgressBar.Visibility = Visibility.Visible;
        try
        {
            var progress = new Progress<int>(written =>
            {
                WriteProgressBar.Value = total == 0 ? 100 : written * 100d / total;
                WriteToKeyboardText.Text = $"正在写入 {written}/{total}";
            });
            _state = await keyboard.ApplyKeyBindingsAsync(
                bindings,
                progress,
                cancellation.Token);
            _pendingKeyboardEdits.Clear();
            _comboTokens.Clear();
            SaveKeyboardPreferences();
            Render();
            LoadSelectedBindingIntoEditor(_selectedKeyboardKeyId);
            WriteProgressBar.Value = 100;
            await Task.Delay(180, cancellation.Token);
            ShowStatus(
                $"已将 {total} 个按键修改统一写入键盘。",
                InfoBarSeverity.Success,
                "写入完成");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "批量写入失败");
        }
        finally
        {
            WriteProgressBar.Visibility = Visibility.Collapsed;
            WriteProgressBar.Value = 0;
            ReadDeviceButton.IsEnabled = true;
            ApplyComboButton.IsEnabled = true;
            UpdatePendingWriteUi();
            if (ReferenceEquals(_writeCancellation, cancellation))
                _writeCancellation = null;
            cancellation.Dispose();
        }
    }

    private async void LayerBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (LayerBox.SelectedIndex < 0 || _device is not IKeyboardProvider keyboard) return;
        try
        {
            _syncing = true;
            await keyboard.SelectLayerAsync(LayerBox.SelectedIndex);
            _state = await _device.ReadStateAsync();
            Render();
            LoadSelectedBindingIntoEditor(_selectedKeyboardKeyId);
            ShowStatus($"已切换到板载层 {LayerBox.SelectedIndex + 1} 并回读配置。", InfoBarSeverity.Success, "板载层");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "板载层切换失败");
        }
        finally
        {
            _syncing = false;
        }
    }

    private void CaptureCombo_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedKeyboardKeyId == null)
        {
            ShowStatus("请先在键盘图上选择一个按键。", InfoBarSeverity.Warning);
            return;
        }
        _capturingCombo = true;
        CapturedComboText.Text = "等待输入…";
        CaptureComboButton.Focus(FocusState.Programmatic);
    }

    private void CaptureComboButton_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (!_capturingCombo || e.KeyStatus.WasKeyDown) return;
        if (IsModifier(e.Key))
        {
            CapturedComboText.Text = BuildModifierPreview();
            e.Handled = true;
            return;
        }

        var parts = new List<string>();
        parts.AddRange(PressedModifierTokens());
        parts.Add(KeyName(e.Key));
        _pendingCombo = string.Join("+", parts);
        CapturedComboText.Text = _pendingCombo;
        _capturingCombo = false;
        if (_selectedKeyboardKeyId != null)
        {
            SetPendingBinding(_selectedKeyboardKeyId, _pendingCombo);
            KeyboardBoard.MarkChanged(_selectedKeyboardKeyId);
            SaveKeyboardPreferences();
            RenderKeyboard();
            UpdateSelectedKeyLabel();
            UpdatePendingWriteUi();
        }
        ShowStatus(
            $"{KeyboardKeyName(_selectedKeyboardKeyId)} 已录制为 {_pendingCombo}。当前为界面预览。",
            InfoBarSeverity.Success,
            "组合键已录制");
        e.Handled = true;
    }

    private void RestoreKey_Click(object sender, RoutedEventArgs e)
    {
        var targetKeyId = _selectedKeyboardKeyId;
        if (targetKeyId == null) return;
        if (_device is not IKeyboardProvider)
        {
            ShowStatus("当前设备没有键盘配置协议。", InfoBarSeverity.Error);
            return;
        }
        var targetKeyName = KeyboardKeyName(targetKeyId);
        try
        {
            SetPendingBinding(targetKeyId, PendingDefaultFunction(targetKeyId));
            SaveKeyboardPreferences();
            KeyboardBoard.MarkChanged(targetKeyId);
            RenderKeyboard();
            if (_selectedKeyboardKeyId != null)
                LoadSelectedBindingIntoEditor(_selectedKeyboardKeyId);
            UpdateSelectedKeyLabel();
            UpdatePendingWriteUi();
            ShowStatus($"{targetKeyName} 已加入待写入列表，并恢复为默认功能。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "恢复默认失败");
        }
    }

    private void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not IKeyboardProvider)
        {
            ShowStatus("当前设备没有键盘配置协议。", InfoBarSeverity.Error);
            return;
        }
        try
        {
            var bindings = _workspaceIndex == 1 ? _state?.FnKeys : _state?.Keys;
            foreach (var key in bindings?.Where(key => !key.IsReadOnly) ?? [])
                SetPendingBinding(key.KeyId, PendingDefaultFunction(key.KeyId));
            _comboTokens.Clear();
            RenderCategory();
            SaveKeyboardPreferences();
            Render();
            ShowStatus("当前板载层的可修改按键已加入默认待写入列表。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "恢复默认失败");
        }
    }

    private async void Calibrate_Click(object sender, RoutedEventArgs e)
    {
        if (_state?.Connection != ConnectionKind.Usb)
        {
            ShowStatus(
                "行程校准需要 USB 有线连接。请连接数据线，等待设备从 2.4G 自动切换为 USB 后重试。",
                InfoBarSeverity.Warning,
                "未检测到 USB");
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "行程校准",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = "校准会重置当前键盘的磁轴行程范围。开始后请勿触碰键盘，等待初始化完成。",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new TextBlock
                    {
                        Text = "初始化完成后，请依次将每个按键按到底，再点击“完成校准”。校准期间不要拔线。",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
                    },
                },
            },
            PrimaryButtonText = "开始校准",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        var progressText = new TextBlock { Text = "正在初始化…", HorizontalAlignment = HorizontalAlignment.Center };
        var running = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "正在校准",
            Content = new StackPanel
            {
                Spacing = 12,
                Width = 360,
                Children = { progress, progressText },
            },
            PrimaryButtonText = "完成校准",
            CloseButtonText = "取消校准",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (_device is not IMagneticKeyboard magnetic)
        {
            running.Hide();
            ShowStatus("当前设备没有磁轴校准协议。", InfoBarSeverity.Error);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        var runningTask = running.ShowAsync().AsTask();
        var calibrationTask = magnetic.CalibrateAsync(
            new Progress<int>(value =>
            {
                progress.Value = value;
                progressText.Text = value >= 100
                    ? "校准完成"
                    : $"已完成 {value}% · 请依次将每个按键按到底";
            }),
            cancellation.Token);
        try
        {
            var firstCompleted = await Task.WhenAny(calibrationTask, runningTask);
            if (firstCompleted == runningTask)
            {
                var result = await runningTask;
                cancellation.Cancel();
                try
                {
                    await calibrationTask;
                }
                catch (OperationCanceledException)
                {
                }
                if (result == ContentDialogResult.Primary)
                {
                    progress.Value = 100;
                    progressText.Text = "校准完成";
                    ShowStatus("行程校准已结束并保存。", InfoBarSeverity.Success, "校准完成");
                }
                else
                {
                    ShowStatus("行程校准已取消。", InfoBarSeverity.Warning, "校准取消");
                }
                return;
            }

            await calibrationTask;
            progress.Value = 100;
            progressText.Text = "校准完成";
            running.Hide();
            await runningTask;
            ShowStatus("全部键位的行程校准已完成。", InfoBarSeverity.Success, "校准完成");
        }
        catch (OperationCanceledException)
        {
            running.Hide();
            await runningTask;
            ShowStatus("行程校准已取消。", InfoBarSeverity.Warning, "校准取消");
        }
        catch (Exception ex)
        {
            running.Hide();
            await runningTask;
            ShowStatus(ex.Message, InfoBarSeverity.Error, "校准失败");
        }
    }

    private void TypeSegment_SelectionChanged(object? sender, int index)
    {
        if (_syncing) return;
        _typeIndex = index;
        RenderMouse();
    }

    private void KeyList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KeyList.SelectedItem is Grid { Tag: string keyId } &&
            _state?.Keys.Any(key => key.KeyId == keyId) == true)
            SelectMouseKey(keyId);
    }

    private async void Write_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _selected == null || _state == null) return;
        var type = MouseTypes[_typeIndex];
        var function = type switch
        {
            "键盘键" => _capturedKeyboardFunction,
            "宏" when MacroBox.SelectedItem is ComboBoxItem { Tag: string macroId } => $"{RongYuanBindingCodec.MacroPrefix}{macroId}",
            "DPI" when DpiActionBox.SelectedItem is ComboBoxItem { Tag: string action } => action,
            _ => FunctionBox.SelectedItem as string ?? "",
        };
        if (string.IsNullOrWhiteSpace(function))
        {
            ShowStatus("请先录制或选择按键功能。", InfoBarSeverity.Warning);
            return;
        }

        try
        {
            StatusBar.IsOpen = false;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var keys = _state.Keys.Select(key => key.KeyId == _selected.KeyId
                    ? key with { Function = function }
                    : key).ToList();
                _state = _state with { Keys = keys };
                _preferences ??= App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                _preferences.KeyBindings[_selected.KeyId] = function;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                ShowStatus("按键设置已保存到当前应用配置。", InfoBarSeverity.Success);
                return;
            }
            if (_device is IM2ProSideKeyWriter safeWriter &&
                _device.Model.Id == DeviceModel.M2Pro.Id)
            {
                await WriteM2ProSideKeyAsync(safeWriter, _selected, function);
                return;
            }
            await _device.SetKeyBindingAsync(_selected.KeyId, function);
            ShowStatus("按键设置已写入设备。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "按键写入失败");
        }
    }

    private void RefreshM2SafeWriteNotice(IDeviceProvider device)
    {
        if (device is not IM2ProSideKeyWriter writer ||
            device.Model.Id != DeviceModel.M2Pro.Id)
        {
            M2SafeWriteNotice.IsOpen = false;
            return;
        }

        M2SafeWriteNotice.IsOpen = true;
        M2SafeWriteNotice.ActionButton.Visibility = Visibility.Visible;
        if (writer.IsSideKeyWriteLocked)
        {
            M2SafeWriteNotice.Severity = InfoBarSeverity.Error;
            M2SafeWriteNotice.Title = "安全写入已锁定";
            M2SafeWriteNotice.Message =
                "存在未完成或失败的写入记录。请断开接收器并使用官方驱动恢复，然后在“设置”中清除安全锁。";
        }
        else if (!writer.IsSideKeyWriteEnabled)
        {
            M2SafeWriteNotice.Severity = InfoBarSeverity.Warning;
            M2SafeWriteNotice.Title = "M2 Pro 按键写入默认停用";
            M2SafeWriteNotice.Message =
                "实验性安全模式只允许逐个写入侧键，单帧发送并校验 ACK 头部、长度标记、状态与命令回显。请先在“设置”中启用。";
        }
        else
        {
            M2SafeWriteNotice.Severity = InfoBarSeverity.Success;
            M2SafeWriteNotice.Title = "实验性安全侧键写入已启用";
            M2SafeWriteNotice.Message =
                "仅支持前进键和后退键；每次写入会保存事务记录并只发送一帧。应用配置自动切换仍不会写入按键。";
        }
    }

    private void OpenM2SafeWriteSettings_Click(object sender, RoutedEventArgs e) =>
        (App.Main as MainWindow)?.NavigateTo("settings");

    private async Task<bool> ConfirmM2ProSideKeyWriteAsync(
        string keyName,
        string function,
        byte[] target)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "M2 Pro 安全侧键写入",
            Content = new TextBlock
            {
                Text =
                    $"即将写入：{keyName} → {function}\n" +
                    $"目标字节：{Convert.ToHexString(target)}\n\n" +
                    "本次只会发送一帧按键配置，不会批量恢复其他按键。\n" +
                    "若出现左键联动、输入卡死或其他异常，请立即断开接收器并使用官方驱动恢复。",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 480,
            },
            PrimaryButtonText = "继续单帧写入",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task WriteM2ProSideKeyAsync(
        IM2ProSideKeyWriter writer,
        KeyBinding key,
        string function)
    {
        if (key.KeyId is not ("side1" or "side2"))
        {
            ShowStatus(
                "M2 Pro 安全模式只允许写入前进键或后退键。左键、右键、中键和滚轮仍保持只读。",
                InfoBarSeverity.Warning,
                "该按键不可写入");
            return;
        }
        if (writer.IsSideKeyWriteLocked)
        {
            ShowStatus(
                "M2 Pro 安全写入已锁定。请断开接收器并使用官方驱动恢复，再在“设置”中清除安全锁。",
                InfoBarSeverity.Error,
                "安全写入已锁定");
            return;
        }
        if (!writer.IsSideKeyWriteEnabled)
        {
            ShowStatus(
                "M2 Pro 按键写入默认停用。请先在“设置”中启用实验性安全侧键写入。",
                InfoBarSeverity.Warning,
                "安全写入未启用");
            return;
        }

        _preferences ??= App.ApplicationProfiles.GetPreferences(_device!.Model.Id);
        if (!M2ProSafeKeyPolicy.TryEncode(
                function,
                _preferences.Macros,
                out var target,
                out var error))
        {
            ShowStatus(error, InfoBarSeverity.Error, "功能不安全或不受支持");
            return;
        }
        if (!await ConfirmM2ProSideKeyWriteAsync(key.DisplayName, function, target))
            return;

        SetM2SafeWriteBusy(true);
        try
        {
            var journalPath = await writer.WriteSideKeyOnceAsync(key.KeyId, function);
            RefreshM2SafeWriteNotice(_device!);
            ShowStatus(
                $"{key.DisplayName} 已按安全模式写入。ACK 已通过，记录：" +
                $"{System.IO.Path.GetFileName(journalPath)}",
                InfoBarSeverity.Success,
                "安全写入完成");
        }
        catch (Exception ex)
        {
            RefreshM2SafeWriteNotice(_device!);
            ShowStatus(ex.Message, InfoBarSeverity.Error, "M2 Pro 安全写入失败");
        }
        finally
        {
            SetM2SafeWriteBusy(false);
        }
    }

    private void SetM2SafeWriteBusy(bool busy)
    {
        WriteDeviceButton.IsEnabled = !busy;
        ResetAllBindingsButton.IsEnabled = !busy;
        KeyList.IsEnabled = !busy;
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null) return;
        try
        {
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var keys = _state.Keys.Select(key => key.IsReadOnly
                    ? key
                    : key with { Function = DefaultBindingFunction(key) }).ToList();
                _state = _state with { Keys = keys };
                _preferences ??= App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                foreach (var key in keys.Where(key => !key.IsReadOnly))
                    _preferences.KeyBindings[key.KeyId] = key.Function;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                ShowStatus("可修改按键已恢复默认并保存到当前应用配置。", InfoBarSeverity.Success);
                return;
            }
            if (_device.Model.Id == DeviceModel.M2Pro.Id &&
                _device is IM2ProSideKeyWriter)
            {
                ShowStatus(
                    "M2 Pro 安全模式不支持一次性恢复全部按键。请选择侧键后逐个恢复。",
                    InfoBarSeverity.Warning,
                    "批量恢复已禁用");
                return;
            }
            foreach (var key in _state.Keys.Where(item => !item.IsReadOnly))
                await _device.SetKeyBindingAsync(key.KeyId, DefaultBindingFunction(key));
            ShowStatus("可修改按键已恢复默认。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "恢复默认失败");
        }
    }

    private async void ResetOne_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _state == null || sender is not Button { Tag: string id }) return;
        var key = _state.Keys.FirstOrDefault(item => item.KeyId == id);
        if (key == null) return;
        try
        {
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var function = DefaultBindingFunction(key);
                _state = _state with
                {
                    Keys = _state.Keys.Select(item => item.KeyId == id
                        ? item with { Function = function }
                        : item).ToList(),
                };
                _preferences ??= App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                _preferences.KeyBindings[id] = function;
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
                App.ApplicationProfiles.CaptureState(_device.Model.Id, _state);
                Render();
                ShowStatus($"{key.DisplayName} 已恢复默认并保存到当前应用配置。", InfoBarSeverity.Success);
                return;
            }
            if (_device.Model.Id == DeviceModel.M2Pro.Id &&
                _device is IM2ProSideKeyWriter safeWriter)
            {
                await WriteM2ProSideKeyAsync(
                    safeWriter,
                    key,
                    DefaultBindingFunction(key));
                return;
            }
            await _device.SetKeyBindingAsync(id, DefaultBindingFunction(key));
            ShowStatus($"{key.DisplayName} 已恢复默认。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "恢复默认失败");
        }
    }

    private void RecordMacro_Click(object sender, RoutedEventArgs e) =>
        (App.Main as MainWindow)?.NavigateTo("macro");

    private void FunctionBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private void CaptureKey_Click(object sender, RoutedEventArgs e)
    {
        _capturing = true;
        CaptureButton.Content = "请按组合键…";
        CapturedKeyText.Text = "等待输入";
        CancelCaptureButton.Visibility = Visibility.Visible;
        CaptureButton.Focus(FocusState.Programmatic);
    }

    private void CancelCapture_Click(object sender, RoutedEventArgs e)
    {
        _capturing = false;
        CaptureButton.Content = "录制按键";
        CancelCaptureButton.Visibility = Visibility.Collapsed;
        CapturedKeyText.Text = string.IsNullOrWhiteSpace(_capturedKeyboardFunction)
            ? "尚未录制"
            : _capturedKeyboardFunction;
    }

    private void CaptureButton_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (!_capturing) return;
        if (e.KeyStatus.WasKeyDown) return;
        if (IsModifier(e.Key))
        {
            CapturedKeyText.Text = BuildModifierPreview();
            e.Handled = true;
            return;
        }

        var parts = new List<string>();
        if (IsDown(VirtualKey.Control)) parts.Add("Ctrl");
        if (IsDown(VirtualKey.Shift)) parts.Add("Shift");
        if (IsDown(VirtualKey.Menu)) parts.Add("Alt");
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) parts.Add("Win");
        parts.Add(KeyName(e.Key));
        if (parts.Count > RongYuanBindingCodec.MaxComboKeys)
        {
            ShowStatus(
                $"设备最多支持 {RongYuanBindingCodec.MaxComboKeys} 个同时按下的按键。",
                InfoBarSeverity.Warning,
                "组合键过长");
            CapturedKeyText.Text = BuildModifierPreview();
            e.Handled = true;
            return;
        }

        _capturedKeyboardFunction = string.Join("+", parts);
        CapturedKeyText.Text = _capturedKeyboardFunction;
        CaptureButton.Content = "重新录制";
        CancelCaptureButton.Visibility = Visibility.Collapsed;
        _capturing = false;
        _typeIndex = 0;
        e.Handled = true;
    }

    private static bool IsModifier(VirtualKey key) =>
        key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows;

    private static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static string BuildModifierPreview()
    {
        var parts = PressedModifierTokens().ToList();
        return parts.Count == 0 ? "等待按键…" : $"{string.Join(" + ", parts)} + …";
    }

    private static IEnumerable<string> PressedModifierTokens()
    {
        if (IsDown(VirtualKey.LeftControl)) yield return "LCtrl";
        else if (IsDown(VirtualKey.RightControl)) yield return "RCtrl";
        else if (IsDown(VirtualKey.Control)) yield return "Ctrl";
        if (IsDown(VirtualKey.LeftShift)) yield return "LShift";
        else if (IsDown(VirtualKey.RightShift)) yield return "RShift";
        else if (IsDown(VirtualKey.Shift)) yield return "Shift";
        if (IsDown(VirtualKey.LeftMenu)) yield return "LAlt";
        else if (IsDown(VirtualKey.RightMenu)) yield return "RAlt";
        else if (IsDown(VirtualKey.Menu)) yield return "Alt";
        if (IsDown(VirtualKey.LeftWindows)) yield return "LWin";
        if (IsDown(VirtualKey.RightWindows)) yield return "RWin";
    }

    private static string DefaultBindingFunction(KeyBinding key) => key.KeyId switch
    {
        "left" => "左键",
        "right" => "右键",
        "middle" => "中键",
        "wheelup" => "滚轮向上",
        "wheeldown" => "滚轮向下",
        "side1" => "前进",
        "side2" => "后退",
        "dpi" => "循环切换",
        _ => key.DisplayName,
    };

    private static string KeyName(VirtualKey key) => key switch
    {
        VirtualKey.LeftControl => "LCtrl",
        VirtualKey.RightControl => "RCtrl",
        VirtualKey.Control => "Ctrl",
        VirtualKey.LeftShift => "LShift",
        VirtualKey.RightShift => "RShift",
        VirtualKey.Shift => "Shift",
        VirtualKey.LeftMenu => "LAlt",
        VirtualKey.RightMenu => "RAlt",
        VirtualKey.Menu => "Alt",
        VirtualKey.LeftWindows => "LWin",
        VirtualKey.RightWindows => "RWin",
        >= VirtualKey.A and <= VirtualKey.Z => key.ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((int)key - (int)VirtualKey.Number0).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F24 => key.ToString(),
        VirtualKey.Space => "Space",
        VirtualKey.Enter => "Enter",
        VirtualKey.Tab => "Tab",
        VirtualKey.Back => "Backspace",
        VirtualKey.Delete => "Delete",
        VirtualKey.Home => "Home",
        VirtualKey.End => "End",
        VirtualKey.PageUp => "PageUp",
        VirtualKey.PageDown => "PageDown",
        VirtualKey.Left => "ArrowLeft",
        VirtualKey.Right => "ArrowRight",
        VirtualKey.Up => "ArrowUp",
        VirtualKey.Down => "ArrowDown",
        VirtualKey.CapitalLock => "CapsLock",
        VirtualKey.NumberKeyLock => "NumLock",
        VirtualKey.Print => "PrintScreen",
        VirtualKey.Scroll => "ScrollLock",
        VirtualKey.Pause => "Pause",
        VirtualKey.Insert => "Insert",
        VirtualKey.Application => "Menu",
        VirtualKey.NumberPad0 => "NumPad0",
        VirtualKey.NumberPad1 => "NumPad1",
        VirtualKey.NumberPad2 => "NumPad2",
        VirtualKey.NumberPad3 => "NumPad3",
        VirtualKey.NumberPad4 => "NumPad4",
        VirtualKey.NumberPad5 => "NumPad5",
        VirtualKey.NumberPad6 => "NumPad6",
        VirtualKey.NumberPad7 => "NumPad7",
        VirtualKey.NumberPad8 => "NumPad8",
        VirtualKey.NumberPad9 => "NumPad9",
        VirtualKey.Multiply => "Multiply",
        VirtualKey.Add => "Add",
        VirtualKey.Subtract => "Subtract",
        VirtualKey.Decimal => "Decimal",
        VirtualKey.Divide => "Divide",
        _ => (int)key switch
        {
            0xBD => "-",
            0xBB => "=",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0xBA => ";",
            0xDE => "'",
            0xDB => "[",
            0xDD => "]",
            0xDC => "\\",
            0xC0 => "`",
            _ => key.ToString(),
        },
    };

    private void SaveKeyboardPreferences()
    {
        if (!_isKeyboard || _device == null || _preferences == null) return;
        _preferences.Keyboard.PendingEdits = _pendingKeyboardEdits
            .Select(pair => new PendingKeyboardEditPreference
            {
                KeyId = pair.Key.KeyId,
                Layer = pair.Key.Layer,
                FnLayer = pair.Key.FnLayer,
                Function = pair.Value,
                System = _state?.Keyboard.System ?? "win",
            })
            .ToList();
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, _preferences);
    }

    private string? GetKeyboardBinding(string keyId)
    {
        if (GetPendingBinding(keyId) is { } preview)
            return preview;
        var bindings = _workspaceIndex == 1 ? _state?.FnKeys : _state?.Keys;
        var deviceBinding = bindings?.FirstOrDefault(key => key.KeyId == keyId)?.Function;
        if (!string.IsNullOrWhiteSpace(deviceBinding)) return deviceBinding;
        return null;
    }

    private PendingKeyboardKey CurrentPendingKey(string keyId) =>
        new(
            keyId,
            Math.Clamp(LayerBox.SelectedIndex, 0, 3),
            _workspaceIndex == 1);

    private string? GetPendingBinding(string keyId) =>
        _pendingKeyboardEdits.TryGetValue(CurrentPendingKey(keyId), out var function)
            ? function
            : null;

    private void SetPendingBinding(string keyId, string function) =>
        _pendingKeyboardEdits[CurrentPendingKey(keyId)] = function;

    private string PendingDefaultFunction(string keyId)
    {
        if (_workspaceIndex == 1) return "无功能";
        return Ry5088KeyCodec.TryGetKey(keyId, out var definition)
            ? definition.DefaultFunction
            : "无功能";
    }

    private void UpdatePendingWriteUi()
    {
        if (WriteToKeyboardText == null || WriteToKeyboardButton == null) return;
        var count = _pendingKeyboardEdits.Count;
        var action = _device != null && App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id)
            ? "保存到配置"
            : "写入到键盘";
        WriteToKeyboardText.Text = count == 0 ? action : $"{action} ({count})";
        WriteToKeyboardButton.IsEnabled = count > 0;
    }

    private void LoadSelectedBindingIntoEditor(string? keyId)
    {
        if (keyId == null) return;
        var binding = GetKeyboardBinding(keyId) ?? "无功能";
        _comboTokens.Clear();
        _selectedMacroId = null;

        if (binding.StartsWith(Ry5088KeyCodec.MacroPrefix, StringComparison.Ordinal) &&
            int.TryParse(binding[Ry5088KeyCodec.MacroPrefix.Length..], out var macroSlot))
        {
            _selectedMacroId = _macros.FirstOrDefault(macro => macro.Slot == macroSlot)?.Id;
        }
        else
        {
            var parts = binding.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 1 && parts.All(part => Ry5088KeyCodec.TryGetHidCode(part, out _)))
            {
                foreach (var part in parts) _comboTokens.Add(part);
            }
            else if (Ry5088KeyCodec.TryGetHidCode(binding, out _))
            {
                _comboTokens.Add(binding);
            }
        }

        RefreshMacroList();
        CapturedComboText.Text = Ry5088KeyCodec.DisplayToken(binding);
        UpdateSelectedKeyLabel();
    }

    private static bool IsDefaultTopRightBinding(string keyId, string? binding) =>
        DefaultTopRightBindings.TryGetValue(keyId, out var defaultBinding)
        && string.Equals(binding, defaultBinding, StringComparison.Ordinal);

    private void ShowStatus(string message, InfoBarSeverity severity, string title = "按键设置")
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }

    private static void LogKeyboardRead(string message)
    {
        try
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vkdriver-ui.log");
            System.IO.File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch { }
    }
}

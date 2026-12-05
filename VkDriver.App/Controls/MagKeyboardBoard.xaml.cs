using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace VkDriver.App.Controls;

public enum MagKeyboardVisualMode
{
    Assignment,
    FnLayer,
    Magnetic,
    Axis,
    Lighting,
    LightingEditor,
}

public sealed partial class MagKeyboardBoard : UserControl
{
    private sealed record KeySpec(string Id, string Main, string Secondary, double Units);
    private sealed record TravelReadout(
        double Press,
        double RtPress,
        double RtRelease,
        bool RtEnabled);

    private static readonly KeySpec[][] Layout =
    [
        [
            Key("k0", "Esc", "", 1), Key("k1", "F1", "", 1), Key("k2", "F2", "", 1),
            Key("k3", "F3", "", 1), Key("k4", "F4", "", 1), Key("k5", "F5", "", 1),
            Key("k6", "F6", "", 1), Key("k7", "F7", "", 1), Key("k8", "F8", "", 1),
            Key("k9", "F9", "", 1), Key("k10", "F10", "", 1), Key("k11", "F11", "", 1),
            Key("k12", "F12", "", 1), Key("ins", "Ins", "按键", 1.25), Key("knob", "旋钮", "三向", 1.75),
        ],
        [
            Key("k14", "`", "~", 1), Key("k15", "1", "!", 1), Key("k16", "2", "@", 1),
            Key("k17", "3", "#", 1), Key("k18", "4", "$", 1), Key("k19", "5", "%", 1),
            Key("k20", "6", "^", 1), Key("k21", "7", "&", 1), Key("k22", "8", "*", 1),
            Key("k23", "9", "(", 1), Key("k24", "0", ")", 1), Key("k25", "-", "_", 1),
            Key("k26", "=", "+", 1), Key("k27", "Backspace", "", 2), Key("k28", "Del", "", 1),
        ],
        [
            Key("k29", "Tab", "", 1.5), Key("k30", "Q", "", 1), Key("k31", "W", "", 1),
            Key("k32", "E", "", 1), Key("k33", "R", "", 1), Key("k34", "T", "", 1),
            Key("k35", "Y", "", 1), Key("k36", "U", "", 1), Key("k37", "I", "", 1),
            Key("k38", "O", "", 1), Key("k39", "P", "", 1), Key("k40", "[", "{", 1),
            Key("k41", "]", "}", 1), Key("k42", "\\", "|", 1.5), Key("k43", "PgUp", "", 1),
        ],
        [
            Key("k44", "Caps", "", 1.75), Key("k45", "A", "", 1), Key("k46", "S", "", 1),
            Key("k47", "D", "", 1), Key("k48", "F", "", 1), Key("k49", "G", "", 1),
            Key("k50", "H", "", 1), Key("k51", "J", "", 1), Key("k52", "K", "", 1),
            Key("k53", "L", "", 1), Key("k54", ";", ":", 1), Key("k55", "'", "\"", 1),
            Key("k56", "Enter", "", 2.25), Key("k57", "PgDn", "", 1),
        ],
        [
            Key("k58", "LShift", "", 2.25), Key("k59", "Z", "", 1), Key("k60", "X", "", 1),
            Key("k61", "C", "", 1), Key("k62", "V", "", 1), Key("k63", "B", "", 1),
            Key("k64", "N", "", 1), Key("k65", "M", "", 1), Key("k66", ",", "<", 1),
            Key("k67", ".", ">", 1), Key("k68", "/", "?", 1), Key("k69", "RShift", "", 1.75),
            Key("k70", "↑", "", 1), Key("spacer-up", "", "", 0.75),
        ],
        [
            Key("k71", "LCtrl", "", 1.25), Key("k72", "Win", "", 1),
            Key("k73", "LAlt", "", 1.25), Key("k74", "Space", "", 7),
            Key("k76", "Fn", "", 1), Key("k78", "RCtrl", "", 1.25),
            Key("k79", "←", "", 1), Key("k80", "↓", "", 1), Key("k81", "→", "", 1),
        ],
    ];

    private static readonly Color Accent = ColorHelper.FromArgb(0xFF, 0x00, 0xA4, 0xEF);
    private static readonly Color[] AxisColors =
    [
        ColorHelper.FromArgb(0xFF, 0xF2, 0xD1, 0x2D),
        ColorHelper.FromArgb(0xFF, 0x76, 0xC9, 0x44),
        ColorHelper.FromArgb(0xFF, 0x32, 0xD6, 0xCF),
        ColorHelper.FromArgb(0xFF, 0xAC, 0x72, 0xEA),
        ColorHelper.FromArgb(0xFF, 0xF0, 0x5A, 0x38),
        ColorHelper.FromArgb(0xFF, 0x3E, 0x9C, 0xEB),
    ];

    private readonly Dictionary<string, Button> _keyViews = [];
    private readonly Dictionary<string, TextBlock> _keyLabels = [];
    private readonly Dictionary<string, TextBlock> _secondaryLabels = [];
    private readonly Dictionary<string, string> _keyNames = [];
    private readonly Dictionary<string, TravelReadout> _travelReadouts = [];
    private readonly Dictionary<string, (TextBlock Press, TextBlock RtPress, TextBlock RtRelease)> _travelReadoutLabels = [];
    private readonly HashSet<string> _knobZoneIds = ["knob-counterclockwise", "knob-press", "knob-clockwise"];
    private readonly HashSet<string> _selected = [];
    private readonly HashSet<string> _changed = [];
    private readonly Dictionary<string, double> _travel = [];
    private readonly Dictionary<string, int> _axis = [];
    private readonly Dictionary<string, Color> _lighting = [];
    private readonly HashSet<string> _fnActiveKeys = [];
    private readonly HashSet<string> _fnLockedKeys = [];
    private MagKeyboardVisualMode _visualMode = MagKeyboardVisualMode.Assignment;
    private bool _isMultiSelect;
    private bool _bulkUpdating;
    private bool _showTravelReadouts;
    private string? _pressedKeyId;
    private Func<string, bool>? _selectionFilter;

    public MagKeyboardBoard()
    {
        InitializeComponent();
        BuildKeys();
    }

    public event EventHandler<string>? KeyClicked;

    public string? SelectedKeyId => _selected.FirstOrDefault();

    public IReadOnlyCollection<string> SelectedKeys => _selected;

    public IReadOnlyCollection<string> KeyIds => _keyViews.Keys;

    public IReadOnlyDictionary<string, Color> LightingColors =>
        new Dictionary<string, Color>(_lighting, StringComparer.Ordinal);

    public string GetKeyDisplayName(string? keyId)
    {
        if (string.IsNullOrWhiteSpace(keyId)) return "未选择";
        if (keyId == "ins") return "Ins 键";
        if (keyId == "knob-counterclockwise") return "旋钮 · 逆时针";
        if (keyId == "knob-press") return "旋钮 · 按下";
        if (keyId == "knob-clockwise") return "旋钮 · 顺时针";
        return _keyNames.TryGetValue(keyId, out var name) ? name : keyId.ToUpperInvariant();
    }

    public bool TryGetKeyCell(string keyId, out int row, out int column, out int rowLength)
    {
        for (row = 0; row < Layout.Length; row++)
        {
            var keys = Layout[row]
                .Where(spec => !spec.Id.StartsWith("spacer", StringComparison.Ordinal) &&
                               spec.Id != "knob")
                .ToArray();
            rowLength = keys.Length;
            for (column = 0; column < keys.Length; column++)
            {
                if (keys[column].Id == keyId) return true;
            }
        }
        row = -1;
        column = -1;
        rowLength = 0;
        return false;
    }

    public void SetKeyToolTip(string keyId, string text)
    {
        if (_keyViews.TryGetValue(keyId, out var button))
            ToolTipService.SetToolTip(button, text);
    }

    public bool IsMultiSelect
    {
        get => _isMultiSelect;
        set
        {
            _isMultiSelect = value;
            SelectionHint.Text = value ? "单击键帽可多选" : "单击键帽进行选择";
        }
    }

    public Func<string, bool>? SelectionFilter
    {
        get => _selectionFilter;
        set
        {
            _selectionFilter = value;
            if (_selectionFilter != null)
                foreach (var id in _selected.Where(id => !_selectionFilter(id)).ToList())
                    _selected.Remove(id);
            RequestVisualUpdate();
        }
    }

    public bool ShowTravelReadouts
    {
        get => _showTravelReadouts;
        set
        {
            _showTravelReadouts = value;
            RequestVisualUpdate();
        }
    }

    public MagKeyboardVisualMode VisualMode
    {
        get => _visualMode;
        set
        {
            _visualMode = value;
            RequestVisualUpdate();
        }
    }

    public void BeginUpdate() => _bulkUpdating = true;

    public void EndUpdate()
    {
        _bulkUpdating = false;
        ApplyVisuals();
    }

    public void SetSelection(string? keyId)
    {
        _selected.Clear();
        if (keyId != null && _keyViews.ContainsKey(keyId) && IsSelectable(keyId))
            _selected.Add(keyId);
        RequestVisualUpdate();
    }

    public void SetSelection(IEnumerable<string> keyIds)
    {
        _selected.Clear();
        foreach (var id in keyIds.Where(id => _keyViews.ContainsKey(id) && IsSelectable(id)))
            _selected.Add(id);
        RequestVisualUpdate();
    }

    public void SelectAll()
    {
        _selected.Clear();
        foreach (var id in _keyViews.Keys.Where(IsSelectable)) _selected.Add(id);
        RequestVisualUpdate();
    }

    public void ClearSelection()
    {
        _selected.Clear();
        RequestVisualUpdate();
    }

    public void MarkChanged(string keyId, bool changed = true)
    {
        if (changed) _changed.Add(keyId); else _changed.Remove(keyId);
        RequestVisualUpdate();
    }

    public void SetChangedKeys(IEnumerable<string> keyIds)
    {
        _changed.Clear();
        foreach (var keyId in keyIds.Where(_keyViews.ContainsKey)) _changed.Add(keyId);
        RequestVisualUpdate();
    }

    public void ClearChanged()
    {
        _changed.Clear();
        RequestVisualUpdate();
    }

    public void SetTravel(string keyId, double millimeters)
    {
        _travel[keyId] = Math.Clamp(millimeters, 0.1, 4.0);
        RequestVisualUpdate();
    }

    public void SetAxisPreset(string keyId, int preset)
    {
        _axis[keyId] = Math.Clamp(preset, 0, AxisColors.Length - 1);
        RequestVisualUpdate();
    }

    public void SetAxisPreset(IEnumerable<string> keyIds, int preset)
    {
        foreach (var keyId in keyIds) _axis[keyId] = Math.Clamp(preset, 0, AxisColors.Length - 1);
        RequestVisualUpdate();
    }

    public void SetLighting(string keyId, Color color)
    {
        _lighting[keyId] = color;
        RequestVisualUpdate();
    }

    public void SetLighting(IEnumerable<string> keyIds, Color color)
    {
        foreach (var keyId in keyIds) _lighting[keyId] = color;
        RequestVisualUpdate();
    }

    public void ClearLighting()
    {
        _lighting.Clear();
        RequestVisualUpdate();
    }

    public void SetLightingColors(IReadOnlyDictionary<string, Color> colors)
    {
        _lighting.Clear();
        foreach (var (keyId, color) in colors)
            if (_keyViews.ContainsKey(keyId))
                _lighting[keyId] = color;
        RequestVisualUpdate();
    }

    public void SetPressedKey(string? keyId)
    {
        if (string.Equals(_pressedKeyId, keyId, StringComparison.Ordinal)) return;
        _pressedKeyId = keyId;
        RequestVisualUpdate();
    }

    public void SetFnLayerStates(IEnumerable<string> activeKeys, IEnumerable<string> lockedKeys)
    {
        _fnActiveKeys.Clear();
        foreach (var keyId in activeKeys) _fnActiveKeys.Add(keyId);
        _fnLockedKeys.Clear();
        foreach (var keyId in lockedKeys) _fnLockedKeys.Add(keyId);
        RequestVisualUpdate();
    }

    public void SetTravelReadout(
        string keyId,
        double press,
        double rtPress,
        double rtRelease,
        bool rtEnabled)
    {
        _travelReadouts[keyId] = new TravelReadout(press, rtPress, rtRelease, rtEnabled);
        if (_travelReadoutLabels.TryGetValue(keyId, out var labels))
        {
            labels.Press.Text = $"{press:0.0}";
            labels.RtPress.Text = $"{rtPress:0.00}";
            labels.RtRelease.Text = $"{rtRelease:0.00}";
        }
        RequestVisualUpdate();
    }

    public void ClearTravelReadouts()
    {
        _travelReadouts.Clear();
        RequestVisualUpdate();
    }

    private static KeySpec Key(string id, string main, string secondary, double units) =>
        new(id, main, secondary, units);

    private void BuildKeys()
    {
        RowsPanel.Children.Clear();
        foreach (var row in Layout)
        {
            var rowColumns = row.Sum(key => Math.Max(1, (int)Math.Round(key.Units * 4)));
            var rowGrid = new Grid { Height = 36 };
            for (var column = 0; column < rowColumns; column++)
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var columnIndex = 0;
            foreach (var key in row)
            {
                var columnSpan = Math.Max(1, (int)Math.Round(key.Units * 4));
                if (key.Id.StartsWith("spacer", StringComparison.Ordinal))
                {
                    columnIndex += columnSpan;
                    continue;
                }
                if (key.Id == "knob")
                {
                    var knob = CreateKnobControl();
                    Grid.SetColumn(knob, columnIndex);
                    Grid.SetColumnSpan(knob, columnSpan);
                    rowGrid.Children.Add(knob);
                    columnIndex += columnSpan;
                    _keyNames["knob-counterclockwise"] = "旋钮 · 逆时针";
                    _keyNames["knob-press"] = "旋钮 · 按下";
                    _keyNames["knob-clockwise"] = "旋钮 · 顺时针";
                    continue;
                }

                var button = new Button
                {
                    Margin = new Thickness(2),
                    Style = (Style)Resources["KeyboardKeyButton"],
                    Tag = key,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                };
                var content = new Grid();
                var label = new TextBlock
                {
                    Text = key.Main,
                    FontSize = key.Main.Length > 5 ? 8.75 : 9.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                content.Children.Add(label);
                if (!string.IsNullOrWhiteSpace(key.Secondary))
                {
                    var secondary = new TextBlock
                    {
                        Text = key.Secondary,
                        FontSize = 7.5,
                        Foreground = ThemeBrush("TextFillColorTertiaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    content.Children.Add(secondary);
                    _secondaryLabels[key.Id] = secondary;
                }
                var pressReadout = CreateReadoutLabel(HorizontalAlignment.Right, VerticalAlignment.Top);
                var rtPressReadout = CreateReadoutLabel(HorizontalAlignment.Left, VerticalAlignment.Bottom);
                var rtReleaseReadout = CreateReadoutLabel(HorizontalAlignment.Right, VerticalAlignment.Bottom);
                content.Children.Add(pressReadout);
                content.Children.Add(rtPressReadout);
                content.Children.Add(rtReleaseReadout);
                _travelReadoutLabels[key.Id] = (pressReadout, rtPressReadout, rtReleaseReadout);
                button.Content = content;
                button.Click += Key_Click;
                Grid.SetColumn(button, columnIndex);
                Grid.SetColumnSpan(button, columnSpan);
                rowGrid.Children.Add(button);
                columnIndex += columnSpan;
                _keyViews[key.Id] = button;
                _keyLabels[key.Id] = label;
                _keyNames[key.Id] = key.Main;
            }
            RowsPanel.Children.Add(rowGrid);
        }
        ApplyVisuals();
    }

    private Grid CreateKnobControl()
    {
        var host = new Grid
        {
            Margin = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var circle = new Grid
        {
            Width = 32,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        circle.Children.Add(new Ellipse
        {
            Fill = ThemeBrush("ControlFillColorSecondaryBrush"),
            Stroke = ThemeBrush("ControlStrokeColorDefaultBrush"),
            StrokeThickness = 1,
        });

        var zones = new Grid();
        zones.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        zones.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        zones.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddKnobZone(zones, 0, "knob-counterclockwise", "↶", "逆时针旋转");
        AddKnobZone(zones, 1, "knob-press", "●", "按下旋钮");
        AddKnobZone(zones, 2, "knob-clockwise", "↷", "顺时针旋转");
        circle.Children.Add(zones);
        host.Children.Add(circle);
        return host;
    }

    private void AddKnobZone(Grid host, int column, string id, string icon, string tooltip)
    {
        var key = new KeySpec(id, icon, "", 1);
        var button = new Button
        {
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            Style = (Style)Resources["KeyboardKeyButton"],
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Tag = key,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = new TextBlock
            {
                Text = icon,
                FontSize = column == 1 ? 8 : 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ToolTipService.SetToolTip(button, tooltip);
        button.Click += Key_Click;
        Grid.SetColumn(button, column);
        host.Children.Add(button);
        _keyViews[id] = button;
        _keyLabels[id] = (TextBlock)button.Content;
    }

    private void Key_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: KeySpec key }) return;
        if (!IsSelectable(key.Id)) return;
        if (IsMultiSelect)
        {
            if (!_selected.Add(key.Id)) _selected.Remove(key.Id);
        }
        else
        {
            _selected.Clear();
            _selected.Add(key.Id);
        }
        ApplyVisuals();
        KeyClicked?.Invoke(this, key.Id);
    }

    private bool IsSelectable(string keyId) =>
        _selectionFilter?.Invoke(keyId) ?? true;

    private void RequestVisualUpdate()
    {
        if (!_bulkUpdating) ApplyVisuals();
    }

    private void ApplyVisuals()
    {
        foreach (var (id, button) in _keyViews)
        {
            if (_knobZoneIds.Contains(id))
            {
                var zoneSelected = _selected.Contains(id);
                var zoneChanged = _changed.Contains(id);
                button.Background = zoneSelected
                    ? new SolidColorBrush(ColorHelper.FromArgb(0x90, 0x00, 0xA4, 0xEF))
                    : zoneChanged
                        ? new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x1B, 0x62, 0x92))
                    : new SolidColorBrush(Colors.Transparent);
                button.BorderBrush = zoneChanged
                    ? new SolidColorBrush(Accent)
                    : new SolidColorBrush(Colors.Transparent);
                button.BorderThickness = new Thickness(zoneChanged ? 1 : 0);
                if (_keyLabels.TryGetValue(id, out var zoneLabel))
                {
                    zoneLabel.Foreground = zoneSelected || zoneChanged
                        ? new SolidColorBrush(Colors.White)
                        : ThemeBrush("TextFillColorPrimaryBrush");
                }
                continue;
            }

            var index = int.TryParse(id.TrimStart('k'), out var parsed) ? parsed : _keyViews.Count;
            Brush fill = ThemeBrush("ControlFillColorDefaultBrush");
            Brush stroke = ThemeBrush("ControlStrokeColorDefaultBrush");
            Brush foreground = ThemeBrush("TextFillColorPrimaryBrush");
            var changed = _changed.Contains(id);

            switch (_visualMode)
            {
                case MagKeyboardVisualMode.FnLayer:
                    if (_fnLockedKeys.Contains(id))
                    {
                        fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xE2, 0x72, 0x7A));
                        stroke = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xF0, 0x9A, 0xA1));
                        foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x28, 0x0B, 0x0E));
                    }
                    else if (_fnActiveKeys.Contains(id))
                    {
                        fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xA8, 0xE2, 0xED));
                        stroke = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x68, 0xC8, 0xDA));
                        foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x0A, 0x28, 0x30));
                    }
                    else
                    {
                        fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xF3, 0xF4, 0xF6));
                        stroke = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0xC9, 0xCE, 0xD6));
                        foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x18, 0x1D, 0x25));
                    }
                    break;
                case MagKeyboardVisualMode.Magnetic:
                    var travel = _travel.TryGetValue(id, out var value) ? value : 1.3 + index % 8 * 0.22;
                    var travelColor = TravelColor(travel);
                    fill = new SolidColorBrush(travelColor);
                    stroke = new SolidColorBrush(Lighten(travelColor, 0.18));
                    break;
                case MagKeyboardVisualMode.Axis:
                    var axis = _axis.TryGetValue(id, out var preset) ? preset : 0;
                    var axisColor = AxisColors[axis];
                    fill = new SolidColorBrush(axisColor);
                    stroke = new SolidColorBrush(Lighten(axisColor, 0.18));
                    foreground = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x08, 0x11, 0x18));
                    break;
                case MagKeyboardVisualMode.Lighting:
                case MagKeyboardVisualMode.LightingEditor:
                    var color = _lighting.TryGetValue(id, out var custom)
                        ? custom
                        : HsvToRgb(index * 29 % 360, 0.72, 0.88);
                    fill = new SolidColorBrush(ColorHelper.FromArgb(
                        0xFF,
                        (byte)Math.Clamp(color.R / 5, 10, 255),
                        (byte)Math.Clamp(color.G / 5, 10, 255),
                        (byte)Math.Clamp(color.B / 5, 10, 255)));
                    stroke = new SolidColorBrush(color);
                    break;
                default:
                    if (changed)
                    {
                        fill = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x1B, 0x62, 0x92));
                        stroke = new SolidColorBrush(Colors.Transparent);
                        foreground = new SolidColorBrush(Colors.White);
                    }
                    break;
            }

            if (_selected.Contains(id))
            {
                stroke = new SolidColorBrush(Accent);
                if (_visualMode == MagKeyboardVisualMode.Assignment && !changed)
                    fill = ThemeBrush("ControlFillColorSecondaryBrush");
            }
            if (_pressedKeyId == id)
            {
                fill = new SolidColorBrush(Accent);
                stroke = new SolidColorBrush(Accent);
                foreground = new SolidColorBrush(Colors.White);
            }

            button.Background = fill;
            button.BorderBrush = stroke;
            button.BorderThickness = new Thickness(_selected.Contains(id) ? 2 : 1);
            if (_keyLabels.TryGetValue(id, out var label)) label.Foreground = foreground;
            if (_travelReadoutLabels.TryGetValue(id, out var readoutLabels))
            {
                var showReadout = _showTravelReadouts && _travelReadouts.ContainsKey(id);
                readoutLabels.Press.Visibility = showReadout ? Visibility.Visible : Visibility.Collapsed;
                var rtEnabled = showReadout && _travelReadouts[id].RtEnabled;
                readoutLabels.RtPress.Visibility = rtEnabled
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                readoutLabels.RtRelease.Visibility = rtEnabled
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                readoutLabels.Press.Foreground = foreground;
                readoutLabels.RtPress.Foreground = foreground;
                readoutLabels.RtRelease.Foreground = foreground;
            }
        }
    }

    private static TextBlock CreateReadoutLabel(HorizontalAlignment horizontal, VerticalAlignment vertical) =>
        new()
        {
            FontSize = 6.5,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = horizontal,
            VerticalAlignment = vertical,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Opacity = vertical == VerticalAlignment.Bottom ? 0.72 : 0.88,
        };

    private static Color TravelColor(double mm)
    {
        if (mm <= 1.2) return ColorHelper.FromArgb(0xFF, 0x1F, 0x6A, 0x52);
        if (mm <= 1.8) return ColorHelper.FromArgb(0xFF, 0x2B, 0x77, 0x72);
        if (mm <= 2.4) return ColorHelper.FromArgb(0xFF, 0x4F, 0x66, 0x9C);
        if (mm <= 3.0) return ColorHelper.FromArgb(0xFF, 0x8D, 0x54, 0x8F);
        return ColorHelper.FromArgb(0xFF, 0xA8, 0x45, 0x4E);
    }

    private static Color Lighten(Color color, double amount) => ColorHelper.FromArgb(
        color.A,
        (byte)Math.Clamp(color.R + 255 * amount, 0, 255),
        (byte)Math.Clamp(color.G + 255 * amount, 0, 255),
        (byte)Math.Clamp(color.B + 255 * amount, 0, 255));

    private static Color HsvToRgb(int hue, double saturation, double value)
    {
        var h = hue / 60.0;
        var i = (int)h % 6;
        var f = h - (int)h;
        var p = value * (1 - saturation);
        var q = value * (1 - f * saturation);
        var t = value * (1 - (1 - f) * saturation);
        var (r, g, b) = i switch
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

    private static Brush ThemeBrush(string key) =>
        (Brush)Application.Current.Resources[key];
}

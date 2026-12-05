using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace VkDriver.App.Controls;

/// <summary>
/// Lightweight Win11-style segmented selector. Replaces the CommunityToolkit
/// Segmented control which does not render on WinAppSDK 1.6.
/// </summary>
public sealed partial class Segmented : UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable<string>), typeof(Segmented), new PropertyMetadata(null, OnItemsChanged));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(Segmented), new PropertyMetadata(-1, OnSelectedChanged));

    private readonly List<Border> _items = [];
    private bool _suppress;

    public Segmented() => InitializeComponent();

    public event EventHandler<int>? SelectionChanged;

    public IEnumerable<string>? ItemsSource
    {
        get => (IEnumerable<string>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public string? SelectedItem => ItemsSource?.ElementAtOrDefault(SelectedIndex);

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((Segmented)d).Rebuild();

    private static void OnSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((Segmented)d).UpdateVisual();

    private void Rebuild()
    {
        Panel.Children.Clear();
        _items.Clear();
        if (ItemsSource == null) return;
        foreach (var (label, i) in ItemsSource.Select((l, i) => (l, i)))
        {
            var b = new Border { Style = (Style)Application.Current.Resources["VkSegItem"], Tag = i };
            b.Child = new TextBlock
            {
                Text = label, FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            b.PointerPressed += (_, _) => { if (!_suppress) SelectedIndex = i; };
            Panel.Children.Add(b);
            _items.Add(b);
        }
        UpdateVisual();
    }

    private void UpdateVisual()
    {
        var on = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var off = (Brush)Application.Current.Resources["ControlFillColorTransparentBrush"];
        var onText = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
        var offText = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

        for (var i = 0; i < _items.Count; i++)
        {
            var selected = i == SelectedIndex;
            _items[i].Background = selected ? on : off;
            if (_items[i].Child is TextBlock t) t.Foreground = selected ? onText : offText;
        }

        if (!_suppress && SelectedIndex >= 0)
            SelectionChanged?.Invoke(this, SelectedIndex);
    }

    /// <summary>Set selection programmatically without raising SelectionChanged.</summary>
    public void SetSelected(int index)
    {
        _suppress = true;
        SelectedIndex = index;
        UpdateVisual();
        _suppress = false;
    }
}

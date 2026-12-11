using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuickNote.Views;

/// <summary>Which way the category should move; None keeps the current order.</summary>
public enum CategoryMove
{
    None,
    Up,
    Down,
}

/// <summary>
/// Marks one category: its colour, whether a divider opens a new section in
/// front of it, and its slot in the list.
///
/// The palette is built in code rather than declared in XAML so the swatches
/// can carry their own click handler and selection ring without a template per
/// colour; the window only reports what was picked, the view model writes it.
/// </summary>
public partial class CategoryStyleDialog : Window
{
    // Same family as the app accent colours, one row, no gradients.
    private static readonly string[] PaletteColors =
    [
        "#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00A9A5",
        "#007AFF", "#5856D6", "#AF52DE", "#FF2D55", "#8E8E93",
    ];

    private readonly List<Border> _swatches = [];
    private string _color;

    /// <summary>"#RRGGBB", or empty for no marking.</summary>
    public string SelectedColor => _color;

    public bool StartsSection => SectionBox.IsChecked == true;

    /// <summary>Tuck the category away: no chip, out of 全部, still searchable.</summary>
    public bool IsHidden => HiddenBox.IsChecked == true;

    public CategoryMove Move { get; private set; } = CategoryMove.None;

    public CategoryStyleDialog(string category, string color, bool startsSection, bool hidden,
        bool canMoveUp, bool canMoveDown)
    {
        InitializeComponent();

        Heading.Text = $"分类「{category}」";
        _color = color ?? "";
        SectionBox.IsChecked = startsSection;
        HiddenBox.IsChecked = hidden;
        UpButton.IsEnabled = canMoveUp;
        DownButton.IsEnabled = canMoveDown;

        BuildPalette();
    }

    private void BuildPalette()
    {
        foreach (var hex in PaletteColors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();

            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = brush,
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Margin = new Thickness(0, 0, 10, 10),
                Cursor = Cursors.Hand,
                ToolTip = hex,
                Tag = hex,
            };

            var picked = hex;
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                _color = picked;
                UpdateRings();
            };

            _swatches.Add(swatch);
            Palette.Children.Add(swatch);
        }

        UpdateRings();
    }

    private void UpdateRings()
    {
        var ring = (Brush)FindResource("TextPrimaryBrush");
        foreach (var swatch in _swatches)
        {
            var picked = string.Equals((string)swatch.Tag, _color, StringComparison.OrdinalIgnoreCase);
            swatch.BorderBrush = picked ? ring : Brushes.Transparent;
        }
    }

    private void ClearColor_Click(object sender, RoutedEventArgs e)
    {
        _color = "";
        UpdateRings();
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        Move = CategoryMove.Up;
        DialogResult = true;
    }

    private void Down_Click(object sender, RoutedEventArgs e)
    {
        Move = CategoryMove.Down;
        DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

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

/// <summary>Action chosen in <see cref="CategoryStyleDialog"/>.</summary>
public enum CategoryDialogAction
{
    SaveStyle,
    RenameOrMerge,
    DeleteUncategorize,
    DeleteWithScripts,
    ExportCategory,
}

/// <summary>
/// Manages one category: its colour, section divider, hidden flag, slot order,
/// rename/merge, per-category export, and deletion.
/// </summary>
public partial class CategoryStyleDialog : Window
{
    // Same family as the app accent colours, one row, no gradients.
    private static readonly string[] PaletteColors =
    [
        "#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00A9A5",
        "#007AFF", "#5856D6", "#AF52DE", "#FF2D55", "#8E8E93",
    ];

    private readonly string _category;
    private readonly HashSet<string> _otherCategories;
    private readonly List<Border> _swatches = [];
    private string _color;

    /// <summary>"#RRGGBB", or empty for no marking.</summary>
    public string SelectedColor => _color;

    public bool StartsSection => SectionBox.IsChecked == true;

    /// <summary>Tuck the category away: no chip, out of 全部, still searchable.</summary>
    public bool IsHidden => HiddenBox.IsChecked == true;

    public CategoryMove Move { get; private set; } = CategoryMove.None;

    public CategoryDialogAction Action { get; private set; } = CategoryDialogAction.SaveStyle;

    public string TargetCategoryName { get; private set; } = "";

    public CategoryStyleDialog(
        string category,
        string color,
        bool startsSection,
        bool hidden,
        bool canMoveUp,
        bool canMoveDown,
        IEnumerable<string>? otherCategories = null)
    {
        InitializeComponent();

        _category = category;
        _otherCategories = new HashSet<string>(
            (otherCategories ?? []).Where(c => !string.Equals(c, category, StringComparison.Ordinal) && c != "全部"),
            StringComparer.Ordinal);

        Heading.Text = $"分类「{category}」";
        _color = color ?? "";
        SectionBox.IsChecked = startsSection;
        HiddenBox.IsChecked = hidden;
        UpButton.IsEnabled = canMoveUp;
        DownButton.IsEnabled = canMoveDown;

        TargetCategoryBox.ItemsSource = _otherCategories.OrderBy(c => c, StringComparer.Ordinal).ToList();
        TargetCategoryBox.Text = category;

        BuildPalette();
        UpdateRenameHint();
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

    private void TargetCategoryBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateRenameHint();

    private void UpdateRenameHint()
    {
        var text = TargetCategoryBox.Text?.Trim() ?? "";
        var isMerge = _otherCategories.Contains(text);
        RenameMergeButton.Content = isMerge ? "合并" : "重命名";
        RenameMergeButton.IsEnabled = text.Length > 0 && text != "全部" && !string.Equals(text, _category, StringComparison.Ordinal);

        RenameHintText.Text = isMerge
            ? $"「{text}」已存在，点击「合并」将把「{_category}」下的所有话术移入「{text}」。"
            : "输入新名称即可重命名；选择或输入已有分类名，将把本分类话术合并过去。";
    }

    private void RenameOrMerge_Click(object sender, RoutedEventArgs e)
    {
        var target = TargetCategoryBox.Text?.Trim() ?? "";
        if (target.Length == 0 || target == "全部" || string.Equals(target, _category, StringComparison.Ordinal))
            return;

        if (_otherCategories.Contains(target))
        {
            var confirm = MessageBox.Show(
                this,
                $"确定把分类「{_category}」下的所有话术合并到「{target}」吗？\n合并后原分类「{_category}」将被移除。",
                "确认合并分类",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        TargetCategoryName = target;
        Action = CategoryDialogAction.RenameOrMerge;
        DialogResult = true;
    }

    private void ExportCategory_Click(object sender, RoutedEventArgs e)
    {
        Action = CategoryDialogAction.ExportCategory;
        DialogResult = true;
    }

    private void DeleteCategory_Click(object sender, RoutedEventArgs e)
    {
        var choice = MessageBox.Show(
            this,
            $"要如何删除分类「{_category}」？\n\n" +
            "「是」仅删除分类（话术保留，移入「未分类」）\n" +
            "「否」删除分类并删除该分类下的所有话术（会自动备份数据库）\n" +
            "「取消」不删除",
            "删除分类",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (choice == MessageBoxResult.Cancel)
            return;

        if (choice == MessageBoxResult.No)
        {
            var doubleCheck = MessageBox.Show(
                this,
                $"再次确认：即将删除分类「{_category}」以及里面的全部话术记录（图片文件会保留在 images/，数据库会先自动备份）。确定继续吗？",
                "确认删除分类及话术",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (doubleCheck != MessageBoxResult.Yes)
                return;

            Action = CategoryDialogAction.DeleteWithScripts;
        }
        else
        {
            Action = CategoryDialogAction.DeleteUncategorize;
        }

        DialogResult = true;
    }

    private void ClearColor_Click(object sender, RoutedEventArgs e)
    {
        _color = "";
        UpdateRings();
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        Move = CategoryMove.Up;
        Action = CategoryDialogAction.SaveStyle;
        DialogResult = true;
    }

    private void Down_Click(object sender, RoutedEventArgs e)
    {
        Move = CategoryMove.Down;
        Action = CategoryDialogAction.SaveStyle;
        DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Action = CategoryDialogAction.SaveStyle;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

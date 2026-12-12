using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickNote.Models;

namespace QuickNote.Controls;

/// <summary>
/// Wraps chips like a WrapPanel, but a chip marked <see cref="CategoryChip.StartsSection"/>
/// begins a new line, with a hairline drawn in the gap above that line.
///
/// The divider is horizontal because the sections are rows of tags: a vertical
/// mark between two chips would only separate two neighbours in the same line,
/// which is not what "this group ends here" means. The panel keeps the single
/// ListBox and its selection intact, which grouping the data into several
/// lists would not.
/// </summary>
public class SectionWrapPanel : Panel
{
    private static readonly Brush DefaultLine =
        Freeze(new SolidColorBrush(Color.FromRgb(0xAD, 0xAD, 0xB4)));

    // Y of every rule, filled during arrange and drawn afterwards.
    private readonly List<double> _rules = [];

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush),
        typeof(Brush),
        typeof(SectionWrapPanel),
        new FrameworkPropertyMetadata(DefaultLine, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush LineBrush
    {
        get => (Brush)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public static readonly DependencyProperty SectionGapProperty = DependencyProperty.Register(
        nameof(SectionGap),
        typeof(double),
        typeof(SectionWrapPanel),
        new FrameworkPropertyMetadata(9.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Empty space above a rule, in device independent pixels.</summary>
    public double SectionGap
    {
        get => (double)GetValue(SectionGapProperty);
        set => SetValue(SectionGapProperty, value);
    }

    private const double LineThickness = 1.5;

    protected override Size MeasureOverride(Size availableSize)
    {
        var limit = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : availableSize.Width;

        double x = 0, y = 0, lineHeight = 0, widest = 0;
        var first = true;

        foreach (UIElement child in InternalChildren)
        {
            if (StartsSection(child, first))
            {
                if (x > 0)
                {
                    y += lineHeight;
                    x = 0;
                    lineHeight = 0;
                }

                y += SectionGap;
            }

            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = child.DesiredSize;

            if (x > 0 && x + size.Width > limit)
            {
                y += lineHeight;
                x = 0;
                lineHeight = 0;
            }

            x += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
            widest = Math.Max(widest, x);
            first = false;
        }

        return new Size(widest, y + lineHeight);
    }

    // Mirrors MeasureOverride; keep the two loops in step.
    protected override Size ArrangeOverride(Size finalSize)
    {
        _rules.Clear();

        double x = 0, y = 0, lineHeight = 0;
        var first = true;

        foreach (UIElement child in InternalChildren)
        {
            if (StartsSection(child, first))
            {
                if (x > 0)
                {
                    y += lineHeight;
                    x = 0;
                    lineHeight = 0;
                }

                _rules.Add(y + SectionGap / 2);
                y += SectionGap;
            }

            if (x > 0 && x + child.DesiredSize.Width > finalSize.Width)
            {
                y += lineHeight;
                x = 0;
                lineHeight = 0;
            }

            child.Arrange(new Rect(x, y, child.DesiredSize.Width, child.DesiredSize.Height));

            x += child.DesiredSize.Width;
            lineHeight = Math.Max(lineHeight, child.DesiredSize.Height);
            first = false;
        }

        InvalidateVisual();
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (_rules.Count == 0)
            return;

        var pen = new Pen(LineBrush, LineThickness);
        pen.Freeze();

        foreach (var y in _rules)
            dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
    }

    private static bool StartsSection(UIElement child, bool first) =>
        !first && child is FrameworkElement { DataContext: CategoryChip { StartsSection: true } };

    // ─── Reacting to a mark that no binding touches ─────────────────────

    // The row break is decided from StartsSection, and the item template binds
    // nothing to it, so toggling the divider would otherwise leave the panel's
    // layout untouched: no new row, no rule, until something else forced a
    // re-measure. Subscribing keeps the layout honest instead of relying on a
    // side effect like the colour swatch appearing.
    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);

        if (visualRemoved is FrameworkElement removed)
        {
            removed.DataContextChanged -= Child_DataContextChanged;
            if (removed.DataContext is INotifyPropertyChanged oldItem)
                oldItem.PropertyChanged -= Item_PropertyChanged;
        }

        if (visualAdded is FrameworkElement added)
        {
            added.DataContextChanged += Child_DataContextChanged;
            if (added.DataContext is INotifyPropertyChanged item)
                item.PropertyChanged += Item_PropertyChanged;
        }
    }

    private void Child_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Containers get recycled, so follow the item they now show.
        if (e.OldValue is INotifyPropertyChanged oldItem)
            oldItem.PropertyChanged -= Item_PropertyChanged;
        if (e.NewValue is INotifyPropertyChanged newItem)
            newItem.PropertyChanged += Item_PropertyChanged;

        InvalidateMeasure();
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A null name means "everything changed".
        if (e.PropertyName is null or nameof(CategoryChip.StartsSection))
            InvalidateMeasure();
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}

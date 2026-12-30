using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QuickNote.Models;

namespace QuickNote.Controls;

/// <summary>
/// Wraps chips like a WrapPanel, but a chip with <see cref="StartsSectionProperty"/>
/// set to <c>true</c> begins a new line, with a hairline drawn in the gap above it.
///
/// Using an attached DependencyProperty with AffectsParentMeasure/AffectsParentArrange
/// guarantees WPF's layout system re-measures, re-arranges, and re-renders immediately
/// whenever <see cref="CategoryChip.StartsSection"/> changes.
/// </summary>
public class SectionWrapPanel : Panel
{
    private static readonly Brush DefaultLine =
        Freeze(new SolidColorBrush(Color.FromRgb(0xAD, 0xAD, 0xB4)));

    // Y of every rule, filled during arrange and drawn afterwards.
    private readonly List<double> _rules = [];

    public static readonly DependencyProperty StartsSectionProperty = DependencyProperty.RegisterAttached(
        "StartsSection",
        typeof(bool),
        typeof(SectionWrapPanel),
        new FrameworkPropertyMetadata(
            false,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure |
            FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static bool GetStartsSection(DependencyObject obj) => (bool)obj.GetValue(StartsSectionProperty);

    public static void SetStartsSection(DependencyObject obj, bool value) => obj.SetValue(StartsSectionProperty, value);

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
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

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
            if (ShouldStartSection(child, first))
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
            if (ShouldStartSection(child, first))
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

        var pen = new Pen(LineBrush ?? DefaultLine, LineThickness);
        pen.Freeze();

        var width = ActualWidth;
        if (width <= 0)
            return;

        foreach (var y in _rules)
            dc.DrawLine(pen, new Point(0, y), new Point(width, y));
    }

    private static bool ShouldStartSection(UIElement child, bool first)
    {
        if (first)
            return false;

        if (GetStartsSection(child))
            return true;

        return child is FrameworkElement { DataContext: CategoryChip { StartsSection: true } };
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}

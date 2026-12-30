using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using QuickNote.Models;

namespace QuickNote;

public partial class MainWindow
{
    // ─── Category drag: 450 ms hold, then move (Mouse.Capture) ──────────

    private const int CategoryArmMilliseconds = 450;

    private CategoryChip? _chipCandidate;
    private FrameworkElement? _pressedChip;

    private bool _chipDragging;

    private readonly DispatcherTimer _chipArmTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(CategoryArmMilliseconds),
    };

    private void CategoryChip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EndChipPress();

        if (sender is not ListBoxItem { DataContext: CategoryChip chip } || chip.Name == "全部")
            return;

        _chipCandidate = chip;
        _pressedChip = sender as FrameworkElement;

        _chipArmTimer.Stop();
        _chipArmTimer.Start();
    }

    private void CategoryChip_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_chipDragging)
        {
            FinishChipDrag(e.GetPosition(CategoryListHost));
            e.Handled = true;
            return;
        }

        EndChipPress();
    }

    private void FinishChipDrag(Point position)
    {
        var index = CategoryDropIndex(position);
        var chip = _chipCandidate;
        var moved = _chipDragging;

        EndChipPress();
        HideCategoryCaret();

        if (moved && chip != null)
            _viewModel.MoveCategory(chip, index);
    }

    private void ChipArmTimer_Tick(object? sender, EventArgs e)
    {
        _chipArmTimer.Stop();

        if (_chipCandidate == null || _pressedChip == null || Mouse.LeftButton != MouseButtonState.Pressed)
            return;

        _pressedChip.Cursor = Cursors.SizeAll;
        _pressedChip.Opacity = 0.55;

        _chipDragging = Mouse.Capture(_pressedChip, CaptureMode.Element);
        if (_chipDragging)
            ShowCategoryCaret(CategoryDropIndex(Mouse.GetPosition(CategoryListHost)));
    }

    private void EndChipPress()
    {
        _chipArmTimer.Stop();

        var wasDragging = _chipDragging;
        _chipDragging = false;

        if (wasDragging)
            Mouse.Capture(null);

        if (_pressedChip != null)
        {
            _pressedChip.Cursor = Cursors.Hand;
            _pressedChip.ClearValue(OpacityProperty);
        }

        _pressedChip = null;
        _chipCandidate = null;
    }

    private void CategoryChip_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_chipDragging || _chipCandidate == null)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishChipDrag(e.GetPosition(CategoryListHost));
            return;
        }

        ShowCategoryCaret(CategoryDropIndex(e.GetPosition(CategoryListHost)));
    }

    private void CategoryChip_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_chipDragging)
            return;

        EndChipPress();
        HideCategoryCaret();
    }

    private int CategoryDropIndex(Point position)
    {
        for (var i = 0; i < CategoryList.Items.Count; i++)
        {
            if (CategoryList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
                continue;

            var origin = item.TranslatePoint(new Point(0, 0), CategoryListHost);
            if (position.Y < origin.Y)
                return i;
            if (position.Y <= origin.Y + item.ActualHeight &&
                position.X < origin.X + item.ActualWidth / 2)
                return i;
        }

        return CategoryList.Items.Count;
    }

    private void ShowCategoryCaret(int index)
    {
        var count = CategoryList.Items.Count;
        if (count == 0 ||
            CategoryList.ItemContainerGenerator.ContainerFromIndex(Math.Min(index, count - 1)) is not ListBoxItem item)
        {
            HideCategoryCaret();
            return;
        }

        var origin = item.TranslatePoint(new Point(0, 0), CategoryListHost);
        var left = index >= count ? origin.X + item.ActualWidth - 1 : origin.X - 2;

        CategoryDropCaret.Height = Math.Max(8, item.ActualHeight - 6);
        Canvas.SetLeft(CategoryDropCaret, Math.Max(0, left));
        Canvas.SetTop(CategoryDropCaret, origin.Y + 3);
        CategoryDropCaret.Visibility = Visibility.Visible;
    }

    private void HideCategoryCaret() => CategoryDropCaret.Visibility = Visibility.Collapsed;

    // ─── Script row drag: instant via handle, or 500 ms hold on row ─────

    private const int ScriptDragArmMilliseconds = 500;

    private double _savedScrollOffset;
    private Point _dragStartPoint;
    private Script? _dragCandidate;
    private bool _scriptDragging;
    private bool _dragFromHandle;
    private bool _suppressScriptClick;
    private FrameworkElement? _pressedRow;

    private readonly DispatcherTimer _dragArmTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(ScriptDragArmMilliseconds),
    };

    private void ScriptDragHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.CanReorder || _viewModel.IsBatchMode)
            return;

        if (sender is not FrameworkElement handle || handle.DataContext is not Script script)
            return;

        // Walk up to the row border container.
        var row = FindAncestorBorderWithScript(handle);
        if (row == null)
            return;

        EndScriptPress();
        HideScriptPreview();

        _suppressScriptClick = true;
        _dragFromHandle = true;
        _dragCandidate = script;
        _pressedRow = row;
        _dragStartPoint = e.GetPosition(ScriptListHost);

        BeginScriptDrag();
        e.Handled = true;
    }

    private void ScriptRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_dragFromHandle)
            return;

        EndScriptPress();

        _suppressScriptClick = false;
        if (!_viewModel.CanReorder || _viewModel.IsBatchMode)
            return;

        _dragCandidate = (sender as FrameworkElement)?.DataContext as Script;
        _dragStartPoint = e.GetPosition(ScriptListHost);
        _pressedRow = sender as FrameworkElement;

        _dragArmTimer.Stop();
        if (_dragCandidate != null)
            _dragArmTimer.Start();
    }

    private void DragArmTimer_Tick(object? sender, EventArgs e)
    {
        _dragArmTimer.Stop();

        if (_dragCandidate == null || _pressedRow == null || !_viewModel.CanReorder ||
            _viewModel.IsBatchMode || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        BeginScriptDrag();
    }

    private void BeginScriptDrag()
    {
        if (_pressedRow == null || _dragCandidate == null)
            return;

        HideScriptPreview();
        _pressedRow.Cursor = Cursors.SizeAll;
        _pressedRow.Opacity = 0.5;

        _scriptDragging = Mouse.Capture(_pressedRow, CaptureMode.Element);
        if (_scriptDragging)
        {
            _suppressScriptClick = true;
            var (_, top) = ResolveDropTarget(Mouse.GetPosition(ScriptListHost));
            ShowDropIndicator(top);
        }
    }

    private void ScriptRow_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_scriptDragging || _dragCandidate == null)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishScriptDrag(e.GetPosition(ScriptListHost));
            return;
        }

        var scroll = GetScriptScrollViewer();
        if (scroll != null)
            AutoScrollDuringDrag(e.GetPosition(scroll), scroll);

        var (_, top) = ResolveDropTarget(e.GetPosition(ScriptListHost));
        ShowDropIndicator(top);
    }

    private void ScriptRow_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_scriptDragging)
        {
            FinishScriptDrag(e.GetPosition(ScriptListHost));
            e.Handled = true;
            return;
        }

        EndScriptPress();
    }

    private void ScriptRow_LostCapture(object sender, MouseEventArgs e)
    {
        if (!_scriptDragging)
            return;

        EndScriptPress();
        HideDropIndicator();
    }

    private void FinishScriptDrag(Point position)
    {
        var script = _dragCandidate;
        var wasDragging = _scriptDragging;
        var (insertBefore, _) = ResolveDropTarget(position);

        EndScriptPress();
        HideDropIndicator();

        if (!wasDragging || script == null)
            return;

        var sourceIndex = _viewModel.Scripts.IndexOf(script);
        if (sourceIndex < 0)
            return;

        var target = insertBefore > sourceIndex ? insertBefore - 1 : insertBefore;
        if (target != sourceIndex)
            _viewModel.ReorderScript(script, target);
    }

    private void EndScriptPress()
    {
        _dragArmTimer.Stop();

        var wasDragging = _scriptDragging;
        _scriptDragging = false;
        _dragFromHandle = false;

        if (wasDragging)
            Mouse.Capture(null);

        if (_pressedRow != null)
        {
            _pressedRow.Cursor = Cursors.Hand;
            _pressedRow.ClearValue(OpacityProperty);
        }

        _pressedRow = null;
        _dragCandidate = null;
    }

    /// <summary>
    /// Row index the insertion line should sit before, plus the y coordinate
    /// of that line in the list's own coordinates (works with virtualized rows).
    /// </summary>
    private (int Index, double Top) ResolveDropTarget(Point position)
    {
        var count = ScriptList.Items.Count;
        var lastVisibleIndex = -1;
        var lastBottom = 0d;

        for (var i = 0; i < count; i++)
        {
            if (ScriptList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;

            var top = container.TranslatePoint(new Point(0, 0), ScriptListHost).Y;
            var bottom = top + container.ActualHeight;
            lastVisibleIndex = i;
            lastBottom = bottom;

            if (position.Y < top + (bottom - top) / 2)
                return (i, top);
        }

        return (lastVisibleIndex >= 0 ? lastVisibleIndex + 1 : count, lastBottom);
    }

    private void ShowDropIndicator(double top)
    {
        DropIndicator.Width = Math.Max(0, ScriptListHost.ActualWidth - 24);
        Canvas.SetLeft(DropIndicator, 12);
        Canvas.SetTop(DropIndicator, Math.Max(0, Math.Min(top - 1, Math.Max(0, ScriptListHost.ActualHeight - 2))));
        DropIndicator.Visibility = Visibility.Visible;
    }

    private void HideDropIndicator() => DropIndicator.Visibility = Visibility.Collapsed;

    private static void AutoScrollDuringDrag(Point viewportPosition, ScrollViewer scroll)
    {
        const double edge = 28;
        const double step = 1;

        if (viewportPosition.Y < edge)
            scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset - step));
        else if (viewportPosition.Y > scroll.ViewportHeight - edge)
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + step);
    }

    private static Border? FindAncestorBorderWithScript(DependencyObject start)
    {
        var current = System.Windows.Media.VisualTreeHelper.GetParent(start);
        while (current != null)
        {
            if (current is Border b && b.DataContext is Script)
                return b;
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}

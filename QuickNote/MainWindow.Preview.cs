using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QuickNote.Converters;
using QuickNote.Models;
using QuickNote.Services;

namespace QuickNote;

public partial class MainWindow
{
    private const int PreviewDelayMs = 350;
    private const int MaxPreviewImages = 6;

    private readonly DispatcherTimer _previewTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(PreviewDelayMs),
    };

    private FrameworkElement? _previewTargetRow;
    private Script? _previewTargetScript;

    private void InitializePreview()
    {
        _previewTimer.Tick += PreviewTimer_Tick;
        Deactivated += (_, _) => HideScriptPreview();
    }

    private void ScriptRow_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_viewModel.IsEditing || _viewModel.IsClipboardOpen || _viewModel.IsImporting || _chipDragging || _scriptDragging)
            return;

        if (sender is not FrameworkElement row || row.DataContext is not Script script)
            return;

        _previewTargetRow = row;
        _previewTargetScript = script;
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private void ScriptRow_MouseLeave(object sender, MouseEventArgs e)
    {
        HideScriptPreview();
    }

    private void PreviewTimer_Tick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();

        if (_previewTargetRow == null || _previewTargetScript == null ||
            !IsVisible || !_previewTargetRow.IsMouseOver ||
            _viewModel.IsEditing || _viewModel.IsClipboardOpen || _viewModel.IsImporting ||
            _chipDragging || _scriptDragging)
        {
            return;
        }

        ShowScriptPreview(_previewTargetRow, _previewTargetScript);
    }

    private void ShowScriptPreview(FrameworkElement target, Script script)
    {
        var hasTitle = !string.IsNullOrWhiteSpace(script.Title);
        var hasCategory = !string.IsNullOrWhiteSpace(script.Category);
        var hasContent = !string.IsNullOrWhiteSpace(script.Content);
        var images = script.ImageFileNames;

        if (!hasTitle && !hasContent && images.Count == 0)
            return;

        PreviewTitleText.Text = script.Title;
        PreviewTitleText.Visibility = hasTitle ? Visibility.Visible : Visibility.Collapsed;

        PreviewCategoryText.Text = script.Category;
        PreviewCategoryBadge.Visibility = hasCategory ? Visibility.Visible : Visibility.Collapsed;

        var content = script.Content.Trim();
        PreviewContentText.Text = content.Length <= 600 ? content : content[..597] + "…";
        PreviewContentText.Visibility = hasContent ? Visibility.Visible : Visibility.Collapsed;

        PreviewImagesPanel.Children.Clear();
        if (images.Count > 0)
        {
            var shown = Math.Min(images.Count, MaxPreviewImages);
            for (var i = 0; i < shown; i++)
            {
                var fullPath = DatabaseService.GetImagePath(images[i]);
                var thumb = PathToImageSourceConverter.LoadThumbnail(fullPath, 260);

                var thumbBorder = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderBrush = (Brush)FindResource("BorderBrush"),
                    BorderThickness = new Thickness(1),
                    Background = (Brush)FindResource("BgMainBrush"),
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(2),
                    MaxWidth = shown == 1 ? 300 : 146,
                    MaxHeight = shown == 1 ? 220 : 112,
                };

                if (thumb != null)
                {
                    var img = new Image
                    {
                        Source = thumb,
                        Stretch = Stretch.Uniform,
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    thumbBorder.Child = img;
                }
                else
                {
                    thumbBorder.Child = new TextBlock
                    {
                        Text = File.Exists(fullPath) ? "无法预览" : "图片丢失",
                        FontSize = 11,
                        Foreground = (Brush)FindResource("TextHintBrush"),
                        Margin = new Thickness(8, 12, 8, 12),
                    };
                }

                PreviewImagesPanel.Children.Add(thumbBorder);
            }

            if (images.Count > MaxPreviewImages)
            {
                PreviewImagesPanel.Children.Add(new TextBlock
                {
                    Text = $"+{images.Count - MaxPreviewImages} 张图片",
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 6),
                });
            }

            PreviewImagesPanel.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewImagesPanel.Visibility = Visibility.Collapsed;
        }

        ScriptPreviewPopup.PlacementTarget = target;
        ScriptPreviewPopup.IsOpen = true;
    }

    private void HideScriptPreview()
    {
        _previewTimer.Stop();
        _previewTargetRow = null;
        _previewTargetScript = null;
        if (ScriptPreviewPopup.IsOpen)
            ScriptPreviewPopup.IsOpen = false;
    }
}

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QuickNote.Services;

namespace QuickNote.Views;

/// <summary>
/// Ultra-lightweight, VM-friendly image viewer with a minimal dark toolbar.
/// Can be opened directly from Windows Explorer via <c>QuickNote.exe --view &lt;path&gt;</c>
/// without initializing SQLite or the main window, or from inside QuickNote.
/// </summary>
public partial class ImageViewerWindow : Window
{
    private const double MinZoom = 0.1;
    private const double MaxZoom = 10.0;

    private List<string> _folderImages = [];
    private int _currentIndex = -1;
    private string _currentPath = "";
    private FastImageDecoder.DecodedImage? _currentDecoded;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _toastCts;

    private double _zoom = 1.0;
    private double _fitZoom = 1.0;
    private bool _isFitMode = true;
    private int _rotation;

    private bool _isPanning;
    private Point _panStart;
    private double _panOriginX;
    private double _panOriginY;

    public ImageViewerWindow(string imagePath)
    {
        InitializeComponent();
        Loaded += (_, _) => OpenImage(imagePath);
    }

    private void OpenImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var fullPath = Path.GetFullPath(path);
        BuildFolderList(fullPath);
        LoadCurrentImageAsync(fullPath);
    }

    private void BuildFolderList(string fullPath)
    {
        _folderImages.Clear();
        _currentIndex = -1;

        try
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                _folderImages = Directory.EnumerateFiles(dir)
                    .Where(FastImageDecoder.IsSupportedImage)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                _currentIndex = _folderImages.FindIndex(p =>
                    string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase));
            }
        }
        catch
        {
            // Ignore unreadable directory; still view the single file.
        }

        if (_currentIndex < 0)
        {
            _folderImages = [fullPath];
            _currentIndex = 0;
        }

        UpdateNavigationButtons();
    }

    private void UpdateNavigationButtons()
    {
        var hasMulti = _folderImages.Count > 1;
        PrevButton.IsEnabled = hasMulti && _currentIndex > 0;
        NextButton.IsEnabled = hasMulti && _currentIndex < _folderImages.Count - 1;
        PrevOverlayButton.Visibility = PrevButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        NextOverlayButton.Visibility = NextButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        IndexText.Text = hasMulti ? $"{_currentIndex + 1} / {_folderImages.Count}" : "";
    }

    private async void LoadCurrentImageAsync(string path)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        _currentPath = path;
        _rotation = 0;
        PhotoRotate.Angle = 0;
        PhotoTranslate.X = 0;
        PhotoTranslate.Y = 0;
        _isFitMode = true;

        var fileName = Path.GetFileName(path);
        Title = $"{fileName} - QuickNote 看图";
        FileNameText.Text = fileName;
        MetaText.Text = "";
        StatusText.Text = "正在加载…";
        StatusText.Visibility = Visibility.Visible;

        FastImageDecoder.DecodedImage? decoded = null;
        try
        {
            decoded = await Task.Run(() => FastImageDecoder.Decode(path, maxEdge: 2560), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            decoded = null;
        }

        if (cts.IsCancellationRequested)
            return;

        _currentDecoded = decoded;
        if (decoded == null)
        {
            PhotoImage.Source = null;
            StatusText.Text = "无法打开此图片文件（格式不受支持或文件已损坏）";
            StatusText.Visibility = Visibility.Visible;
            return;
        }

        StatusText.Visibility = Visibility.Collapsed;
        PhotoImage.Source = decoded.Bitmap;
        MetaText.Text = $"{decoded.OriginalWidth} × {decoded.OriginalHeight}  ·  {FormatSize(decoded.FileBytes)}";
        FitToViewport();
    }

    private void FitToViewport()
    {
        if (_currentDecoded == null || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0)
            return;

        var bmp = _currentDecoded.Bitmap;
        var rotated = _rotation % 180 != 0;
        var imgW = rotated ? bmp.PixelHeight : bmp.PixelWidth;
        var imgH = rotated ? bmp.PixelWidth : bmp.PixelHeight;
        if (imgW <= 0 || imgH <= 0)
            return;

        var availW = Math.Max(1, Viewport.ActualWidth - 24);
        var availH = Math.Max(1, Viewport.ActualHeight - 24);

        var fit = Math.Min(availW / imgW, availH / imgH);
        _fitZoom = Math.Min(1.0, fit); // Never upscale small images beyond 100% on initial fit.
        _isFitMode = true;
        PhotoTranslate.X = 0;
        PhotoTranslate.Y = 0;
        SetZoom(_fitZoom);
    }

    private void SetZoom(double targetZoom)
    {
        _zoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
        PhotoScale.ScaleX = _zoom;
        PhotoScale.ScaleY = _zoom;

        // Compute displayed percentage relative to original pixel dimensions.
        var displayScale = _zoom;
        if (_currentDecoded != null && _currentDecoded.OriginalWidth > 0 && _currentDecoded.Bitmap.PixelWidth > 0)
            displayScale = _zoom * _currentDecoded.Bitmap.PixelWidth / _currentDecoded.OriginalWidth;

        ZoomPercentText.Text = $"{Math.Round(displayScale * 100)}%";
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isFitMode)
            FitToViewport();
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_currentDecoded == null)
            return;

        var factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        var oldZoom = _zoom;
        var newZoom = Math.Clamp(oldZoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - oldZoom) < 0.0001)
            return;

        // Keep the point under the mouse cursor stationary while zooming.
        var cursor = e.GetPosition(Viewport);
        var center = new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);
        var dx = cursor.X - center.X - PhotoTranslate.X;
        var dy = cursor.Y - center.Y - PhotoTranslate.Y;
        var ratio = newZoom / oldZoom;

        PhotoTranslate.X -= dx * (ratio - 1);
        PhotoTranslate.Y -= dy * (ratio - 1);

        _isFitMode = false;
        SetZoom(newZoom);
        e.Handled = true;
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleActualSize();
            return;
        }

        if (_currentDecoded == null)
            return;

        _isPanning = true;
        _panStart = e.GetPosition(Viewport);
        _panOriginX = PhotoTranslate.X;
        _panOriginY = PhotoTranslate.Y;
        Viewport.Cursor = Cursors.SizeAll;
        Viewport.CaptureMouse();
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning)
            return;

        var pos = e.GetPosition(Viewport);
        PhotoTranslate.X = _panOriginX + (pos.X - _panStart.X);
        PhotoTranslate.Y = _panOriginY + (pos.Y - _panStart.Y);
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning)
            return;

        _isPanning = false;
        Viewport.Cursor = Cursors.Arrow;
        Viewport.ReleaseMouseCapture();
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            ToggleMaximize();
        else
            DragMove();
    }

    private void ToggleActualSize()
    {
        if (_currentDecoded == null)
            return;

        if (!_isFitMode && Math.Abs(_zoom - 1.0) < 0.02)
        {
            FitToViewport();
        }
        else
        {
            _isFitMode = false;
            PhotoTranslate.X = 0;
            PhotoTranslate.Y = 0;
            SetZoom(1.0);
        }
    }

    private void Navigate(int delta)
    {
        var next = _currentIndex + delta;
        if (next < 0 || next >= _folderImages.Count)
            return;

        _currentIndex = next;
        UpdateNavigationButtons();
        LoadCurrentImageAsync(_folderImages[_currentIndex]);
    }

    // ─── Toolbar actions ────────────────────────────────────────────────

    private void Prev_Click(object sender, RoutedEventArgs e) => Navigate(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Navigate(1);

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        _isFitMode = false;
        SetZoom(_zoom * 1.25);
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        _isFitMode = false;
        SetZoom(_zoom / 1.25);
    }

    private void ToggleActualSize_Click(object sender, RoutedEventArgs e) => ToggleActualSize();

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        _rotation = 0;
        PhotoRotate.Angle = 0;
        FitToViewport();
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        _rotation = (_rotation + 90) % 360;
        PhotoRotate.Angle = _rotation;
        if (_isFitMode)
            FitToViewport();
    }

    private void CopyImage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDecoded == null)
            return;

        try
        {
            Clipboard.SetImage(_currentDecoded.Bitmap);
            ShowViewerToast("已复制图片到剪贴板");
        }
        catch (Exception ex)
        {
            ShowViewerToast($"复制失败：{ex.Message}");
        }
    }

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPath) || !File.Exists(_currentPath))
            return;

        var ext = Path.GetExtension(_currentPath);
        var dialog = new SaveFileDialog
        {
            Title = "图片另存为",
            FileName = Path.GetFileName(_currentPath),
            Filter = $"原格式 (*{ext})|*{ext}|PNG 图片 (*.png)|*.png|所有文件|*.*",
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            if (Path.GetExtension(dialog.FileName).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                _currentDecoded != null)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(_currentDecoded.Bitmap));
                using var fs = File.Create(dialog.FileName);
                encoder.Save(fs);
            }
            else
            {
                File.Copy(_currentPath, dialog.FileName, overwrite: true);
            }

            ShowViewerToast("已保存图片");
        }
        catch (Exception ex)
        {
            ShowViewerToast($"保存失败：{ex.Message}");
        }
    }

    private void OpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPath) || !File.Exists(_currentPath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_currentPath}\"")
            {
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPath))
            return;
        try
        {
            Clipboard.SetText(_currentPath);
            ShowViewerToast("已复制文件路径");
        }
        catch
        {
        }
    }

    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPath) || !File.Exists(_currentPath))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(_currentPath) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        PinButton.Foreground = Topmost
            ? new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF))
            : new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xDC));
        ShowViewerToast(Topmost ? "已置顶窗口" : "已取消置顶");
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                return;
            case Key.Left:
            case Key.A:
                Navigate(-1);
                e.Handled = true;
                return;
            case Key.Right:
            case Key.D:
                Navigate(1);
                e.Handled = true;
                return;
            case Key.OemPlus:
            case Key.Add:
                _isFitMode = false;
                SetZoom(_zoom * 1.2);
                e.Handled = true;
                return;
            case Key.OemMinus:
            case Key.Subtract:
                _isFitMode = false;
                SetZoom(_zoom / 1.2);
                e.Handled = true;
                return;
            case Key.D0:
            case Key.NumPad0:
                ResetView_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            case Key.R:
                Rotate_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                CopyImage_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        base.OnClosed(e);
    }

    private async void ShowViewerToast(string message)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _toastCts = cts;

        ViewerToastText.Text = message;
        ViewerToast.Visibility = Visibility.Visible;

        try
        {
            await Task.Delay(1600, cts.Token);
            if (!cts.IsCancellationRequested)
                ViewerToast.Visibility = Visibility.Collapsed;
        }
        catch (TaskCanceledException)
        {
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.##} MB",
    };
}

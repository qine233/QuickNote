using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace QuickNote.Converters;

/// <summary>
/// Converts bool to Visibility.
/// </summary>
public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value is bool boolVal ? boolVal : false;
        bool invert = parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase);
        if (invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is Visibility v && v == Visibility.Visible;
    }
}

/// <summary>
/// Converts null check to Visibility.
/// </summary>
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool invert = parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase);
        bool isNull = value == null;
        if (invert) isNull = !isNull;
        return isNull ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

/// <summary>
/// Converts a string to Visibility (visible when not empty).
/// </summary>
public class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = value as string;
        bool invert = parameter is string p && p.Equals("Invert", StringComparison.OrdinalIgnoreCase);
        bool isEmpty = string.IsNullOrWhiteSpace(s);
        if (invert) isEmpty = !isEmpty;
        return isEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

/// <summary>
/// Converts an absolute image file path to a frozen thumbnail bitmap.
/// Loads with OnLoad so the source file is never locked.
/// </summary>
public class PathToImageSourceConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return LoadThumbnail(value as string);
    }

    private const int MaxCachedThumbnails = 96;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Image)>> ThumbnailCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, BitmapImage Image)> ThumbnailLru = new();

    /// <summary>
    /// Reads the bytes first: binding Image.Source to a path string lets WPF
    /// decode via UriSource, which keeps the file handle alive and blocks
    /// deleting an image while its thumbnail is still on screen.
    /// Results are cached in a bounded LRU map keyed by path, width, and mtime.
    /// </summary>
    internal static BitmapImage? LoadThumbnail(string? path, int decodePixelWidth = 240)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        long ticks;
        try
        {
            ticks = File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch
        {
            return null;
        }

        var cacheKey = $"{path}|{decodePixelWidth}|{ticks}";
        lock (CacheLock)
        {
            if (ThumbnailCache.TryGetValue(cacheKey, out var node))
            {
                ThumbnailLru.Remove(node);
                ThumbnailLru.AddFirst(node);
                return node.Value.Image;
            }
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            using var stream = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.DecodePixelWidth = decodePixelWidth;
            bmp.EndInit();
            bmp.Freeze();

            lock (CacheLock)
            {
                if (!ThumbnailCache.ContainsKey(cacheKey))
                {
                    var node = ThumbnailLru.AddFirst((cacheKey, bmp));
                    ThumbnailCache[cacheKey] = node;
                    while (ThumbnailLru.Count > MaxCachedThumbnails && ThumbnailLru.Last is { } oldest)
                    {
                        ThumbnailLru.RemoveLast();
                        ThumbnailCache.Remove(oldest.Value.Key);
                    }
                }
            }

            return bmp;
        }
        catch
        {
            return null;
        }
    }

    internal static void ClearThumbnailCache()
    {
        lock (CacheLock)
        {
            ThumbnailCache.Clear();
            ThumbnailLru.Clear();
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}


/// <summary>
/// Converts int count to Visibility (visible when > 0). Supports Invert parameter.
/// </summary>
public class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var count = value is int c ? c : 0;
        bool invert = parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase);
        bool visible = count > 0;
        if (invert) visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace QuickNote.Services;

/// <summary>
/// Fast, low-memory image decoder designed to stay responsive even on slow
/// virtual machines without GPU acceleration.
///
/// Uses native WIC for standard formats (PNG/JPG/BMP/GIF/TIF/ICO) and decodes
/// WebP (or any WIC-unsupported format) directly via SkiaSharp into a frozen
/// BGRA32 <see cref="BitmapSource"/> without intermediate PNG re-encoding.
/// </summary>
public static class FastImageDecoder
{
    public static readonly string[] SupportedExtensions =
    [
        ".png", ".jpg", ".jpeg", ".jfif", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".ico",
    ];

    private static readonly HashSet<string> SupportedSet = new(SupportedExtensions, StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportedImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedSet.Contains(ext);
    }

    public sealed record DecodedImage(
        BitmapSource Bitmap,
        int OriginalWidth,
        int OriginalHeight,
        long FileBytes);

    /// <summary>
    /// Decodes <paramref name="path"/> on any thread and returns a frozen
    /// <see cref="BitmapSource"/> safe to bind on the WPF UI thread.
    /// Caps decoded dimensions to <paramref name="maxEdge"/> to keep RAM and
    /// software-rasterizer cost low on VMs.
    /// </summary>
    public static DecodedImage? Decode(string path, int maxEdge = 2560)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        byte[] bytes;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            bytes = new byte[fs.Length];
            var offset = 0;
            while (offset < bytes.Length)
            {
                var read = fs.Read(bytes, offset, bytes.Length - offset);
                if (read <= 0) break;
                offset += read;
            }
        }
        catch
        {
            return null;
        }

        if (bytes.Length == 0)
            return null;

        var kind = bytes.Length >= ImageNormalize.HeaderSize
            ? ImageNormalize.Detect(bytes[..ImageNormalize.HeaderSize])
            : ImageKind.Unknown;

        // WebP (or unknown header) goes straight to SkiaSharp for zero-fail decoding.
        if (kind == ImageKind.WebP)
            return DecodeWithSkia(bytes, maxEdge);

        // Standard formats: try fast native WIC first, fall back to SkiaSharp.
        var wic = DecodeWithWic(bytes, maxEdge);
        if (wic != null)
            return wic;

        return DecodeWithSkia(bytes, maxEdge);
    }

    private static DecodedImage? DecodeWithWic(byte[] bytes, int maxEdge)
    {
        try
        {
            int origWidth, origHeight;
            using (var probe = new MemoryStream(bytes, writable: false))
            {
                var frame = BitmapFrame.Create(
                    probe,
                    BitmapCreateOptions.DelayCreation,
                    BitmapCacheOption.None);
                origWidth = frame.PixelWidth;
                origHeight = frame.PixelHeight;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;

            if (maxEdge > 0 && (origWidth > maxEdge || origHeight > maxEdge))
            {
                if (origWidth >= origHeight)
                    bmp.DecodePixelWidth = maxEdge;
                else
                    bmp.DecodePixelHeight = maxEdge;
            }

            bmp.EndInit();
            bmp.Freeze();

            return new DecodedImage(
                bmp,
                origWidth > 0 ? origWidth : bmp.PixelWidth,
                origHeight > 0 ? origHeight : bmp.PixelHeight,
                bytes.Length);
        }
        catch
        {
            return null;
        }
    }

    private static DecodedImage? DecodeWithSkia(byte[] bytes, int maxEdge)
    {
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec == null)
                return null;

            var origWidth = codec.Info.Width;
            var origHeight = codec.Info.Height;
            if (origWidth <= 0 || origHeight <= 0)
                return null;

            var targetW = origWidth;
            var targetH = origHeight;
            if (maxEdge > 0 && (origWidth > maxEdge || origHeight > maxEdge))
            {
                var ratio = Math.Min((double)maxEdge / origWidth, (double)maxEdge / origHeight);
                targetW = Math.Max(1, (int)Math.Round(origWidth * ratio));
                targetH = Math.Max(1, (int)Math.Round(origHeight * ratio));
            }

            var targetInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var full = SKBitmap.Decode(codec);
            if (full == null)
                return null;

            SKBitmap source = full;
            SKBitmap? resized = null;
            if (full.Width != targetW || full.Height != targetH || full.ColorType != SKColorType.Bgra8888)
            {
                resized = new SKBitmap(targetInfo);
                full.ScalePixels(resized, new SKSamplingOptions(SKFilterMode.Linear));
                source = resized;
            }

            try
            {
                var stride = source.RowBytes;
                var pixelBytes = source.Bytes;
                var wpfBitmap = BitmapSource.Create(
                    source.Width,
                    source.Height,
                    96,
                    96,
                    PixelFormats.Pbgra32,
                    null,
                    pixelBytes,
                    stride);
                wpfBitmap.Freeze();
                return new DecodedImage(wpfBitmap, origWidth, origHeight, bytes.Length);
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }
}

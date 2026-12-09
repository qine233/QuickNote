using System.IO;
using SkiaSharp;

namespace QuickNote.Services;

/// <summary>
/// What an image file actually is, read from its bytes.
/// </summary>
internal enum ImageKind
{
    Png,
    Jpeg,
    Gif,
    Bmp,
    Tiff,
    Icon,
    /// <summary>Decodable, but not by System.Drawing - so it must become PNG.</summary>
    WebP,
    /// <summary>HEIC/HEIF. Nothing we ship can decode these; see <see cref="ImageNormalize"/>.</summary>
    Heif,
    Avif,
    Unknown,
}

/// <summary>
/// Identifies images by content and converts the ones Windows' own decoders
/// cannot read into PNG.
///
/// Two reasons this exists. The clipboard writer encodes RTF and CF_DIB with
/// System.Drawing, which has no WebP codec, so a WebP picture silently stops
/// half way through a paste. And the old StoreImage trusted file extensions -
/// it even renamed anything unfamiliar to .png while copying the bytes
/// unchanged - so images/ can hold a .png that is really WebP. Everything here
/// looks at the header, never at the name.
///
/// HEIC/HEIF and AVIF are recognised but deliberately not converted: the pixels
/// are HEVC-compressed and decoding them needs the HEVC extension from the
/// Store, which is not something to assume on a customer-service machine. Those
/// files keep their bytes and get an honest name, and the paste layer reports
/// that they may not arrive.
/// </summary>
internal static class ImageNormalize
{
    /// <summary>Bytes needed to tell every format apart.</summary>
    public const int HeaderSize = 16;

    public static ImageKind Detect(byte[] head)
    {
        if (head.Length < HeaderSize)
            return ImageKind.Unknown;

        if (head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47
            && head[4] == 0x0D && head[5] == 0x0A && head[6] == 0x1A && head[7] == 0x0A)
            return ImageKind.Png;

        if (head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
            return ImageKind.Jpeg;

        if (head[0] == 'G' && head[1] == 'I' && head[2] == 'F' && head[3] == '8')
            return ImageKind.Gif;

        if (head[0] == 'B' && head[1] == 'M')
            return ImageKind.Bmp;

        if ((head[0] == 'I' && head[1] == 'I' && head[2] == 0x2A && head[3] == 0x00)
            || (head[0] == 'M' && head[1] == 'M' && head[2] == 0x00 && head[3] == 0x2A))
            return ImageKind.Tiff;

        if (head[0] == 0x00 && head[1] == 0x00 && (head[2] == 0x01 || head[2] == 0x02) && head[3] == 0x00)
            return ImageKind.Icon;

        // RIFF....WEBP
        if (head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F'
            && head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P')
            return ImageKind.WebP;

        // ISO base media file format: "ftyp" at offset 4, brand at offset 8.
        if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(head, 8, 4);
            if (brand.StartsWith("hev", StringComparison.OrdinalIgnoreCase)
                || brand.StartsWith("hei", StringComparison.OrdinalIgnoreCase)
                || brand is "mif1" or "msf1")
                return ImageKind.Heif;
            if (brand.StartsWith("avi", StringComparison.OrdinalIgnoreCase))
                return ImageKind.Avif;
        }

        return ImageKind.Unknown;
    }

    public static ImageKind DetectFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var head = new byte[HeaderSize];
            return ReadHead(stream, head) == HeaderSize ? Detect(head) : ImageKind.Unknown;
        }
        catch (Exception)
        {
            return ImageKind.Unknown;
        }
    }

    /// <summary>
    /// The extension that matches the content. Falls back to the name only when
    /// the bytes say nothing at all, which is the one case where a guess is
    /// still better than claiming the file is a PNG.
    /// </summary>
    public static string ExtensionOf(ImageKind kind, string? sourcePath = null) => kind switch
    {
        ImageKind.Png => ".png",
        ImageKind.Jpeg => ".jpg",
        ImageKind.Gif => ".gif",
        ImageKind.Bmp => ".bmp",
        ImageKind.Tiff => ".tif",
        ImageKind.Icon => ".ico",
        ImageKind.WebP => ".webp",
        ImageKind.Heif => ".heic",
        ImageKind.Avif => ".avif",
        _ => HonestFallbackExtension(sourcePath),
    };

    private static string HonestFallbackExtension(string? sourcePath)
    {
        var ext = Path.GetExtension(sourcePath ?? string.Empty).ToLowerInvariant();
        return ext is { Length: >= 3 and <= 6 } ? ext : ".img";
    }

    /// <summary>True when the bytes are fine but System.Drawing cannot read them.</summary>
    public static bool NeedsPng(ImageKind kind) => kind == ImageKind.WebP;

    /// <summary>
    /// True when the format is known to be one nothing here can decode, which
    /// is what the copy warning reports. An Unknown header is left out on
    /// purpose: it means the file is damaged, and the warning would blame the
    /// wrong thing.
    /// </summary>
    public static bool MayNotPaste(ImageKind kind) => kind is ImageKind.Heif or ImageKind.Avif;

    /// <summary>
    /// Decode with Skia and re-encode as PNG. Returns false without touching
    /// the output when either step fails, so callers can keep the original.
    /// </summary>
    public static bool TryToPng(Stream input, Stream output)
    {
        try
        {
            using var bitmap = SKBitmap.Decode(input);
            if (bitmap == null)
                return false;

            var position = output.Position;
            if (!bitmap.Encode(output, SKEncodedImageFormat.Png, 100) || output.Length <= position)
            {
                output.SetLength(position);
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            // A decoder problem is a miss, not an error worth a dialog: the
            // caller still has the original bytes.
            return false;
        }
    }

    /// <summary>Reads exactly the header, or however much the file holds.</summary>
    private static int ReadHead(Stream stream, byte[] head)
    {
        var read = 0;
        while (read < head.Length)
        {
            var n = stream.Read(head, read, head.Length - read);
            if (n <= 0)
                break;
            read += n;
        }
        return read;
    }
}

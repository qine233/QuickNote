using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using QuickNote.Models;

namespace QuickNote.Services;

/// <summary>
/// Exports and imports QuickNote's fixed archive format (<c>.qnb</c>):
/// a standard ZIP container holding <c>manifest.json</c> (scripts + category
/// marks) alongside binary image files under <c>images/</c>, deduplicated by
/// SHA-256 content hash.
/// </summary>
public static class QnbArchiveService
{
    public const string ManifestEntryName = "manifest.json";
    public const string FormatIdentifier = "quicknote-bundle";
    public const string CurrentVersion = "2.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HashSet<string> PrecompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".heic", ".heif", ".avif",
    };

    /// <summary>Exports every script and category mark in <paramref name="db"/>.</summary>
    public static int ExportAll(DatabaseService db, string filePath)
    {
        var scripts = db.GetAllScripts();
        var categories = db.ExportCategories();
        return ExportScripts(db, scripts, categories, "all", filePath);
    }

    /// <summary>Exports only the scripts belonging to <paramref name="category"/>.</summary>
    public static int ExportCategory(DatabaseService db, string category, string filePath)
    {
        var scripts = db.GetScriptsByCategory(category);
        var categories = db.ExportCategories()
            .Where(c => string.Equals(c.Name, category, StringComparison.Ordinal))
            .ToList();
        return ExportScripts(db, scripts, categories, $"category:{category}", filePath);
    }

    /// <summary>Exports an arbitrary set of scripts into a <c>.qnb</c> archive.</summary>
    public static int ExportScripts(
        DatabaseService db,
        IReadOnlyList<Script> scripts,
        IReadOnlyList<ExportCategory> categories,
        string scope,
        string filePath)
    {
        var tempPath = filePath + ".tmp";
        try
        {
            var manifest = new QnbManifest
            {
                Format = FormatIdentifier,
                Version = CurrentVersion,
                ExportTime = DateTime.Now.ToString("o"),
                Scope = scope,
                Categories = categories.ToList(),
                Scripts = new List<QnbScript>(scripts.Count),
            };

            // Maps source stored filename -> archive filename under images/
            var fileNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Maps SHA-256 hex -> archive filename under images/ (content deduplication)
            var hashToArchiveName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Ordered list of (archiveName, sourceFullPath) to pack into images/
            var imagesToPack = new List<(string ArchiveName, string SourcePath)>();

            foreach (var script in scripts)
            {
                var scriptImages = new List<string>();
                foreach (var img in script.ImageFileNames)
                {
                    var archiveName = RegisterImage(db, img, fileNameMap, hashToArchiveName, imagesToPack);
                    if (archiveName != null && !scriptImages.Contains(archiveName, StringComparer.OrdinalIgnoreCase))
                        scriptImages.Add(archiveName);
                }

                var segments = new List<ContentSegment>();
                foreach (var seg in script.SegmentsList)
                {
                    if (seg.IsImage)
                    {
                        var archiveName = RegisterImage(db, seg.Value, fileNameMap, hashToArchiveName, imagesToPack);
                        if (archiveName != null)
                        {
                            segments.Add(ContentSegment.Image(archiveName));
                            if (!scriptImages.Contains(archiveName, StringComparer.OrdinalIgnoreCase))
                                scriptImages.Add(archiveName);
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(seg.Value))
                    {
                        segments.Add(ContentSegment.Text(seg.Value));
                    }
                }

                manifest.Scripts.Add(new QnbScript
                {
                    Title = script.Title,
                    Content = script.Content,
                    Category = script.Category,
                    SortOrder = script.SortOrder,
                    Segments = segments,
                    Images = scriptImages,
                });
            }

            if (File.Exists(tempPath))
                File.Delete(tempPath);

            using (var fs = File.Create(tempPath))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using (var entryStream = manifestEntry.Open())
                {
                    JsonSerializer.Serialize(entryStream, manifest, JsonOptions);
                }

                foreach (var (archiveName, sourcePath) in imagesToPack)
                {
                    var ext = Path.GetExtension(archiveName);
                    var level = PrecompressedExtensions.Contains(ext)
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Fastest;

                    var entry = archive.CreateEntry($"images/{archiveName}", level);
                    using var entryStream = entry.Open();
                    using var srcStream = File.OpenRead(sourcePath);
                    srcStream.CopyTo(entryStream);
                }
            }

            File.Move(tempPath, filePath, overwrite: true);
            return manifest.Scripts.Count;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }
            throw;
        }
    }

    private static string? RegisterImage(
        DatabaseService db,
        string storedFileName,
        Dictionary<string, string> fileNameMap,
        Dictionary<string, string> hashToArchiveName,
        List<(string ArchiveName, string SourcePath)> imagesToPack)
    {
        if (string.IsNullOrWhiteSpace(storedFileName))
            return null;

        if (fileNameMap.TryGetValue(storedFileName, out var existing))
            return existing;

        var fullPath = db.ResolveImagePath(storedFileName);
        if (!File.Exists(fullPath))
            return null;

        string hash;
        using (var stream = File.OpenRead(fullPath))
        {
            hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        if (hashToArchiveName.TryGetValue(hash, out var dedupedName))
        {
            fileNameMap[storedFileName] = dedupedName;
            return dedupedName;
        }

        var ext = Path.GetExtension(storedFileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext))
            ext = ImageNormalize.ExtensionOf(ImageNormalize.DetectFile(fullPath), storedFileName);

        var archiveName = $"{hash[..24]}{ext}";
        hashToArchiveName[hash] = archiveName;
        fileNameMap[storedFileName] = archiveName;
        imagesToPack.Add((archiveName, fullPath));
        return archiveName;
    }

    /// <summary>
    /// Returns true if <paramref name="filePath"/> is a ZIP archive containing
    /// a QuickNote <c>manifest.json</c>.
    /// </summary>
    public static bool IsQnbArchive(string filePath)
    {
        try
        {
            var head = new byte[4];
            using (var fs = File.OpenRead(filePath))
            {
                if (fs.Read(head, 0, 4) < 4)
                    return false;
            }

            if (!(head[0] == 'P' && head[1] == 'K' && head[2] is 3 or 5 or 7))
                return false;

            using var archive = ZipFile.OpenRead(filePath);
            return archive.GetEntry(ManifestEntryName) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Imports scripts, images, and category marks from a <c>.qnb</c> archive.</summary>
    public static int Import(DatabaseService db, string filePath, bool skipDuplicates = false) =>
        Import(db, filePath, skipDuplicates, out _);

    /// <summary>
    /// Imports scripts, images, and category marks from a <c>.qnb</c> archive.
    /// When <paramref name="skipDuplicates"/> is true, scripts whose category
    /// and normalized text already exist in <paramref name="db"/> are skipped.
    /// </summary>
    public static int Import(DatabaseService db, string filePath, bool skipDuplicates, out int skipped)
    {
        skipped = 0;
        using var archive = ZipFile.OpenRead(filePath);
        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidDataException("压缩包中缺少 manifest.json，不是有效的 QuickNote 备份包。");

        QnbManifest? manifest;
        using (var stream = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<QnbManifest>(stream, JsonOptions);
        }

        if (manifest?.Scripts == null)
            return 0;

        HashSet<string>? existingKeys = null;
        if (skipDuplicates)
        {
            existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in db.GetAllScripts())
            {
                var norm = DuplicateScripts.Normalize(existing.CopyText);
                if (norm.Length > 0)
                    existingKeys.Add($"{existing.Category}\u0000{norm}");
            }
        }

        // Index archive image entries by bare filename (case-insensitive).
        var imageEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (normalized.EndsWith('/') || !normalized.StartsWith("images/", StringComparison.OrdinalIgnoreCase))
                continue;

            var name = Path.GetFileName(normalized);
            if (!string.IsNullOrEmpty(name))
                imageEntries[name] = entry;
        }

        var count = 0;
        var skippedLocal = 0;
        var importedImages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        db.RunInTransaction(() =>
        {
            foreach (var item in manifest.Scripts)
            {
                var itemCategory = item.Category ?? "";
                var itemContent = item.Content ?? "";
                if (existingKeys != null)
                {
                    var norm = DuplicateScripts.Normalize(itemContent);
                    if (norm.Length > 0 && !existingKeys.Add($"{itemCategory}\u0000{norm}"))
                    {
                        skippedLocal++;
                        continue;
                    }
                }

                var storedImages = new List<string>();
                var localMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                void EnsureImported(string archiveImg)
                {
                    if (string.IsNullOrWhiteSpace(archiveImg) || localMap.ContainsKey(archiveImg))
                        return;

                    if (importedImages.TryGetValue(archiveImg, out var alreadyStored))
                    {
                        localMap[archiveImg] = alreadyStored;
                        if (!storedImages.Contains(alreadyStored, StringComparer.OrdinalIgnoreCase))
                            storedImages.Add(alreadyStored);
                        return;
                    }

                    if (!imageEntries.TryGetValue(archiveImg, out var entry))
                        return;

                    using var ms = new MemoryStream();
                    using (var es = entry.Open())
                        es.CopyTo(ms);

                    var stored = db.StoreImageBytes(ms.ToArray(), Path.GetExtension(archiveImg));
                    importedImages[archiveImg] = stored;
                    localMap[archiveImg] = stored;
                    if (!storedImages.Contains(stored, StringComparer.OrdinalIgnoreCase))
                        storedImages.Add(stored);
                }

                if (item.Images != null)
                {
                    foreach (var img in item.Images)
                        EnsureImported(img);
                }

                var segments = new List<ContentSegment>();
                foreach (var seg in item.Segments ?? [])
                {
                    if (seg.IsImage)
                    {
                        EnsureImported(seg.Value);
                        if (localMap.TryGetValue(seg.Value, out var stored))
                            segments.Add(ContentSegment.Image(stored));
                    }
                    else if (!string.IsNullOrWhiteSpace(seg.Value))
                    {
                        segments.Add(ContentSegment.Text(seg.Value));
                    }
                }

                if (segments.Count == 0)
                {
                    if (!string.IsNullOrWhiteSpace(item.Content))
                        segments.Add(ContentSegment.Text(item.Content.Trim()));
                    segments.AddRange(storedImages.Select(ContentSegment.Image));
                }

                var script = new Script
                {
                    Title = item.Title ?? "",
                    Content = item.Content ?? "",
                    Category = item.Category ?? "",
                    ImagePaths = JsonSerializer.Serialize(storedImages.Distinct(StringComparer.OrdinalIgnoreCase).ToList()),
                    Segments = JsonSerializer.Serialize(segments),
                    SortOrder = item.SortOrder,
                };
                db.InsertScript(script);
                count++;
            }

            if (manifest.Categories is { Count: > 0 })
                db.ImportCategories(manifest.Categories);
        });

        skipped = skippedLocal;
        return count;
    }
}

public class QnbManifest
{
    public string Format { get; set; } = QnbArchiveService.FormatIdentifier;
    public string Version { get; set; } = QnbArchiveService.CurrentVersion;
    public string ExportTime { get; set; } = "";
    public string Scope { get; set; } = "all";
    public List<ExportCategory> Categories { get; set; } = [];
    public List<QnbScript> Scripts { get; set; } = [];
}

public class QnbScript
{
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string Category { get; set; } = "";
    public int SortOrder { get; set; }
    public List<ContentSegment>? Segments { get; set; }
    public List<string>? Images { get; set; }
}

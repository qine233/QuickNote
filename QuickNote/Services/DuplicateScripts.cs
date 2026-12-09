using System.Globalization;
using System.Text;
using QuickNote.Models;

namespace QuickNote.Services;

/// <summary>
/// One set of scripts that say the same thing, and what to do with them.
/// </summary>
public sealed class DuplicateGroup
{
    public required string Category { get; init; }

    /// <summary>The newest member: the one a cleanup keeps.</summary>
    public required Script Keep { get; init; }

    /// <summary>The rest, newest first.</summary>
    public required IReadOnlyList<Script> Extra { get; init; }

    /// <summary>
    /// True when the members carry different pictures. The text is the same, so
    /// they still count as duplicates, but a cleanup would drop pictures that
    /// the kept script does not have - worth showing before anything is deleted.
    /// </summary>
    public bool ImagesDiffer { get; init; }

    public int Total => Extra.Count + 1;

    public string Heading => $"{(string.IsNullOrWhiteSpace(Category) ? "未分类" : Category)} · {Total} 条相同";

    public string KeepText => $"保留：{Describe(Keep)}";

    public string ExtraText => string.Join("\n", Extra.Select(Describe));

    /// <summary>Shown in the dialog; empty when every member has the same pictures.</summary>
    public string NoteText => ImagesDiffer
        ? "图片不同：被删的带了保留项没有的图片。文件会留在 images/，但这条记录删掉就找不回了。"
        : "";

    private static string Describe(Script script)
    {
        var title = string.IsNullOrWhiteSpace(script.Title) ? "(无标题)" : script.Title.Trim();
        var when = script.UpdatedAt.ToString("yyyy-MM-dd HH:mm");
        var images = script.ImageFileNames.Count;
        var suffix = images > 0 ? $"，{images} 张图" : "";
        return $"{title}（{when}{suffix}）";
    }
}

/// <summary>
/// Finds scripts that repeat the same text inside the same category.
///
/// Two things make a repeat invisible to a plain equality check: the same
/// sentence typed twice with different spacing or line breaks, and full-width
/// punctuation typed with an IME (！ and ! are different characters but the
/// same message). Normalizing with FormKC folds both, so "您好，订单已发出"
/// matches "您好，订单已发出 " no matter how it was spaced.
///
/// Only the text decides. Pictures are compared as well, but a mismatch does
/// not split the group - it is reported on the group instead, because dropping
/// a duplicate can then also drop pictures the survivor does not have. ASCII
/// letter case is ignored, so "Hello" and "hello" are the same message.
///
/// Scripts with no text at all are never grouped: two screenshots of the same
/// size are not evidence of a duplicate, and deleting them is not worth the
/// guess.
/// </summary>
internal static class DuplicateScripts
{
    /// <summary>
    /// The comparison key: compatibility-folded, whitespace runs collapsed to
    /// one space, trimmed. Empty for text that carries nothing.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var folded = text.Normalize(NormalizationForm.FormKC);

        var sb = new StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            if (char.IsWhiteSpace(ch))
            {
                // Runs of spaces, tabs and newlines all become one space, and
                // leading whitespace is dropped because nothing is in the
                // buffer yet.
                if (sb.Length > 0 && sb[^1] != ' ')
                    sb.Append(' ');
                continue;
            }

            sb.Append(ch);
        }

        // Trailing space from the loop above.
        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;

        return sb.ToString();
    }

    /// <summary>
    /// Duplicate groups, ordered by category then by how many are wasted.
    /// </summary>
    public static List<DuplicateGroup> Find(IEnumerable<Script> scripts)
    {
        var buckets = new Dictionary<string, List<Script>>(StringComparer.OrdinalIgnoreCase);

        foreach (var script in scripts)
        {
            var body = Normalize(script.CopyText);
            if (body.Length == 0)
                continue;

            // Category is part of the key: the same sentence kept on purpose in
            // two categories is not a mistake to clean up.
            var key = $"{script.Category}\u0000{body}";
            if (!buckets.TryGetValue(key, out var list))
                buckets[key] = list = [];
            list.Add(script);
        }

        var groups = new List<DuplicateGroup>();
        foreach (var (key, list) in buckets)
        {
            if (list.Count < 2)
                continue;

            // Newest first, and the newest is the one kept: it is the version
            // somebody was still editing. UpdatedAt is the primary signal, with
            // the row id as the tie-break for scripts saved in one batch.
            var ordered = list
                .OrderByDescending(s => s.UpdatedAt)
                .ThenByDescending(s => s.CreatedAt)
                .ThenByDescending(s => s.Id)
                .ToList();

            groups.Add(new DuplicateGroup
            {
                Category = key[..key.IndexOf('\0')],
                Keep = ordered[0],
                Extra = ordered.Skip(1).ToList(),
                ImagesDiffer = HasImageDifferences(ordered),
            });
        }

        return groups
            .OrderBy(g => g.Category, StringComparer.Ordinal)
            .ThenByDescending(g => g.Total)
            .ToList();
    }

    private static bool HasImageDifferences(IReadOnlyList<Script> ordered)
    {
        var first = string.Join(",", ordered[0].ImageFileNames);
        return ordered.Skip(1).Any(s => string.Join(",", s.ImageFileNames) != first);
    }
}

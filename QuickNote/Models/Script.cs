using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace QuickNote.Models;

/// <summary>
/// A script/话术 entry: text content + optional images, organized by category.
/// </summary>
public class Script : INotifyPropertyChanged
{
    private long _id;
    private string _title = string.Empty;
    private string _content = string.Empty;
    private string _category = string.Empty;
    private string _imagePaths = string.Empty;   // JSON array of relative file names stored in images dir
    private string _segments = string.Empty;     // JSON array of ordered text/image segments
    private int _sortOrder;
    private DateTime _createdAt = DateTime.Now;
    private DateTime _updatedAt = DateTime.Now;

    public long Id
    {
        get => _id;
        set { _id = value; OnPropertyChanged(); }
    }

    private List<string>? _cachedImageFileNames;
    private List<ContentSegment>? _cachedSegmentsList;
    private string? _cachedPreview;

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    public string Title
    {
        get => _title;
        set { _title = value; OnPropertyChanged(); OnPropertyChanged(nameof(Preview)); }
    }

    public string Content
    {
        get => _content;
        set
        {
            _content = value;
            _cachedPreview = null;
            _cachedSegmentsList = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Preview));
        }
    }

    public string Category
    {
        get => _category;
        set { _category = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// JSON array of image file names (stored in the images directory).
    /// </summary>
    public string ImagePaths
    {
        get => _imagePaths;
        set
        {
            _imagePaths = value;
            _cachedImageFileNames = null;
            _cachedSegmentsList = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasImages));
            OnPropertyChanged(nameof(ImageFileNames));
        }
    }

    /// <summary>
    /// JSON array of ordered text/image segments (full content layout).
    /// </summary>
    public string Segments
    {
        get => _segments;
        set
        {
            _segments = value ?? "";
            _cachedSegmentsList = null;
            OnPropertyChanged();
        }
    }

    public int SortOrder
    {
        get => _sortOrder;
        set { _sortOrder = value; OnPropertyChanged(); }
    }

    public DateTime CreatedAt
    {
        get => _createdAt;
        set { _createdAt = value; OnPropertyChanged(); }
    }

    public DateTime UpdatedAt
    {
        get => _updatedAt;
        set { _updatedAt = value; OnPropertyChanged(); }
    }

    // ─── Derived properties ─────────────────────────────────────────────

    [JsonIgnore]
    public bool HasImages => !string.IsNullOrWhiteSpace(_imagePaths) && _imagePaths != "[]";

    /// <summary>
    /// Parsed list of image file names.
    /// </summary>
    [JsonIgnore]
    public List<string> ImageFileNames
    {
        get
        {
            if (_cachedImageFileNames != null)
                return _cachedImageFileNames;

            if (string.IsNullOrWhiteSpace(_imagePaths) || _imagePaths == "[]")
            {
                _cachedImageFileNames = [];
                return _cachedImageFileNames;
            }
            try
            {
                _cachedImageFileNames = System.Text.Json.JsonSerializer.Deserialize<List<string>>(_imagePaths) ?? [];
            }
            catch
            {
                _cachedImageFileNames = [];
            }
            return _cachedImageFileNames;
        }
    }

    /// <summary>
    /// Ordered segments; older records without stored segments fall back to
    /// the plain content followed by all images.
    /// </summary>
    [JsonIgnore]
    public List<ContentSegment> SegmentsList
    {
        get
        {
            if (_cachedSegmentsList != null)
                return _cachedSegmentsList;

            if (!string.IsNullOrWhiteSpace(_segments))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<List<ContentSegment>>(_segments);
                    if (parsed is { Count: > 0 })
                    {
                        _cachedSegmentsList = parsed;
                        return _cachedSegmentsList;
                    }
                }
                catch
                {
                    // fall through to content + images
                }
            }

            var fallback = new List<ContentSegment>();
            if (!string.IsNullOrWhiteSpace(_content))
                fallback.Add(ContentSegment.Text(_content.Trim()));
            foreach (var name in ImageFileNames)
                fallback.Add(ContentSegment.Image(name));
            _cachedSegmentsList = fallback;
            return _cachedSegmentsList;
        }
    }

    /// <summary>
    /// First ~120 chars of content for the row preview; empty when there is no text.
    /// </summary>
    [JsonIgnore]
    public string Preview
    {
        get
        {
            if (_cachedPreview != null)
                return _cachedPreview;

            if (string.IsNullOrWhiteSpace(_content))
            {
                _cachedPreview = "";
                return _cachedPreview;
            }
            // Collapse newlines and runs of whitespace so the single-line row never wraps.
            var text = WhitespaceRegex.Replace(_content.Trim(), " ");
            _cachedPreview = text.Length <= 120 ? text : text[..117] + "...";
            return _cachedPreview;
        }
    }

    /// <summary>
    /// Text to copy: content only (the title is not included).
    /// </summary>
    [JsonIgnore]
    public string CopyText => _content;

    private bool _isBatchSelected;
    /// <summary>UI-only selection flag while batch mode is active.</summary>
    [JsonIgnore]
    public bool IsBatchSelected
    {
        get => _isBatchSelected;
        set
        {
            if (_isBatchSelected == value) return;
            _isBatchSelected = value;
            OnPropertyChanged();
        }
    }

    private bool _isKeyboardActive;
    /// <summary>UI-only highlight flag for keyboard up/down navigation.</summary>
    [JsonIgnore]
    public bool IsKeyboardActive
    {
        get => _isKeyboardActive;
        set
        {
            if (_isKeyboardActive == value) return;
            _isKeyboardActive = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

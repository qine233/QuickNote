using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using QuickNote.Models;
using QuickNote.Services;
using Microsoft.Win32;

namespace QuickNote.ViewModels;

/// <summary>
/// Main view model for the script clipboard (话术剪切板) application.
/// </summary>
public class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly DatabaseService _db;

    // ─── Observable collections ─────────────────────────────────────────

    public ObservableCollection<Script> Scripts { get; } = [];

    /// <summary>
    /// Chips, not names: each carries its colour and whether a section divider
    /// sits in front of it. Selection stays a string through SelectedValue, so
    /// everything below still works with category names.
    /// </summary>
    public ObservableCollection<CategoryChip> Categories { get; } = [];

    /// <summary>Category names excluding the pseudo "全部" chip, for the edit ComboBox.</summary>
    public ObservableCollection<string> EditableCategories { get; } = [];

    private bool _showHiddenCategories;
    /// <summary>While true, tucked-away categories are shown (dimmed) so they can be marked again.</summary>
    public bool ShowHiddenCategories
    {
        get => _showHiddenCategories;
        private set
        {
            if (_showHiddenCategories == value)
                return;

            _showHiddenCategories = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HiddenToggleText));
            LoadCategories();
        }
    }

    private int _hiddenCategoryCount;
    public bool HasHiddenCategories => _hiddenCategoryCount > 0;

    public string HiddenToggleText =>
        _showHiddenCategories ? "收起已收纳" : $"已收纳 {_hiddenCategoryCount}";

    // Cards are materialized page by page. Pages are read straight from SQLite
    // so a large library never sits fully in memory.
    private const int PageSize = 60;
    private int _totalScriptCount;
    private int _renderedCount;

    // ─── Selected state ─────────────────────────────────────────────────

    private string _selectedCategory = "全部";
    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            // Category chips re-select the same value while the list is being
            // merged; reloading for that would thrash the whole list.
            if (value != null && value == _selectedCategory)
                return;

            _selectedCategory = value ?? "全部";
            OnPropertyChanged();
            LoadScripts();
        }
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (value == _searchText)
                return;

            _searchText = value;
            OnPropertyChanged();
            if (IsFilesTab)
                FilterFiles();
            else
                LoadScripts();
        }
    }

    private Script? _selectedScript;
    public Script? SelectedScript
    {
        get => _selectedScript;
        set
        {
            _selectedScript = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedScript));
        }
    }

    public bool HasSelectedScript => _selectedScript != null;

    // ─── Clipboard history ──────────────────────────────────────────────

    // Filled only by QuickNote's own copies; nothing is read back off the
    // clipboard, so text copied from elsewhere never lands here.
    public ObservableCollection<ClipboardEntry> ClipboardHistory { get; } = [];

    // Copied text can be large; cap what we store so repeated copies of a
    // huge script don't bloat the database.
    private const int MaxClipboardChars = 50000;

    private bool _isClipboardOpen;
    public bool IsClipboardOpen
    {
        get => _isClipboardOpen;
        set
        {
            _isClipboardOpen = value;
            OnPropertyChanged();
            if (value) LoadClipboardHistory();
        }
    }

    // ─── File tab (local folders, independent from scripts) ─────────────

    public ObservableCollection<FolderCategory> FolderCategories { get; } = [];
    public ObservableCollection<IndexedFile> IndexedFiles { get; } = [];

    // Huge folders are capped: rows are virtualized, but holding tens of
    // thousands of file objects would still cost memory for no real benefit.
    private const int MaxIndexedFiles = 2000;
    private List<IndexedFile> _indexedFiles = [];
    private bool _indexTruncated;
    private CancellationTokenSource? _indexCts;

    private FolderCategory? _selectedFolderCategory;
    public FolderCategory? SelectedFolderCategory
    {
        get => _selectedFolderCategory;
        set
        {
            if (ReferenceEquals(_selectedFolderCategory, value)) return;
            _selectedFolderCategory = value;
            OnPropertyChanged();
            LoadFolderIndex();
        }
    }

    private bool _isFilesTab;
    public bool IsFilesTab
    {
        get => _isFilesTab;
        set
        {
            if (_isFilesTab == value) return;
            _isFilesTab = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsScriptsTab));
            OnPropertyChanged(nameof(SearchHint));
            UpdateFooter();

            if (value)
            {
                if (SelectedFolderCategory == null && FolderCategories.Count > 0)
                    SelectedFolderCategory = FolderCategories[0];
                else
                    LoadFolderIndex();
            }
            else
            {
                LoadScripts();
            }
        }
    }

    public bool IsScriptsTab => !_isFilesTab;

    public string SearchHint => IsFilesTab ? "搜索文件" : "搜索话术";

    /// <summary>
    /// True when the database lives outside this account's profile, i.e. other
    /// Windows accounts on this computer see the same scripts.
    /// </summary>
    public bool IsSharedData =>
        !DataLocation.SamePath(DatabaseService.AppDataDir, DataLocation.CurrentUserDirectory);

    public string FooterText => IsFilesTab
        ? $"共 {IndexedFiles.Count} 个文件"
        : $"共 {TotalScriptCount} 条话术{(IsSharedData ? " · 本机共享" : "")}";

    public string FooterHint => IsFilesTab
        ? _indexTruncated
            ? $"文件较多，仅显示前 {MaxIndexedFiles} 个"
            : "点击文件即可复制 · 右键文件夹可移除"
        : "点击复制 · 拖把手或长按排序 · ↑↓回车快选";

    // ─── Edit dialog state ──────────────────────────────────────────────

    private string _editTitle = string.Empty;
    public string EditTitle { get => _editTitle; set { _editTitle = value; OnPropertyChanged(); } }

    private string _editCategory = string.Empty;
    public string EditCategory { get => _editCategory; set { _editCategory = value; OnPropertyChanged(); } }

    private bool _isEditing;
    public bool IsEditing { get => _isEditing; set { _isEditing = value; OnPropertyChanged(); } }

    private string _editHeading = "新建话术";
    /// <summary>Dialog title: new, editing, or inserting between two rows.</summary>
    public string EditHeading { get => _editHeading; private set { _editHeading = value; OnPropertyChanged(); } }

    private string _editInsertHint = "";
    /// <summary>Where a new script will land; empty unless inserting.</summary>
    public string EditInsertHint { get => _editInsertHint; private set { _editInsertHint = value; OnPropertyChanged(); } }

    // Where "insert above/below" puts the next script; 0 means "append".
    private long _insertAnchorId;
    private bool _insertAbove;

    /// <summary>
    /// Ordered content of the script being edited, loaded into the rich editor.
    /// </summary>
    private List<ContentSegment> _editSourceSegments = [];
    public IReadOnlyList<ContentSegment> EditSourceSegments => _editSourceSegments;

    private long _editingScriptId;

    // ─── Stats ──────────────────────────────────────────────────────────

    public int TotalScriptCount => _totalScriptCount;

    private bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>
    /// Whether rows may be dragged into a new order. Search results are a
    /// filtered subset, so dropping inside them would have no clear meaning.
    /// </summary>
    public bool CanReorder => !IsSearching && !IsBatchMode;

    // ─── Batch mode state ───────────────────────────────────────────────

    private bool _isBatchMode;
    public bool IsBatchMode
    {
        get => _isBatchMode;
        set
        {
            if (_isBatchMode == value) return;
            _isBatchMode = value;
            if (!value)
                ClearBatchSelection();
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanReorder));
            UpdateBatchState();
        }
    }

    public int SelectedBatchCount => Scripts.Count(s => s.IsBatchSelected);

    public bool HasBatchSelection => SelectedBatchCount > 0;

    public string BatchSummaryText => $"已选 {SelectedBatchCount} 条";

    public void ToggleScriptSelection(Script? script)
    {
        if (script == null) return;
        script.IsBatchSelected = !script.IsBatchSelected;
        UpdateBatchState();
    }

    private void ClearBatchSelection()
    {
        foreach (var s in Scripts)
            s.IsBatchSelected = false;
    }

    private void UpdateBatchState()
    {
        OnPropertyChanged(nameof(SelectedBatchCount));
        OnPropertyChanged(nameof(HasBatchSelection));
        OnPropertyChanged(nameof(BatchSummaryText));
    }

    private void SelectAllOrNoneBatch()
    {
        if (Scripts.Count == 0) return;
        var allSelected = Scripts.All(s => s.IsBatchSelected);
        foreach (var s in Scripts)
            s.IsBatchSelected = !allSelected;
        UpdateBatchState();
    }

    private void BatchMoveCategory()
    {
        var selected = Scripts.Where(s => s.IsBatchSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("请先勾选要移动的话术");
            return;
        }

        var dialog = new Views.InputDialog(
            $"将已选 {selected.Count} 条话术移动到分类（可选择已有分类或输入新分类，留空为未分类）：",
            suggestions: EditableCategories)
        {
            Owner = Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
            return;

        var target = dialog.Result?.Trim() ?? "";
        if (target == "全部")
            target = "";

        var moved = _db.MoveScriptsToCategory(selected.Select(s => s.Id).ToList(), target);
        IsBatchMode = false;
        RefreshAll(preserveScroll: true);
        ShowToast(string.IsNullOrEmpty(target)
            ? $"已将 {moved} 条话术移至未分类"
            : $"已将 {moved} 条话术移至「{target}」");
    }

    private async void BatchExport()
    {
        var selected = Scripts.Where(s => s.IsBatchSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("请先勾选要导出的话术");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = $"导出已选 {selected.Count} 条话术",
            Filter = "QuickNote 备份包|*.qnb",
            FileName = $"话术精选_{DateTime.Now:yyyyMMdd_HHmmss}.qnb",
        };
        if (dialog.ShowDialog() != true)
            return;

        var path = dialog.FileName;
        var usedCats = selected
            .Select(s => s.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.Ordinal);

        BusyHeading = "正在导出";
        ImportStatus = $"正在打包已选的 {selected.Count} 条话术与图片…";
        IsImporting = true;
        try
        {
            var count = await Task.Run(() =>
            {
                using var db = new DatabaseService(_db.DataDirectory);
                var cats = db.ExportCategories().Where(c => usedCats.Contains(c.Name)).ToList();
                return QnbArchiveService.ExportScripts(db, selected, cats, "selection", path);
            });

            IsBatchMode = false;
            ShowToast($"已导出 {count} 条话术到：{Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsImporting = false;
        }
    }

    private void BatchDelete()
    {
        var selected = Scripts.Where(s => s.IsBatchSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("请先勾选要删除的话术");
            return;
        }

        var confirm = MessageBox.Show(
            $"确定删除已勾选的 {selected.Count} 条话术吗？\n删除前会自动备份数据库，图片文件仍保留在 images/。",
            "确认批量删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        var backup = _db.CreateSafetyBackup();
        if (backup == null)
        {
            MessageBox.Show("备份数据库失败，本次未删除任何内容。", "未删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var ids = selected.Select(s => s.Id).ToList();
        var deleted = _db.DeleteScriptsKeepingImages(ids);
        App.AppendRunInfo($"批量删除: 删除 {deleted} 条, 备份 {backup}");
        IsBatchMode = false;
        RefreshAll();
        ShowToast($"已删除 {deleted} 条话术（已自动备份）");
    }

    // ─── Commands ────────────────────────────────────────────────────────

    public ICommand CopyScriptCommand { get; }
    public ICommand AddScriptCommand { get; }
    public ICommand InsertAboveCommand { get; }
    public ICommand InsertBelowCommand { get; }
    public ICommand EditScriptCommand { get; }
    public ICommand DeleteScriptCommand { get; }
    public ICommand CancelEditCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ImportCommand { get; }

    /// <summary>Finds same-text scripts inside a category and removes all but the newest.</summary>
    public ICommand CleanupDuplicatesCommand { get; }
    public ICommand AddCategoryCommand { get; }

    /// <summary>Shows or hides the tucked-away categories in the chip list.</summary>
    public ICommand ToggleHiddenCategoriesCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenClipboardCommand { get; }
    public ICommand CloseClipboardCommand { get; }
    public ICommand CopyClipboardItemCommand { get; }
    public ICommand ClearClipboardCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand RefreshFolderCommand { get; }
    public ICommand CopyFileCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand ToggleBatchModeCommand { get; }
    public ICommand SelectAllBatchCommand { get; }
    public ICommand BatchMoveCategoryCommand { get; }
    public ICommand BatchExportCommand { get; }
    public ICommand BatchDeleteCommand { get; }

    // ─── Constructor ────────────────────────────────────────────────────

    public MainViewModel()
    {
        _db = new DatabaseService();

        // Finish a merge started from the settings dialog before anything is
        // read, so the shared database already holds both accounts' scripts.
        ApplyPendingImport();

        CopyScriptCommand = new RelayCommand(obj => CopyScript(obj as Script));
        AddScriptCommand = new RelayCommand(AddScript);
        InsertAboveCommand = new RelayCommand(obj => StartInsert(obj as Script, above: true));
        InsertBelowCommand = new RelayCommand(obj => StartInsert(obj as Script, above: false));
        EditScriptCommand = new RelayCommand(obj => EditScript(obj as Script));
        DeleteScriptCommand = new RelayCommand(obj => DeleteScript(obj as Script));
        CancelEditCommand = new RelayCommand(CancelEdit);
        ExportCommand = new RelayCommand(Export);
        CleanupDuplicatesCommand = new RelayCommand(_ => CleanupDuplicates());
        ImportCommand = new RelayCommand(Import);
        AddCategoryCommand = new RelayCommand(AddCategory);
        ToggleHiddenCategoriesCommand = new RelayCommand(_ => ShowHiddenCategories = !ShowHiddenCategories);
        RefreshCommand = new RelayCommand(_ => RefreshAll());
        OpenClipboardCommand = new RelayCommand(() => IsClipboardOpen = true);
        CloseClipboardCommand = new RelayCommand(() => IsClipboardOpen = false);
        CopyClipboardItemCommand = new RelayCommand(obj => CopyClipboardEntry(obj as ClipboardEntry));
        ClearClipboardCommand = new RelayCommand(ClearClipboardHistory);
        AddFolderCommand = new RelayCommand(AddFolder);
        RemoveFolderCommand = new RelayCommand(obj => RemoveFolder(obj as FolderCategory));
        RefreshFolderCommand = new RelayCommand(LoadFolderIndex);
        CopyFileCommand = new RelayCommand(obj => CopyFile(obj as IndexedFile));
        OpenSettingsCommand = new RelayCommand(_ => OpenSettings());
        ToggleBatchModeCommand = new RelayCommand(_ => IsBatchMode = !IsBatchMode);
        SelectAllBatchCommand = new RelayCommand(_ => SelectAllOrNoneBatch());
        BatchMoveCategoryCommand = new RelayCommand(_ => BatchMoveCategory());
        BatchExportCommand = new RelayCommand(_ => BatchExport());
        BatchDeleteCommand = new RelayCommand(_ => BatchDelete());

        // Clipboard history loads only when the panel is opened.
        RefreshAll();
        LoadFolderCategories();

        // Several Windows accounts can share one database; poll the file for
        // commits from another process so the list does not go stale.
        _dataVersion = CurrentDataVersion();
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _refreshTimer.Tick += (_, _) => CheckForExternalChanges();
        _refreshTimer.Start();

        StartImageSweep();
    }

    // ─── Stored image format sweep ──────────────────────────────────────

    private CancellationTokenSource? _imageSweepCts;

    /// <summary>
    /// Convert the WebP pictures that were stored before images were identified
    /// by content, and fix the files the old extension-based store mislabelled.
    /// Runs once on a background thread and records completion in Meta so
    /// subsequent startups skip scanning every file in images/.
    /// </summary>
    private void StartImageSweep()
    {
        if (_db.HasCompletedImageSweep())
            return;

        _imageSweepCts = new CancellationTokenSource();
        var token = _imageSweepCts.Token;
        var dispatcher = Application.Current?.Dispatcher;

        _ = Task.Run(() =>
        {
            try
            {
                using var sweepDb = new DatabaseService(_db.DataDirectory);
                var totalChanged = 0;
                while (!token.IsCancellationRequested)
                {
                    var done = sweepDb.SweepStoredImages(64, out var changed);
                    totalChanged += changed;
                    if (done)
                        break;
                }

                if (token.IsCancellationRequested)
                    return;

                sweepDb.MarkImageSweepCompleted();

                if (totalChanged > 0)
                {
                    App.AppendRunInfo($"images: 转成 PNG / 改名 {totalChanged} 张");
                    dispatcher?.BeginInvoke(() =>
                    {
                        ShowToast($"已把 {totalChanged} 张图片转成 PNG，现在粘贴到任何软件都能带上图");
                        _dataVersion = -1;
                    });
                }
            }
            catch (Exception)
            {
                // A sweep that cannot finish is not worth an error dialog.
            }
        }, token);
    }

    private void StopImageSweep()
    {
        _imageSweepCts?.Cancel();
        _imageSweepCts?.Dispose();
        _imageSweepCts = null;
    }

    private readonly DispatcherTimer _refreshTimer;
    private long _dataVersion;

    // ─── Data loading ───────────────────────────────────────────────────

    /// <summary>
    /// Raised around a reload that should keep the scroll position, so the view
    /// can put the list back where the user left it.
    /// </summary>
    public event EventHandler? ScriptsReloading;
    public event EventHandler? ScriptsReloaded;

    public void RefreshAll(bool preserveScroll = false)
    {
        LoadCategories();
        LoadScripts(preserveScroll);
    }

    /// <summary>
    /// Merges the stored categories into the chip list. Clearing the list would
    /// reset the chip selection (and reload the list) every time a script is
    /// saved, so entries are added, moved and removed in place instead.
    /// </summary>
    private void LoadCategories()
    {
        var marks = _db.GetCategoryMarks();
        var all = _db.GetAllCategories();

        _hiddenCategoryCount = all.Count(name =>
            marks.TryGetValue(name, out var mark) && mark.Hidden);
        OnPropertyChanged(nameof(HasHiddenCategories));
        OnPropertyChanged(nameof(HiddenToggleText));

        var names = new List<string> { "全部" };
        foreach (var name in all)
        {
            // A tucked-away category only shows while the toggle is on, dimmed,
            // so it can be found and marked again.
            var hidden = marks.TryGetValue(name, out var mark) && mark.Hidden;
            if (!hidden || _showHiddenCategories)
                names.Add(name);
        }

        // Keep the chip objects that already exist: replacing them would drop
        // the ListBox selection for a moment and make the brushes flicker.
        var existing = new Dictionary<string, CategoryChip>(StringComparer.Ordinal);
        foreach (var chip in Categories)
            existing[chip.Name] = chip;
        var target = new List<CategoryChip>(names.Count);
        foreach (var name in names)
            target.Add(existing.TryGetValue(name, out var chip) ? chip : new CategoryChip(name));

        for (var i = 0; i < target.Count; i++)
        {
            if (i >= Categories.Count)
                Categories.Add(target[i]);
            else if (!ReferenceEquals(Categories[i], target[i]))
                Categories[i] = target[i];
        }

        while (Categories.Count > target.Count)
            Categories.RemoveAt(Categories.Count - 1);

        foreach (var chip in Categories)
        {
            var mark = marks.GetValueOrDefault(chip.Name);
            chip.Color = mark?.Color ?? "";
            chip.StartsSection = mark?.StartsSection ?? false;
            chip.IsHidden = mark?.Hidden ?? false;
        }

        // Sync EditableCategories (real categories only, never "全部").
        EditableCategories.Clear();
        foreach (var name in all)
            EditableCategories.Add(name);
    }

    private void LoadScripts(bool preserveScroll = false)
    {
        if (preserveScroll)
            ScriptsReloading?.Invoke(this, EventArgs.Empty);

        _totalScriptCount = IsSearching
            ? _db.CountSearchScripts(SearchText)
            : _db.CountScripts(SelectedCategory);

        _renderedCount = 0;
        Scripts.Clear();
        LoadMoreScripts();
        OnPropertyChanged(nameof(TotalScriptCount));
        OnPropertyChanged(nameof(CanReorder));
        UpdateFooter();

        if (preserveScroll)
            ScriptsReloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Data version of the database file. It changes when another QuickNote
    /// window (another Windows account) commits, which is the signal to reload.
    /// </summary>
    private long CurrentDataVersion()
    {
        try
        {
            return _db.GetDataVersion();
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void CheckForExternalChanges()
    {
        // Never pull the list out from under an open editor or a running import.
        if (IsEditing || IsImporting)
            return;

        long version;
        try
        {
            version = _db.GetDataVersion();
        }
        catch (Exception)
        {
            return;
        }

        if (version == _dataVersion)
            return;

        _dataVersion = version;
        RefreshAll(preserveScroll: true);
    }

    private void UpdateFooter()
    {
        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(FooterHint));
    }

    public void LoadMoreScripts()
    {
        if (_renderedCount >= _totalScriptCount)
            return;

        var page = IsSearching
            ? _db.SearchScriptsPage(SearchText, _renderedCount, PageSize)
            : _db.GetScriptsPage(SelectedCategory, _renderedCount, PageSize);

        foreach (var s in page)
            Scripts.Add(s);
        _renderedCount = Scripts.Count;
    }

    /// <summary>
    /// Moves a script to a new index in the visible list and stores that order.
    /// </summary>
    public void ReorderScript(Script script, int newIndex)
    {
        var oldIndex = Scripts.IndexOf(script);
        if (oldIndex < 0 || newIndex < 0 || newIndex >= Scripts.Count || oldIndex == newIndex)
            return;

        // Remove + insert rather than Move: ItemsControl regenerates the rows
        // reliably, and a reorder happens at most once per drag.
        Scripts.RemoveAt(oldIndex);
        Scripts.Insert(newIndex, script);

        var before = newIndex > 0 ? Scripts[newIndex - 1] : null;
        var after = newIndex + 1 < Scripts.Count ? Scripts[newIndex + 1] : null;

        try
        {
            _db.MoveScript(script.Id, before?.Id, after?.Id);
        }
        catch (Exception ex)
        {
            ShowToast($"排序没能保存：{ex.Message}");
            RefreshAll();
        }
    }

    // ─── Anti-flood: throttle clipboard operations ──────────────────────

    private DateTime _lastCopyTime = DateTime.MinValue;
    private const int MinCopyIntervalMs = 800; // minimum 800ms between copies

    // ─── Actions ────────────────────────────────────────────────────────

    private void CopyScript(Script? script)
    {
        if (script == null) return;

        // Rate limit: prevent rapid-fire copies that could trigger behavioral detection
        var now = DateTime.Now;
        if ((now - _lastCopyTime).TotalMilliseconds < MinCopyIntervalMs)
        {
            ShowToast("操作太快啦，请稍等一下");
            return;
        }
        _lastCopyTime = now;

        try
        {
            // Segments carry the authored order, so the paste comes out as the
            // same text/image sequence the script was written in.
            var segments = script.SegmentsList;
            var result = RichClipboardService.Copy(segments);

            // Record the copy together with its segments: this is the only thing
            // that fills the history panel, and text alone would lose the images.
            RecordCopy(result.PlainText, result.CopiedSegments.Count > 0 ? result.CopiedSegments : null);

            var what = result switch
            {
                { IsRich: true, HasText: true } => $"文字 + {result.ImageCount} 张图片",
                { IsRich: true } => $"{result.ImageCount} 张图片",
                _ => "文字",
            };
            var name = string.IsNullOrWhiteSpace(script.Title) ? "话术" : script.Title;
            var lost = result.MissingImageCount > 0
                ? $"，{result.MissingImageCount} 张图片文件已丢失"
                : "";
            var odd = result.UndecodableImageCount > 0
                ? $"，{result.UndecodableImageCount} 张是 HEIC/AVIF，部分软件可能收不到"
                : "";
            ShowToast($"已复制「{name}」（{what}{lost}{odd}）");
        }
        catch (Exception ex)
        {
            // A rich payload can fail (another process grabs the clipboard at
            // that moment). Never leave the user with nothing.
            if (CopyTextOnly(script.CopyText))
                ShowToast($"图文复制失败，已只复制文字：{ex.Message}");
            else
                ShowToast($"复制失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Puts plain text on the clipboard. Used when a rich payload was refused,
    /// and for history rows that never carried pictures.
    /// </summary>
    private bool CopyTextOnly(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Files a copy QuickNote just made in the clipboard history, together with
    /// its ordered segments so the row can put the pictures back later.
    /// </summary>
    private void RecordCopy(string content, IReadOnlyList<ContentSegment>? segments)
    {
        if (string.IsNullOrWhiteSpace(content) && segments == null)
            return;

        var stored = content.Length > MaxClipboardChars ? content[..MaxClipboardChars] : content;

        try
        {
            _db.AddClipboardEntry(stored, segments);
            LoadClipboardHistory();
        }
        catch
        {
            // A failed history write must never interrupt a copy.
        }
    }

    // ─── Clipboard history actions ──────────────────────────────────────

    public void LoadClipboardHistory()
    {
        ClipboardHistory.Clear();
        foreach (var entry in _db.GetClipboardEntries())
            ClipboardHistory.Add(entry);
    }

    private void CopyClipboardEntry(ClipboardEntry? entry)
    {
        if (entry == null) return;

        try
        {
            // A row that was copied with pictures replays them, in order.
            if (entry.HasImages)
            {
                var segments = entry.SegmentsList;
                var result = RichClipboardService.Copy(segments);
                RecordCopy(entry.Content, segments);
                ShowToast(result.IsRich
                    ? $"已复制（{result.ImageCount} 张图片）"
                    : "已复制文字（原图片文件已丢失）");
                return;
            }

            Clipboard.SetText(entry.Content);
            RecordCopy(entry.Content, null);
            ShowToast("已复制到剪切板");
        }
        catch (Exception ex)
        {
            if (CopyTextOnly(entry.Content))
                ShowToast($"图文复制失败，已只复制文字：{ex.Message}");
            else
                ShowToast($"复制失败：{ex.Message}");
        }
    }

    private void ClearClipboardHistory()
    {
        if (ClipboardHistory.Count == 0) return;

        var result = MessageBox.Show(
            "确定清空剪切板历史吗？",
            "确认清空",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        _db.ClearClipboardHistory();
        ClipboardHistory.Clear();
        ShowToast("已清空剪切板历史");
    }

    // ─── File tab actions ───────────────────────────────────────────────

    private void LoadFolderCategories()
    {
        FolderCategories.Clear();
        foreach (var folder in _db.GetFolderCategories())
            FolderCategories.Add(folder);

        if (SelectedFolderCategory == null && FolderCategories.Count > 0)
            SelectedFolderCategory = FolderCategories[0];
    }

    private async void LoadFolderIndex()
    {
        _indexCts?.Cancel();
        var cts = new CancellationTokenSource();
        _indexCts = cts;

        IndexedFiles.Clear();
        _indexedFiles = [];
        _indexTruncated = false;
        UpdateFooter();

        var folder = SelectedFolderCategory;
        if (folder == null) return;

        List<IndexedFile> files;
        try
        {
            var path = folder.Path;
            files = await Task.Run(() => IndexFolder(path, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            ShowToast($"文件夹索引失败：{ex.Message}");
            return;
        }

        if (cts.IsCancellationRequested) return;
        _indexedFiles = files;
        _indexTruncated = files.Count >= MaxIndexedFiles;
        FilterFiles();
    }

    /// <summary>
    /// Lists the files directly inside the folder (subfolders are not walked).
    /// </summary>
    private static List<IndexedFile> IndexFolder(string path, CancellationToken token)
    {
        var list = new List<IndexedFile>();
        if (!Directory.Exists(path)) return list;

        var dir = new DirectoryInfo(path);
        foreach (var file in dir.EnumerateFiles())
        {
            token.ThrowIfCancellationRequested();
            if (list.Count >= MaxIndexedFiles)
                break;
            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                continue;

            list.Add(new IndexedFile
            {
                Name = file.Name,
                FullPath = file.FullName,
                Size = file.Length,
                ModifiedAt = file.LastWriteTime,
            });
        }

        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }

    private void FilterFiles()
    {
        var keyword = SearchText.Trim();
        var filtered = keyword.Length == 0
            ? _indexedFiles
            : _indexedFiles
                .Where(f => f.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                .ToList();

        IndexedFiles.Clear();
        foreach (var file in filtered)
            IndexedFiles.Add(file);
        UpdateFooter();
    }

    private void AddFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择要添加的文件分类文件夹",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };

        var owner = new Win32Window(Application.Current.MainWindow);
        if (dialog.ShowDialog(owner) != System.Windows.Forms.DialogResult.OK) return;

        var path = dialog.SelectedPath;
        if (string.IsNullOrWhiteSpace(path)) return;

        if (FolderCategories.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            ShowToast("该文件夹已在列表中");
            return;
        }

        var name = Path.GetFileName(
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name)) name = path;

        var folder = _db.InsertFolderCategory(name, path, FolderCategories.Count);
        FolderCategories.Add(folder);
        SelectedFolderCategory = folder;
        ShowToast($"已添加文件夹：{name}");
    }

    private void RemoveFolder(FolderCategory? folder)
    {
        if (folder == null) return;

        var result = MessageBox.Show(
            $"确定从列表移除文件夹「{folder.Name}」吗？\n不会删除磁盘上的文件。",
            "确认移除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        _db.DeleteFolderCategory(folder.Id);
        FolderCategories.Remove(folder);
        if (ReferenceEquals(SelectedFolderCategory, folder))
            SelectedFolderCategory = FolderCategories.FirstOrDefault();
        ShowToast("已移除文件夹");
    }

    private void CopyFile(IndexedFile? file)
    {
        if (file == null) return;

        if (!File.Exists(file.FullPath))
        {
            ShowToast("文件不存在，可能已被移动或删除");
            LoadFolderIndex();
            return;
        }

        var now = DateTime.Now;
        if ((now - _lastCopyTime).TotalMilliseconds < MinCopyIntervalMs)
        {
            ShowToast("操作太快啦，请稍等一下");
            return;
        }
        _lastCopyTime = now;

        try
        {
            // FileDrop lets the user paste the file straight into a chat window.
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, new[] { file.FullPath });
            Clipboard.SetDataObject(data, true);
            ShowToast($"已复制文件：{file.Name}");
        }
        catch (Exception ex)
        {
            ShowToast($"复制失败：{ex.Message}");
        }
    }

    private sealed class Win32Window : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; }

        public Win32Window(Window window) =>
            Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
    }

    private void AddScript()
    {
        EditTitle = string.Empty;
        EditCategory = SelectedCategory == "全部" ? "" : SelectedCategory;
        _editSourceSegments = [];
        _editingScriptId = 0;
        _insertAnchorId = 0;
        EditHeading = "新建话术";
        EditInsertHint = "";
        IsEditing = true;
    }

    private void EditScript(Script? script)
    {
        if (script == null) return;
        EditTitle = script.Title;
        EditCategory = script.Category;
        _editSourceSegments = script.SegmentsList.ToList();
        _editingScriptId = script.Id;
        _insertAnchorId = 0;
        EditHeading = "编辑话术";
        EditInsertHint = "";
        IsEditing = true;
    }

    /// <summary>
    /// Opens an empty editor that will be saved directly above or below
    /// <paramref name="anchor"/> instead of at the end of the list.
    /// </summary>
    private void StartInsert(Script? anchor, bool above)
    {
        if (anchor == null) return;

        EditTitle = string.Empty;
        EditCategory = anchor.Category;
        _editSourceSegments = [];
        _editingScriptId = 0;
        _insertAnchorId = anchor.Id;
        _insertAbove = above;

        var name = !string.IsNullOrWhiteSpace(anchor.Title) ? anchor.Title : anchor.Preview;
        var where = string.IsNullOrWhiteSpace(name) ? "该话术" : $"「{Shorten(name, 14)}」";
        EditHeading = "插入话术";
        EditInsertHint = $"将插入到{where}{(above ? "上方" : "下方")}";
        IsEditing = true;
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// Persists the ordered text/image items produced by the rich editor.
    /// </summary>
    public void SaveEdit(IReadOnlyList<EditContentItem> items)
    {
        var hasContent = items.Any(i => i.IsImage ? i.Image != null : !string.IsNullOrWhiteSpace(i.Text));
        if (string.IsNullOrWhiteSpace(EditTitle) && !hasContent)
        {
            ShowToast("标题和内容不能都为空");
            return;
        }

        var storedNames = new List<string>();
        var newFiles = new List<string>();
        var segments = new List<ContentSegment>();
        var textParts = new List<string>();

        try
        {
            foreach (var item in items)
            {
                if (item.IsImage)
                {
                    var img = item.Image;
                    if (img == null) continue;

                    var name = img.StoredFileName;
                    if (string.IsNullOrEmpty(name))
                    {
                        if (string.IsNullOrEmpty(img.SourcePath) || !File.Exists(img.SourcePath))
                            continue;
                        name = _db.StoreImage(img.SourcePath);
                        newFiles.Add(name);
                    }

                    if (!storedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                        storedNames.Add(name);
                    segments.Add(ContentSegment.Image(name));
                }
                else if (!string.IsNullOrWhiteSpace(item.Text))
                {
                    segments.Add(ContentSegment.Text(item.Text));
                    textParts.Add(item.Text);
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var file in newFiles)
                _db.RemoveImage(file);
            ShowToast($"图片保存失败：{ex.Message}");
            return;
        }

        var content = string.Join("\n", textParts).Trim();
        var imageJson = JsonSerializer.Serialize(storedNames);
        var segmentsJson = JsonSerializer.Serialize(segments);

        var isNew = _editingScriptId == 0;
        var anchorId = _insertAnchorId;
        var above = _insertAbove;
        Script? inserted = null;

        var normalizedCategory = EditCategory.Trim();
        if (normalizedCategory == "全部")
            normalizedCategory = "";

        try
        {
            if (isNew)
            {
                inserted = new Script
                {
                    Title = EditTitle.Trim(),
                    Content = content,
                    Category = normalizedCategory,
                    ImagePaths = imageJson,
                    Segments = segmentsJson,
                };

                if (anchorId != 0)
                {
                    // Slot it between the rows around the one the user picked.
                    _db.InsertScriptNear(inserted, anchorId, above);
                }
                else
                {
                    inserted.SortOrder = _db.NextSortOrder();
                    _db.InsertScript(inserted);
                }
            }
            else
            {
                var existing = _db.GetScript(_editingScriptId);
                if (existing != null)
                {
                    var obsolete = existing.ImageFileNames
                        .Except(storedNames, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    existing.Title = EditTitle.Trim();
                    existing.Content = content;
                    existing.Category = normalizedCategory;
                    existing.ImagePaths = imageJson;
                    existing.Segments = segmentsJson;
                    _db.UpdateScript(existing);
                    foreach (var name in obsolete)
                        _db.RemoveImage(name);
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var file in newFiles)
                _db.RemoveImage(file);
            ShowToast($"保存失败：{ex.Message}");
            return;
        }

        IsEditing = false;
        _insertAnchorId = 0;

        // Keep the chip list current without clearing the selected category.
        LoadCategories();

        if (inserted != null && TryShowInserted(inserted, anchorId, above))
            ShowToast(anchorId != 0 ? "已插入" : "已保存");
        else
        {
            RefreshAll();
            ShowToast(isNew ? "已保存" : "已更新");
        }
    }

    /// <summary>
    /// Puts a saved script straight into the list on screen instead of
    /// reloading from page one. Only safe while the loaded page is contiguous
    /// with the database order, which is why a search or a category mismatch
    /// falls back to a normal reload.
    /// </summary>
    private bool TryShowInserted(Script script, long anchorId, bool above)
    {
        if (IsSearching)
            return false;

        var category = SelectedCategory;
        if (!string.IsNullOrEmpty(category) && category != "全部" &&
            !string.Equals(script.Category, category, StringComparison.Ordinal))
            return false;

        if (anchorId == 0)
        {
            // Appending is only visually correct once every row is loaded.
            if (_renderedCount < _totalScriptCount)
                return false;

            Scripts.Add(script);
        }
        else
        {
            var anchorIndex = -1;
            for (var i = 0; i < Scripts.Count; i++)
            {
                if (Scripts[i].Id == anchorId)
                {
                    anchorIndex = i;
                    break;
                }
            }
            if (anchorIndex < 0)
                return false;

            Scripts.Insert(above ? anchorIndex : anchorIndex + 1, script);
        }

        _totalScriptCount++;
        _renderedCount = Scripts.Count;
        OnPropertyChanged(nameof(TotalScriptCount));
        UpdateFooter();
        return true;
    }

    private void CancelEdit()
    {
        IsEditing = false;
    }

    private void DeleteScript(Script? script)
    {
        if (script == null) return;

        var result = MessageBox.Show(
            $"确定要删除话术「{script.Title}」吗？",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            _db.DeleteScript(script.Id);
            if (SelectedScript == script)
                SelectedScript = null;
            RefreshAll();
            ShowToast("已删除");
        }
    }

    private async void Export()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出全部话术",
            Filter = "QuickNote 备份包|*.qnb|JSON 文件（兼容旧版）|*.json",
            FileName = $"话术备份_{DateTime.Now:yyyyMMdd_HHmmss}.qnb",
        };

        if (dialog.ShowDialog() != true)
            return;

        var path = dialog.FileName;
        var isJson = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase);

        BusyHeading = "正在导出";
        ImportStatus = "正在打包话术与图片，请稍候…";
        IsImporting = true;
        try
        {
            var count = await Task.Run(() =>
            {
                using var db = new DatabaseService(_db.DataDirectory);
                if (isJson)
                {
                    db.ExportToJson(path);
                    return db.GetAllScripts().Count;
                }
                return QnbArchiveService.ExportAll(db, path);
            });

            ShowToast($"已导出 {count} 条话术到：{Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsImporting = false;
        }
    }

    public async void ExportCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category) || category == "全部")
            return;

        var safeName = string.Concat(category.Split(Path.GetInvalidFileNameChars()));
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "分类备份";

        var dialog = new SaveFileDialog
        {
            Title = $"导出分类「{category}」",
            Filter = "QuickNote 备份包|*.qnb",
            FileName = $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.qnb",
        };

        if (dialog.ShowDialog() != true)
            return;

        var path = dialog.FileName;
        BusyHeading = "正在导出";
        ImportStatus = $"正在打包分类「{category}」的话术与图片…";
        IsImporting = true;
        try
        {
            var count = await Task.Run(() =>
            {
                using var db = new DatabaseService(_db.DataDirectory);
                return QnbArchiveService.ExportCategory(db, category, path);
            });

            ShowToast($"已导出分类「{category}」共 {count} 条话术");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsImporting = false;
        }
    }

    /// <summary>
    /// Removes same-text scripts inside a category, keeping the newest member
    /// of every group.
    ///
    /// Deliberately conservative: the database is copied into backups/ before
    /// anything is deleted and the delete is refused when that copy fails, the
    /// rows go in one transaction, and the image files are never touched - two
    /// "duplicates" can carry different pictures, and a missing picture cannot
    /// be recovered from a database backup.
    /// </summary>
    private void CleanupDuplicates()
    {
        if (IsEditing || IsImporting)
        {
            ShowToast("先完成当前编辑或导入，再清理重复");
            return;
        }

        List<DuplicateGroup> groups;
        try
        {
            groups = DuplicateScripts.Find(_db.GetAllScripts());
        }
        catch (Exception ex)
        {
            MessageBox.Show($"读取话术失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        if (groups.Count == 0)
        {
            ShowToast("没有发现重复话术");
            return;
        }

        var dialog = new Views.DuplicateCleanupDialog(groups)
        {
            Owner = Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true)
            return;

        var backup = _db.CreateSafetyBackup();
        if (backup == null)
        {
            MessageBox.Show(
                "备份数据库失败，这次没有删除任何内容。\n如果数据在共享盘上，先确认文件夹有写权限，或者把「数据位置」换到本地再试。",
                "未删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var ids = groups.SelectMany(g => g.Extra).Select(s => s.Id).ToList();
        try
        {
            _db.RunInTransaction(() =>
            {
                foreach (var id in ids)
                    _db.DeleteScriptKeepingImages(id);
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除失败：{ex.Message}\n删除前的备份在：{backup}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshAll();
            return;
        }

        App.AppendRunInfo($"重复清理: 删除 {ids.Count} 条, 备份 {backup}");
        ShowToast($"已删除 {ids.Count} 条重复话术，图片文件都还在 images/");
        RefreshAll();
    }

    private bool _isImporting;
    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            _isImporting = value;
            OnPropertyChanged();
        }
    }

    private string _busyHeading = "正在导入";
    public string BusyHeading
    {
        get => _busyHeading;
        private set
        {
            _busyHeading = value;
            OnPropertyChanged();
        }
    }

    private string _importStatus = string.Empty;
    public string ImportStatus
    {
        get => _importStatus;
        private set
        {
            _importStatus = value;
            OnPropertyChanged();
        }
    }

    private async void Import()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入话术",
            Filter = "所有支持的文件|*.qnb;*.json;*.ebf;*.ebk;*.db;*.sqlite;*.sqlite3;*.xlsx|QuickNote 备份包|*.qnb|JSON 文件|*.json|易歪歪备份|*.ebf;*.ebk;*.db;*.sqlite;*.sqlite3|Excel 文件|*.xlsx|所有文件|*.*",
        };

        if (dialog.ShowDialog() != true) return;

        var path = dialog.FileName;
        var ext = Path.GetExtension(path).ToLowerInvariant();

        BusyHeading = "正在导入";
        ImportStatus = "正在导入话术，请稍候…";
        IsImporting = true;
        try
        {
            // Import runs on a pooled thread with its own connection so thousands
            // of inserts and image copies do not freeze the UI thread.
            var (count, skipped) = await Task.Run(() =>
            {
                using var db = new DatabaseService(_db.DataDirectory);
                var yyb = new YybImportService(db);
                int imported;
                var skippedCount = 0;
                if (ext == ".qnb" || QnbArchiveService.IsQnbArchive(path))
                {
                    imported = QnbArchiveService.Import(db, path, skipDuplicates: true, out skippedCount);
                }
                else
                {
                    imported = ext switch
                    {
                        ".json" => db.ImportFromJson(path),
                        // .ebf and .ebk are the same packed backup under different
                        // names; ImportBackup decides from the bytes, so a renamed
                        // or extensionless copy still imports.
                        ".ebf" or ".ebk" or ".db" or ".sqlite" or ".sqlite3" => yyb.ImportBackup(path),
                        ".xlsx" => yyb.ImportFromExcel(path),
                        ".xls" => throw new NotSupportedException(
                            "暂不支持旧版 .xls，请在 Excel 中另存为 .xlsx 后再导入。"),
                        // Anything else: let the content decide. A backup renamed
                        // to .zip, or a database with no extension, still imports.
                        _ => yyb.ImportBackup(path),
                    };
                }

                // Imported rows carry the source file's numbering, which would
                // leave no room to insert between them later.
                db.NormalizeSortOrders();
                return (imported, skippedCount);
            });

            RefreshAll();
            var note = ext == ".xlsx"
                ? "（Excel 不含图片）"
                : skipped > 0
                    ? $"（已自动跳过 {skipped} 条重复）"
                    : "";
            ShowToast($"已导入 {count} 条话术{note}");
        }
        catch (NotSupportedException ex)
        {
            MessageBox.Show(ex.Message, "无法导入", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsImporting = false;
        }
    }

    private void AddCategory()
    {
        var dialog = new Views.InputDialog("请输入新分类名称：");
        dialog.Owner = Application.Current.MainWindow;
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.Result))
        {
            if (Categories.All(c => c.Name != dialog.Result))
                Categories.Add(new CategoryChip(dialog.Result));
            SelectedCategory = dialog.Result;
        }
    }

    /// <summary>
    /// Moves a category to the slot the pointer was dropped on. Indexes count
    /// the 全部 chip; the stored order does not have it, so everything below is
    /// shifted by one.
    ///
    /// The divider travels with the chip that carries it: a chip marked as a
    /// section start keeps that mark when it moves, which is what makes the
    /// reordered list look the way the drop showed it.
    /// </summary>
    public void MoveCategory(CategoryChip? chip, int dropIndex)
    {
        if (chip == null || chip.Name == "全部")
            return;

        var order = Categories.Where(c => c.Name != "全部").Select(c => c.Name).ToList();
        var from = order.IndexOf(chip.Name);
        if (from < 0)
            return;

        var insert = Math.Clamp(dropIndex - 1, 0, order.Count);
        if (insert > from)
            insert--;   // the slot the chip vacates

        if (insert == from)
            return;

        order.RemoveAt(from);
        order.Insert(Math.Clamp(insert, 0, order.Count), chip.Name);

        _db.SaveCategoryOrder(order);
        LoadCategories();
    }

    /// <summary>
    /// Raised after a category's marks are written. The chip list regenerates
    /// its containers on it: a mark change touches no binding the layout
    /// depends on, and regenerating is the one sure way to get the divider laid
    /// out again instead of waiting for an unrelated change.
    /// </summary>
    public event EventHandler<CategoryChip?>? CategoryMarksChanged;

    /// <summary>
    /// Opens the marker dialog for one category: colour, section divider and
    /// its place in the list.
    ///
    /// A move is applied to the whole list because a slot only means something
    /// relative to the others; colour and divider are stored per name, so they
    /// survive the category being renamed with its last script.
    /// </summary>
    public void EditCategoryStyle(CategoryChip? chip)
    {
        // 全部 is a pseudo chip: there is no category to mark.
        if (chip == null || chip.Name == "全部")
            return;

        var order = Categories.Where(c => c.Name != "全部").Select(c => c.Name).ToList();
        var index = order.IndexOf(chip.Name);
        if (index < 0)
            return;

        var dialog = new Views.CategoryStyleDialog(
            chip.Name, chip.Color, chip.StartsSection, chip.IsHidden,
            canMoveUp: index > 0,
            canMoveDown: index < order.Count - 1,
            otherCategories: EditableCategories)
        {
            Owner = Application.Current.MainWindow,
        };

        if (dialog.ShowDialog() != true)
            return;

        switch (dialog.Action)
        {
            case Views.CategoryDialogAction.RenameOrMerge:
            {
                var target = dialog.TargetCategoryName.Trim();
                var existed = EditableCategories.Contains(target);
                var moved = _db.RenameOrMergeCategory(chip.Name, target);
                if (SelectedCategory == chip.Name)
                    _selectedCategory = target;
                RefreshAll();
                OnPropertyChanged(nameof(SelectedCategory));
                CategoryMarksChanged?.Invoke(this, Categories.FirstOrDefault(c => c.Name == target));
                ShowToast(existed
                    ? $"已将「{chip.Name}」的 {moved} 条话术合并到「{target}」"
                    : $"已重命名为「{target}」（更新 {moved} 条话术）");
                return;
            }
            case Views.CategoryDialogAction.DeleteUncategorize:
            {
                var count = _db.DeleteCategory(chip.Name, deleteScripts: false);
                if (SelectedCategory == chip.Name)
                    _selectedCategory = "全部";
                RefreshAll();
                OnPropertyChanged(nameof(SelectedCategory));
                CategoryMarksChanged?.Invoke(this, null);
                ShowToast($"已删除分类「{chip.Name}」，{count} 条话术已移至未分类");
                return;
            }
            case Views.CategoryDialogAction.DeleteWithScripts:
            {
                var backup = _db.CreateSafetyBackup();
                if (backup == null)
                {
                    MessageBox.Show(
                        "备份数据库失败，本次未删除任何内容。",
                        "未删除", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var count = _db.DeleteCategory(chip.Name, deleteScripts: true);
                App.AppendRunInfo($"删除分类「{chip.Name}」及 {count} 条话术, 备份 {backup}");
                if (SelectedCategory == chip.Name)
                    _selectedCategory = "全部";
                RefreshAll();
                OnPropertyChanged(nameof(SelectedCategory));
                CategoryMarksChanged?.Invoke(this, null);
                ShowToast($"已删除分类「{chip.Name}」及 {count} 条话术（已自动备份）");
                return;
            }
            case Views.CategoryDialogAction.ExportCategory:
            {
                ExportCategory(chip.Name);
                return;
            }
        }

        _db.SaveCategoryMark(chip.Name, dialog.SelectedColor, dialog.StartsSection, dialog.IsHidden);

        // Hiding the category you are looking at would leave the list showing
        // scripts whose chip no longer exists; go back to everything instead.
        if (dialog.IsHidden && SelectedCategory == chip.Name)
            SelectedCategory = "全部";

        if (dialog.Move != Views.CategoryMove.None)
        {
            var target = dialog.Move == Views.CategoryMove.Up ? index - 1 : index + 1;
            if (target >= 0 && target < order.Count)
            {
                (order[index], order[target]) = (order[target], order[index]);
                _db.SaveCategoryOrder(order);
            }
        }

        LoadCategories();

        // Notify the view so a newly sectioned chip scrolls into view immediately.
        CategoryMarksChanged?.Invoke(this, Categories.FirstOrDefault(c => c.Name == chip.Name));

        var marks = new List<string>();
        if (!string.IsNullOrEmpty(dialog.SelectedColor)) marks.Add("颜色");
        if (dialog.StartsSection) marks.Add("隔断");
        if (dialog.IsHidden) marks.Add("收纳");
        ShowToast(marks.Count > 0
            ? $"已保存「{chip.Name}」：{string.Join(" / ", marks)}"
            : $"已清除「{chip.Name}」的标记");
    }

    // ─── Data location (shared between Windows accounts) ────────────────

    /// <summary>
    /// Lets the user move the scripts to another scope: this account only,
    /// every account on the machine, or a folder they picked. Existing data is
    /// copied across (never moved), then the app restarts on the new folder.
    /// </summary>
    private void OpenSettings()
    {
        var dialog = new Views.SettingsDialog(AppSettings.Current, DatabaseService.AppDataDir)
        {
            Owner = Application.Current.MainWindow,
        };

        if (dialog.ShowDialog() != true)
            return;

        // Apply hotkey, auto-hide, theme, and density immediately without restarting.
        var settings = AppSettings.Current;
        settings.GlobalHotkey = dialog.SelectedGlobalHotkey;
        settings.AutoHideAfterCopy = dialog.SelectedAutoHideAfterCopy;
        settings.ThemeMode = dialog.SelectedThemeMode;
        settings.DensityMode = dialog.SelectedDensityMode;
        settings.Save();

        ThemeManager.Apply(settings);
        if (Application.Current?.MainWindow is MainWindow mainWin)
            mainWin.ApplyGlobalHotkey(settings.GlobalHotkey, notifyOnError: true);

        if (dialog.SelectedStartWithWindows != StartupService.IsEnabled())
        {
            if (!StartupService.TrySetEnabled(dialog.SelectedStartWithWindows, out var startupErr) &&
                !string.IsNullOrEmpty(startupErr))
            {
                ShowToast($"开机自启设置未生效：{startupErr}");
            }
        }

        if (dialog.SelectedRegisterImageViewer != ImageViewerRegistrationService.IsRegistered())
        {
            if (!ImageViewerRegistrationService.TrySetRegistered(dialog.SelectedRegisterImageViewer, out var viewerErr) &&
                !string.IsNullOrEmpty(viewerErr))
            {
                ShowToast($"看图组件注册未生效：{viewerErr}");
            }
        }

        var scope = dialog.SelectedScope;
        var custom = dialog.SelectedCustomDirectory;
        var target = scope switch
        {
            DataScope.AllUsers => DataLocation.AllUsersDirectory,
            DataScope.Custom => (custom ?? string.Empty).Trim(),
            _ => DataLocation.CurrentUserDirectory,
        };

        if (target.Length == 0)
            return;

        if (DataLocation.SamePath(target, DatabaseService.AppDataDir))
        {
            SaveDataScope(scope, custom);
            ShowToast("设置已保存");
            return;
        }

        var targetDatabase = Path.Combine(target, DatabaseService.DatabaseFileName);
        var targetHasData = File.Exists(targetDatabase);

        var merge = false;
        if (targetHasData)
        {
            var answer = MessageBox.Show(
                "目标位置已经有话术数据。\n\n" +
                "「是」把当前这份导入过去（合并）\n" +
                "「否」只使用目标位置的数据，当前这份留在原处\n" +
                "「取消」不切换",
                "目标位置已有数据",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Cancel)
                return;

            merge = answer == MessageBoxResult.Yes;
        }

        // Creating the folder and opening it up to every account has to happen
        // before anything is written, so the files inherit the permission.
        if (!DataLocation.TryPrepare(target, out var prepareError))
        {
            MessageBox.Show(
                $"无法使用这个位置：{prepareError}\n\n如果选择的是「本机所有用户共享」，请确认当前账号有权限写入。",
                "设置",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string? mergeFile = null;
        if (merge)
        {
            // Export now (the old database is still open), import on the next
            // start when the app is already pointing at the shared folder.
            try
            {
                mergeFile = Path.Combine(Path.GetTempPath(), $"QuickNote-merge-{Guid.NewGuid():N}.json");
                _db.ExportToJson(mergeFile);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出当前话术失败：{ex.Message}", "设置", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        else if (!targetHasData)
        {
            try
            {
                _db.CopyTo(target);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"复制数据失败：{ex.Message}", "设置", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }

        SaveDataScope(scope, custom, mergeFile);

        MessageBox.Show(
            "数据位置已切换，QuickNote 将重新启动。\n\n原位置的数据仍然保留，确认无误后可以自行删除。",
            "已切换",
            MessageBoxButton.OK,
            MessageBoxImage.Information);

        RestartApp();
    }

    private static void SaveDataScope(DataScope scope, string? customDirectory, string? pendingImport = null)
    {
        AppSettings.Current.DataScope = scope;
        AppSettings.Current.CustomDataDirectory = customDirectory;
        AppSettings.Current.PendingImport = pendingImport;
        AppSettings.Current.Save();
    }

    /// <summary>
    /// Imports the scripts exported when switching to a shared database that
    /// already had data. The marker is cleared before importing, so a crash
    /// mid-way cannot import the same scripts twice.
    /// </summary>
    private void ApplyPendingImport()
    {
        var path = AppSettings.Current.PendingImport;
        if (string.IsNullOrWhiteSpace(path))
            return;

        AppSettings.Current.PendingImport = null;
        AppSettings.Current.Save();

        try
        {
            if (!File.Exists(path))
                return;

            _db.ImportFromJson(path);
            _db.NormalizeSortOrders();
            File.Delete(path);
        }
        catch (Exception)
        {
            // Best effort: the exported file stays on disk for a manual import.
        }
    }

    /// <summary>
    /// Starts a second instance, which opens the new data folder, then closes
    /// this one. A debug run is hosted by dotnet, so it only shuts down.
    /// </summary>
    private static void RestartApp()
    {
        var exe = Environment.ProcessPath;
        if (exe != null &&
            !string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // The data is in place either way; the next manual start picks it up.
            }
        }

        Application.Current.Shutdown();
    }

    // ─── Toast notification ─────────────────────────────────────────────

    private string? _toastMessage;
    public string? ToastMessage
    {
        get => _toastMessage;
        set { _toastMessage = value; OnPropertyChanged(); }
    }

    private bool _showToast;
    public bool ShowToastFlag
    {
        get => _showToast;
        set { _showToast = value; OnPropertyChanged(); }
    }

    private CancellationTokenSource? _toastCts;

    public async void ShowToast(string message)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _toastCts = cts;

        ToastMessage = message;
        ShowToastFlag = true;

        try
        {
            await Task.Delay(2000, cts.Token);
            if (!cts.IsCancellationRequested)
                ShowToastFlag = false;
        }
        catch (TaskCanceledException)
        {
        }
    }

    // ─── INotifyPropertyChanged ─────────────────────────────────────────

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public void Dispose()
    {
        _refreshTimer?.Stop();
        StopImageSweep();
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _indexCts?.Cancel();
        _indexCts?.Dispose();
        _db?.Dispose();
    }
}

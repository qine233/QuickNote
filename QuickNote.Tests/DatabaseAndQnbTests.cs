using System.IO;
using System.Text.Json;
using QuickNote.Models;
using QuickNote.Services;
using Xunit;

namespace QuickNote.Tests;

public class DatabaseAndQnbTests : IDisposable
{
    private readonly string _rootDir;

    public DatabaseAndQnbTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"QuickNoteTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    [Fact]
    public void CategoryRenameMergeAndDelete_UpdatesScriptsMetaAndFts()
    {
        using var db = new DatabaseService(Path.Combine(_rootDir, "db1"));

        db.InsertScript(new Script { Title = "问候", Content = "你好", Category = "售前", SortOrder = 1000 });
        db.InsertScript(new Script { Title = "物流", Content = "已发货", Category = "售后", SortOrder = 2000 });
        db.SaveCategoryMark("售前", "#007AFF", startsSection: true, hidden: false);

        // Rename 售前 -> 咨询
        var renamed = db.RenameOrMergeCategory("售前", "咨询");
        Assert.Equal(1, renamed);
        Assert.Contains("咨询", db.GetAllCategories());
        Assert.DoesNotContain("售前", db.GetAllCategories());
        Assert.Equal("#007AFF", db.GetCategoryMarks()["咨询"].Color);
        Assert.Equal(1, db.CountSearchScripts("咨询"));

        // Merge 咨询 -> 售后
        var merged = db.RenameOrMergeCategory("咨询", "售后");
        Assert.Equal(1, merged);
        Assert.Equal(2, db.CountScripts("售后"));
        Assert.DoesNotContain("咨询", db.GetAllCategories());

        // Delete 售后 (uncategorize)
        var uncategorized = db.DeleteCategory("售后", deleteScripts: false);
        Assert.Equal(2, uncategorized);
        Assert.Empty(db.GetAllCategories());
        Assert.Equal(2, db.CountScripts("全部"));
    }

    [Fact]
    public void BatchMoveAndDelete_WorksInTransaction()
    {
        using var db = new DatabaseService(Path.Combine(_rootDir, "db2"));

        var s1 = db.InsertScript(new Script { Title = "A", Content = "内容A", Category = "旧分类", SortOrder = 1000 });
        var s2 = db.InsertScript(new Script { Title = "B", Content = "内容B", Category = "旧分类", SortOrder = 2000 });

        var moved = db.MoveScriptsToCategory([s1.Id, s2.Id], "新分类");
        Assert.Equal(2, moved);
        Assert.Equal(2, db.CountScripts("新分类"));

        var deleted = db.DeleteScriptsKeepingImages([s1.Id]);
        Assert.Equal(1, deleted);
        Assert.Equal(1, db.CountScripts("新分类"));
    }

    [Fact]
    public void QnbArchive_RoundTripsScriptsImagesAndCategoryMarksWithDeduplication()
    {
        var sourceDir = Path.Combine(_rootDir, "src");
        var targetDir = Path.Combine(_rootDir, "dst");
        var qnbPath = Path.Combine(_rootDir, "bundle.qnb");

        // Minimal valid 1x1 PNG header + bytes
        byte[] fakePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];

        using (var srcDb = new DatabaseService(sourceDir))
        {
            var img1 = srcDb.StoreImageBytes(fakePng, ".png");
            var img2 = srcDb.StoreImageBytes(fakePng, ".png"); // identical content -> deduplicated in .qnb

            srcDb.SaveCategoryMark("售后", "#FF9500", startsSection: true, hidden: false);
            srcDb.InsertScript(new Script
            {
                Title = "退换货",
                Content = "请看图",
                Category = "售后",
                ImagePaths = JsonSerializer.Serialize(new[] { img1 }),
                Segments = JsonSerializer.Serialize(new[] { ContentSegment.Text("请看图"), ContentSegment.Image(img1) }),
                SortOrder = 1000,
            });
            srcDb.InsertScript(new Script
            {
                Title = "重复图",
                Content = "同一张图",
                Category = "售后",
                ImagePaths = JsonSerializer.Serialize(new[] { img2 }),
                Segments = JsonSerializer.Serialize(new[] { ContentSegment.Image(img2), ContentSegment.Text("同一张图") }),
                SortOrder = 2000,
            });

            var exported = QnbArchiveService.ExportAll(srcDb, qnbPath);
            Assert.Equal(2, exported);
        }

        Assert.True(QnbArchiveService.IsQnbArchive(qnbPath));

        using (var dstDb = new DatabaseService(targetDir))
        {
            var imported = QnbArchiveService.Import(dstDb, qnbPath);
            Assert.Equal(2, imported);

            var scripts = dstDb.GetAllScripts();
            Assert.Equal(2, scripts.Count);
            Assert.Equal("退换货", scripts[0].Title);
            Assert.Equal(2, scripts[0].SegmentsList.Count);
            Assert.False(scripts[0].SegmentsList[0].IsImage);
            Assert.True(scripts[0].SegmentsList[1].IsImage);
            Assert.True(File.Exists(dstDb.ResolveImagePath(scripts[0].SegmentsList[1].Value)));

            var marks = dstDb.GetCategoryMarks();
            Assert.True(marks.ContainsKey("售后"));
            Assert.Equal("#FF9500", marks["售后"].Color);
            Assert.True(marks["售后"].StartsSection);

            // Re-importing with skipDuplicates=true skips both existing scripts.
            var reimported = QnbArchiveService.Import(dstDb, qnbPath, skipDuplicates: true, out var skipped);
            Assert.Equal(0, reimported);
            Assert.Equal(2, skipped);
        }
    }

    [Fact]
    public void SaveCategoryMark_ClearsDividerEvenWhenCategoryHasSortOrder()
    {
        using var db = new DatabaseService(Path.Combine(_rootDir, "db3"));
        db.InsertScript(new Script { Title = "A", Content = "内容", Category = "售前", SortOrder = 1000 });
        db.InsertScript(new Script { Title = "B", Content = "内容", Category = "售后", SortOrder = 2000 });

        // Reorder categories so SortOrder IS NOT NULL in CategoryMeta.
        db.SaveCategoryOrder(["售后", "售前"]);
        db.SaveCategoryMark("售后", "", startsSection: true, hidden: false);
        Assert.True(db.GetCategoryMarks()["售后"].StartsSection);

        // Clearing the divider must reset StartsSection=0 while preserving SortOrder.
        db.SaveCategoryMark("售后", "", startsSection: false, hidden: false);
        var marks = db.GetCategoryMarks();
        Assert.False(marks.TryGetValue("售后", out var mark) && mark.StartsSection);
        Assert.Equal(["售后", "售前"], db.GetAllCategories());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch
        {
        }
    }
}

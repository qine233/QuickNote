using QuickNote.Models;
using QuickNote.Services;
using Xunit;

namespace QuickNote.Tests;

public class DuplicateScriptsTests
{
    [Fact]
    public void Normalize_FoldsFullWidthAndCollapsesWhitespace()
    {
        var a = DuplicateScripts.Normalize("您好，订单已发出！");
        var b = DuplicateScripts.Normalize("  您好,   订单已发出!\r\n");
        Assert.Equal(a, b);
    }

    [Fact]
    public void Find_GroupsSameCategoryOnlyAndKeepsNewest()
    {
        var older = new Script
        {
            Id = 1,
            Category = "售后",
            Title = "旧版",
            Content = "您好，已为您处理",
            UpdatedAt = new DateTime(2026, 1, 1, 10, 0, 0),
        };
        var newer = new Script
        {
            Id = 2,
            Category = "售后",
            Title = "新版",
            Content = "您好，  已为您处理\n",
            UpdatedAt = new DateTime(2026, 1, 2, 10, 0, 0),
        };
        var otherCategory = new Script
        {
            Id = 3,
            Category = "售前",
            Title = "不同分类",
            Content = "您好，已为您处理",
            UpdatedAt = new DateTime(2026, 1, 3, 10, 0, 0),
        };

        var groups = DuplicateScripts.Find([older, newer, otherCategory]);
        var group = Assert.Single(groups);
        Assert.Equal("售后", group.Category);
        Assert.Equal(2, group.Keep.Id);
        Assert.Single(group.Extra);
        Assert.Equal(1, group.Extra[0].Id);
        Assert.False(group.ImagesDiffer);
    }

    [Fact]
    public void Find_FlagsImageDifferences()
    {
        var s1 = new Script { Id = 1, Category = "售后", Content = "一样的话术", ImagePaths = "[\"a.png\"]", UpdatedAt = DateTime.Now.AddMinutes(-5) };
        var s2 = new Script { Id = 2, Category = "售后", Content = "一样的话术", ImagePaths = "[]", UpdatedAt = DateTime.Now };

        var group = Assert.Single(DuplicateScripts.Find([s1, s2]));
        Assert.True(group.ImagesDiffer);
    }
}

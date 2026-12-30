using QuickNote.Services;
using Xunit;

namespace QuickNote.Tests;

public class SearchHighlighterTests
{
    [Fact]
    public void FindRanges_HighlightsLongestMatchFirst()
    {
        var ranges = SearchHighlighter.FindRanges("请查看退款流程说明", "退款 退款流程");
        var hit = Assert.Single(ranges);
        Assert.Equal((3, 4), hit);
    }

    [Fact]
    public void FindRanges_CaseInsensitiveMultiTerm()
    {
        var ranges = SearchHighlighter.FindRanges("Hello QuickNote world", "quicknote hello");
        Assert.Equal(2, ranges.Count);
        Assert.Equal((0, 5), ranges[0]);
        Assert.Equal((6, 9), ranges[1]);
    }
}

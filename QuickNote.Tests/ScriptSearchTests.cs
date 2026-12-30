using QuickNote.Services;
using Xunit;

namespace QuickNote.Tests;

public class ScriptSearchTests
{
    [Fact]
    public void BuildIndexText_SplitsChineseIntoPerCharTokensAndFoldsFullWidth()
    {
        var indexed = ScriptSearch.BuildIndexText("退款", "ＡＢＣ123", "售后");
        Assert.Equal("退 款 a b c 1 2 3 售 后", indexed);
    }

    [Fact]
    public void BuildMatchQuery_CreatesAndPhrasesForMultipleTerms()
    {
        var query = ScriptSearch.BuildMatchQuery("退款 流程");
        Assert.Equal("\"退 款\" AND \"流 程\"", query);
    }

    [Fact]
    public void BuildMatchQuery_ReturnsNullForPunctuationOnly()
    {
        Assert.Null(ScriptSearch.BuildMatchQuery("  ！？...  "));
    }
}

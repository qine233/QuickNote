using QuickNote.Services;
using Xunit;

namespace QuickNote.Tests;

public class GlobalHotkeyTests
{
    [Theory]
    [InlineData("Alt+Q", "Alt+Q")]
    [InlineData("ctrl+shift+v", "Ctrl+Shift+V")]
    [InlineData("Ctrl+Alt+Space", "Ctrl+Alt+Space")]
    [InlineData("Win+F2", "Win+F2")]
    public void TryParseHotkey_AcceptsValidShortcuts(string input, string expectedNormalized)
    {
        var ok = GlobalHotkeyService.TryParseHotkey(input, out var mod, out var vk, out var normalized);
        Assert.True(ok);
        Assert.NotEqual(0u, mod);
        Assert.NotEqual(0u, vk);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Q")]
    [InlineData("Ctrl+")]
    [InlineData("InvalidMod+Q")]
    [InlineData("Ctrl+UnknownKey")]
    public void TryParseHotkey_RejectsInvalidShortcuts(string input)
    {
        Assert.False(GlobalHotkeyService.TryParseHotkey(input, out _, out _, out _));
    }
}

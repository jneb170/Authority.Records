using Modules.Records.Application.Hotkeys;

namespace Modules.Records.Application.Tests.Hotkeys;

/// <summary>What a user may bind a shortcut to (roadmap 5.3): the shape, the browser's own keys, and the command palette's.</summary>
public sealed class HotkeyRulesTests
{
    [Theory]
    [InlineData("alt+n", "Alt+N")]
    [InlineData(" Shift + Ctrl + s ", "Ctrl+Shift+S")]
    [InlineData("ALT+SHIFT+Q", "Alt+Shift+Q")]
    [InlineData("f2", "F2")]
    [InlineData("F12", "F12")]
    [InlineData("esc", "Escape")]
    [InlineData("Escape", "Escape")]
    public void A_shortcut_is_normalised(string typed, string expected) =>
        Assert.Equal(expected, HotkeyRules.Normalize(typed));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("N")]            // a bare letter would be typed into a field
    [InlineData("Shift+N")]
    [InlineData("Alt+")]
    [InlineData("Alt+Alt+N")]
    [InlineData("Meta+N")]       // the pages ignore a shortcut pressed with Meta
    [InlineData("Ctrl+Shift+1")] // the browser reports ! with Shift held: it could never match
    [InlineData("Alt+F13")]
    [InlineData("Alt+F0")]
    [InlineData("Alt+Enter")]
    [InlineData("Alt+NN")]
    public void Something_that_is_not_bindable_is_refused(string typed)
    {
        Assert.Null(HotkeyRules.Normalize(typed));
        if (!string.IsNullOrWhiteSpace(typed))
            Assert.Contains("is not a shortcut", HotkeyRules.Problem(typed));
    }

    [Theory]
    [InlineData("Ctrl+T")]
    [InlineData("ctrl+shift+n")]
    [InlineData("Ctrl+P")]
    [InlineData("Alt+F4")]
    [InlineData("F5")]
    [InlineData("F12")]
    [InlineData("Ctrl+3")]
    public void A_key_the_browser_keeps_is_refused(string typed) =>
        Assert.Contains("reserved by the browser", HotkeyRules.Problem(typed));

    [Fact]
    public void The_command_palettes_key_is_refused() =>
        Assert.Contains("command palette", HotkeyRules.Problem("Ctrl+K"));

    [Theory]
    [InlineData("Alt+N")]
    [InlineData("F2")]
    [InlineData("Escape")]
    [InlineData("Ctrl+Shift+S")]
    [InlineData("Alt+1")]
    public void The_default_and_ordinary_shortcuts_are_accepted(string typed) =>
        Assert.Null(HotkeyRules.Problem(typed));
}

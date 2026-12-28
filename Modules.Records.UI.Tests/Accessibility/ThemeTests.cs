using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Accessibility;

/// <summary>
/// Roadmap 5.4: the classic pages follow the theme the React app stores (<c>ar.theme</c>), and the dark
/// palette defines every token the light one does. The axe crawl checks the rendered contrast in both themes.
/// </summary>
public sealed partial class ThemeTests
{
    private static readonly string UiRoot = Path.Combine(FindRoot(), "Modules.Records.UI");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }

    [Fact]
    public void TheHostLoadsTheThemeScriptInTheHead_AndItSharesTheReactStorageKey()
    {
        var app = File.ReadAllText(Path.Combine(UiRoot, "App.razor"));
        Assert.True(app.IndexOf("js/theme.js", StringComparison.Ordinal) is > 0 and var i && i < app.IndexOf("</head>", StringComparison.Ordinal));
        var js = File.ReadAllText(Path.Combine(UiRoot, "wwwroot/js/theme.js"));
        Assert.Contains("'ar.theme'", js, StringComparison.Ordinal);
        // The copy of the user's default (roadmap 3.11, D26); web/src/theme/classicTheme.test.ts runs the script.
        Assert.Contains("'ar.theme.default'", js, StringComparison.Ordinal);
        Assert.Contains("prefers-color-scheme: dark", js, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMenuOffersTheThemesAndDensitiesTheReactAppStores()
    {
        var menu = File.ReadAllText(Path.Combine(UiRoot, "Shared/NavMenu.razor"));
        Assert.Contains("id=\"theme-selector\"", menu, StringComparison.Ordinal);
        Assert.Contains("id=\"density-selector\"", menu, StringComparison.Ordinal);
        foreach (var v in new[] { "system", "light", "dark", "auto", "standard", "comfortable", "compact" })
            Assert.Contains($"value=\"{v}\"", menu, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryThemeTokenTheLightPaletteDefinesHasADarkValue()
    {
        var css = File.ReadAllText(Path.Combine(UiRoot, "wwwroot/css/app.css"));
        var light = TokenBlock(css, @":root\s*\{\s*--ar-ink");
        var dark = TokenBlock(css, @":root\[data-theme=""dark""\]\s*\{\s*color-scheme");
        Assert.NotEmpty(light);
        Assert.Empty(light.Except(dark));
    }

    private static HashSet<string> TokenBlock(string css, string start)
    {
        var m = Regex.Match(css, start);
        Assert.True(m.Success, start);
        var end = css.IndexOf('}', m.Index);
        return Regex.Matches(css[m.Index..end], @"(--ar-[a-z-]+)\s*:").Select(x => x.Groups[1].Value).ToHashSet();
    }
}

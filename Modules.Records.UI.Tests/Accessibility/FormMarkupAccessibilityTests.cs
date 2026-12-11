using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Accessibility;

/// <summary>
/// Source checks for issue #132 (WCAG 2.1 A/AA): every form label is tied to its control, every
/// literal <c>for</c> points at an id in the same file, required markers are announced as words,
/// and the layout keeps its skip link and main landmark. The axe-core crawl
/// (<c>scripts/demo-browser/a11y.js</c>) checks the rendered pages; these catch the common
/// regressions without a browser.
/// </summary>
public sealed partial class FormMarkupAccessibilityTests
{
    private static readonly string UiRoot = Path.Combine(FindSolutionRoot(), "Modules.Records.UI");

    public static IEnumerable<object[]> RazorFiles() =>
        Directory.EnumerateFiles(UiRoot, "*.razor", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(p => new object[] { Path.GetRelativePath(UiRoot, p) });

    [Fact]
    public void TheScanFindsTheFormPages()
    {
        var files = RazorFiles().Select(f => (string)f[0]).ToList();
        Assert.Contains(files, f => f.EndsWith("NameDetails.razor", StringComparison.Ordinal));
        Assert.Contains(files, f => f.EndsWith("PicklistSelect.razor", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(RazorFiles))]
    public void EveryLabel_IsAssociatedWithAControl(string file)
    {
        var src = StripComments(File.ReadAllText(Path.Combine(UiRoot, file)));
        var problems = new List<string>();

        foreach (Match m in LabelRegex().Matches(src))
        {
            var attrs = m.Groups["attrs"].Value;
            if (ForAttributeRegex().IsMatch(attrs) || attrs.Contains("asp-for", StringComparison.Ordinal))
                continue;
            if (ControlRegex().IsMatch(m.Groups["inner"].Value))
                continue; // a wrapping label

            problems.Add($"{file}:{LineOf(src, m.Index)} <label> \"{Squash(m.Groups["inner"].Value)}\" has no for= and wraps no control. " +
                         "Add for/id, or use a <div class=\"form-label\"> for a group caption.");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [MemberData(nameof(RazorFiles))]
    public void EveryLiteralLabelTarget_HasAMatchingIdInTheSameFile(string file)
    {
        var src = StripComments(File.ReadAllText(Path.Combine(UiRoot, file)));
        var ids = IdRegex().Matches(src).Select(m => m.Groups["id"].Value).ToHashSet(StringComparer.Ordinal);
        // id="nibrs-bias-@index" renders nibrs-bias-0, nibrs-bias-1, ...
        var templates = IdTemplateRegex().Matches(src).Select(m => m.Groups["prefix"].Value).ToList();
        var problems = new List<string>();

        foreach (Match m in LiteralForRegex().Matches(src))
        {
            var target = m.Groups["id"].Value;
            if (!ids.Contains(target) && !templates.Any(t => target.StartsWith(t, StringComparison.Ordinal)))
                problems.Add($"{file}:{LineOf(src, m.Index)} points at id \"{target}\", which nothing in the file renders.");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [MemberData(nameof(RazorFiles))]
    public void RequiredMarkers_AreHiddenFromScreenReadersAndSpelledOut(string file)
    {
        var src = File.ReadAllText(Path.Combine(UiRoot, file));
        var bare = BareRequiredStarRegex().Matches(src).Select(m => $"{file}:{LineOf(src, m.Index)}").ToList();

        Assert.True(bare.Count == 0,
            "A bare red * reads as \"star\". Use <span class=\"text-danger\" aria-hidden=\"true\">*</span>" +
            "<span class=\"visually-hidden\">(required)</span>: " + string.Join(", ", bare));
    }

    [Fact]
    public void MainLayout_StartsWithASkipLinkToTheMainLandmark()
    {
        var layout = File.ReadAllText(Path.Combine(UiRoot, "Shared", "MainLayout.razor"));
        var markup = StripComments(layout[..layout.IndexOf("@code", StringComparison.Ordinal)]);

        var firstElement = Regex.Match(markup, @"^\s*(?:@\w+[^\n]*\n\s*)*<(?<tag>[a-z]+)\b[^>]*>", RegexOptions.Multiline);
        Assert.Equal("a", firstElement.Groups["tag"].Value);
        Assert.Contains("class=\"skip-link\"", firstElement.Value, StringComparison.Ordinal);
        Assert.Contains("Skip to main content", markup, StringComparison.Ordinal);

        Assert.Single(Regex.Matches(markup, @"<main\b"));
        Assert.Matches(@"<main\s+id=""main-content""", markup);
        Assert.Contains("#main-content", layout, StringComparison.Ordinal);
        Assert.Matches(@"<header\b", markup);

        var app = File.ReadAllText(Path.Combine(UiRoot, "App.razor"));
        Assert.Contains("js/skipLink.js", app, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(UiRoot, "wwwroot", "js", "skipLink.js")));
    }

    [Fact]
    public void NavMenu_IsALabelledNavigationLandmark()
    {
        var nav = File.ReadAllText(Path.Combine(UiRoot, "Shared", "NavMenu.razor"));
        Assert.Matches(@"<nav\b[^>]*\baria-label=""[^""]+""", nav);
    }

    private static string StripComments(string razor) => RazorCommentRegex().Replace(razor, m => new string('\n', m.Value.Count(c => c == '\n')));

    private static int LineOf(string s, int index) => s.AsSpan(0, index).Count('\n') + 1;

    private static string Squash(string s)
    {
        var text = Regex.Replace(s, @"\s+", " ").Trim();
        return text.Length > 50 ? text[..50] + "…" : text;
    }

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [GeneratedRegex(@"<label\b(?<attrs>[^>]*)>(?<inner>.*?)</label>", RegexOptions.Singleline)]
    private static partial Regex LabelRegex();

    [GeneratedRegex(@"\bfor=""")]
    private static partial Regex ForAttributeRegex();

    // Plain-HTML controls and the components that render one.
    [GeneratedRegex(@"<(input|select|textarea|Input\w+|PicklistSelect|StateSelect|AssigneeSelect|SsnField)\b")]
    private static partial Regex ControlRegex();

    // <label for="x"> and <FormField For="x"> with a literal (non-Razor) id.
    [GeneratedRegex(@"(?:<label\b[^>]*?\bfor|<FormField\b[^>]*?\bFor)=""(?<id>[A-Za-z][\w-]*)""", RegexOptions.Singleline)]
    private static partial Regex LiteralForRegex();

    [GeneratedRegex(@"\b[iI]d=""(?<id>[A-Za-z][\w-]*)""")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"\b[iI]d=""(?<prefix>[A-Za-z][\w-]*-)@\w+""")]
    private static partial Regex IdTemplateRegex();

    [GeneratedRegex(@"<span class=""text-danger"">\s*\*\s*</span>")]
    private static partial Regex BareRequiredStarRegex();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorCommentRegex();
}

using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Lists;

/// <summary>
/// Source checks for the paged record lists (issue #130). Quick sort clicks, paging or a page-size change
/// start loads that can finish out of order; each list cancels the older load and keeps only the newest
/// one's rows and lock-holder names. The names are looked up after the page arrives, so the page is
/// checked for a newer load after that lookup too, not only after the page query. The incident list,
/// which filters on Search, counts the filters applied rather than those typed since.
/// </summary>
public sealed partial class ListStaleLoadTests
{
    private static readonly string UiRoot = Path.Combine(FindSolutionRoot(), "Modules.Records.UI");

    public static TheoryData<string> PagedLists() => new()
    {
        "Pages/Incidents/IncidentList.razor",
        "Pages/Arrests/ArrestList.razor",
        "Pages/Citations/CitationList.razor",
    };

    [Theory]
    [MemberData(nameof(PagedLists))]
    public void LoadPage_CancelsTheOlderLoad_AndPassesItsToken(string file)
    {
        var body = LoadPageBody(file);

        Assert.Contains("_loadCts?.Cancel();", body, StringComparison.Ordinal);
        foreach (Match call in ServiceCallRegex().Matches(body))
            Assert.Contains("load.Token", call.Value, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(PagedLists))]
    public void LoadPage_ChecksForANewerLoad_AfterItsLastAwait_BeforeShowingAnything(string file)
    {
        var body = LoadPageBody(file);
        var firstAssignment = new[] { "_page =", "_lockUserNames =" }
            .Select(a => body.IndexOf(a, StringComparison.Ordinal))
            .Where(i => i >= 0)
            .DefaultIfEmpty(-1)
            .Min();
        Assert.True(firstAssignment > 0, $"{file}: LoadPageAsync sets neither _page nor _lockUserNames.");

        var lastAwait = body.LastIndexOf("await ", firstAssignment, StringComparison.Ordinal);
        var check = body.IndexOf("load.IsCancellationRequested", lastAwait, StringComparison.Ordinal);
        Assert.True(check > lastAwait && check < firstAssignment,
            $"{file}: a load whose rows or lock names arrive after a newer load started must be dropped; " +
            "check load.IsCancellationRequested after the last await and before setting _page or _lockUserNames.");
        Assert.DoesNotMatch(@"await\s+ResolveLockedNamesAsync\(\);", body);
    }

    [Fact]
    public void IncidentList_CountsTheAppliedFilters()
    {
        var src = File.ReadAllText(Path.Combine(UiRoot, "Pages/Incidents/IncidentList.razor"));
        var count = ActiveFilterCountRegex().Match(src);
        Assert.True(count.Success, "IncidentList.razor has no ActiveFilterCount.");
        Assert.Contains("_appliedFilter", count.Value, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"_filter[A-Z]", count.Value);
    }

    private static string LoadPageBody(string file)
    {
        var src = File.ReadAllText(Path.Combine(UiRoot, file));
        var start = src.IndexOf("private async Task LoadPageAsync(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{file} has no LoadPageAsync.");
        var open = src.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}' && --depth == 0)
                return src[open..(i + 1)];
        }
        throw new Xunit.Sdk.XunitException($"{file}: LoadPageAsync is not closed.");
    }

    [GeneratedRegex(@"\w+Service\.Get\w*PageAsync\((?:[^()]|\((?:[^()]|\([^()]*\))*\))*\)", RegexOptions.Singleline)]
    private static partial Regex ServiceCallRegex();

    [GeneratedRegex(@"int ActiveFilterCount =>[^;]*;", RegexOptions.Singleline)]
    private static partial Regex ActiveFilterCountRegex();

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Solution root not found.");
    }
}

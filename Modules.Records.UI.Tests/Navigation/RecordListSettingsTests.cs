using System.Text.RegularExpressions;
using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// What a person may choose about a record list (roadmap 3.11 PR 9b) is named twice: the server keeps the choices
/// (<see cref="ListSettings"/>) and the React app offers and applies them (<c>web/src/lists/recordLists.ts</c>). The two hold the same
/// lists, columns and filters in the same words, or a choice would be offered and refused, or kept and never applied. That the
/// columns are the screens' own is held by <c>recordLists.test.ts</c>.
/// </summary>
public sealed partial class RecordListSettingsTests
{
    [Fact]
    public void The_react_app_offers_the_lists_columns_and_filters_the_server_keeps()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "lists", "recordLists.ts"));
        // Each list from its first setting's key to the next list's.
        var starts = ColumnsKey().Matches(source);
        var offered = starts.Select((m, i) =>
        {
            var text = source[m.Index..(i + 1 < starts.Count ? starts[i + 1].Index : source.Length)];
            var filterKey = FilterKey().Match(text);
            var columns = filterKey.Success ? text[..filterKey.Index] : text;
            return (m.Groups[1].Value, Choices(columns), filterKey.Success ? filterKey.Groups[1].Value : null, filterKey.Success ? Choices(text[filterKey.Index..]) : "");
        });

        Assert.Equal(
            ListSettings.All.Select(l => (l.ColumnsKey, Written(l.Columns), l.FilterKey, Written(l.Filters ?? []))),
            offered);
    }

    /// <summary>A stored column the list no longer lets people leave out shows again, and the others stay left out.</summary>
    [Fact]
    public void A_column_the_list_no_longer_offers_does_not_bring_the_others_back()
    {
        var columns = SettingsCatalog.Get(ListSettings.All[0].ColumnsKey);
        Assert.Equal("lock,created", columns.Resolve("created,gone,lock", new("TX")));
        Assert.Equal(ListSettings.None, columns.Resolve("gone", new("TX")));
        Assert.Equal(ListSettings.None, columns.Resolve(null, new("TX")));
    }

    private static string Choices(string text) =>
        string.Join("; ", Choice().Matches(text).Select(m => $"{m.Groups[1].Value}: {m.Groups[2].Value}"));

    private static string Written(IReadOnlyList<SettingChoice> choices) => string.Join("; ", choices.Select(c => $"{c.Code}: {c.Label}"));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [GeneratedRegex(@"columnsKey: '(\w+)'")]
    private static partial Regex ColumnsKey();

    [GeneratedRegex(@"filterKey: '(\w+)'")]
    private static partial Regex FilterKey();

    [GeneratedRegex(@"\bid: '([^']+)',\s*label: '([^']+)'")]
    private static partial Regex Choice();
}

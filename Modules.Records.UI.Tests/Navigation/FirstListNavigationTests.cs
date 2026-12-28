using System.Reflection;
using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// "First list" as a starting screen (roadmap 3.11 PR 11, D20): the server says who can open it by the permissions the setting
/// names, and the React menu says which list it is by the entries it marks <c>recordList</c>. The two name the same permissions,
/// or somebody would be sent to a first list they don't have, or be refused one they do.
/// </summary>
public sealed partial class FirstListNavigationTests
{
    [Fact]
    public void The_menus_record_lists_are_those_the_setting_says_open_one()
    {
        var menu = File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "layout", "navigation.tsx"));
        var marked = Entry().Matches(menu).Select(m => m.Value).Where(e => e.Contains("recordList: true", StringComparison.Ordinal)).ToList();
        Assert.Equal(Regex.Count(menu, "recordList: true"), marked.Count);
        // Each opens with one permission alone: an entry that asks for a second (Cases) can't be told by any one of a list.
        Assert.DoesNotContain(marked, e => e.Contains("andAnyOf", StringComparison.Ordinal));

        var constants = typeof(Permissions).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.OrdinalIgnoreCase);
        var opens = marked.SelectMany(e => PermissionName().Matches(e).Select(m => constants[m.Groups[1].Value]));

        Assert.Equal(
            SettingsCatalog.Get(ConfigurationKeys.StartingScreen).OpenedBy[StartingScreens.FirstList].Order(StringComparer.Ordinal),
            opens.Order(StringComparer.Ordinal));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>One entry of the menu, from its label to the end of its object; <c>also</c> screens within it are kept.</summary>
    [GeneratedRegex(@"\{\s*label: '(?:[^{}]|\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\})*\}")]
    private static partial Regex Entry();

    [GeneratedRegex(@"\bPermissions\.(\w+)")]
    private static partial Regex PermissionName();
}

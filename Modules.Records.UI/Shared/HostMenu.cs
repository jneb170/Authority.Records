using System.Text.Json;

namespace Modules.Records.UI.Shared;

/// <summary>
/// The menu the pages the host still serves show: the React app's own, from <c>Shared/menu.json</c>, which
/// <c>web/src/layout/hostFrame.test.tsx</c> writes from <c>web/src/layout/navigation.tsx</c> (<c>npm run menu</c> in <c>web/</c>)
/// and fails on when the two differ. So moving between a React screen and one of these pages changes the page, not the menu.
/// </summary>
public static class HostMenu
{
    public static IReadOnlyList<HostMenuSection> Sections { get; } = Read();

    /// <summary>
    /// The groups the menu folds, from the sections a user sees, as the React app's <c>menuGroups</c> makes them: Administration
    /// starts folded, except where it is all the work the menu has for them.
    /// </summary>
    public static IReadOnlyList<HostMenuGroup> Groups(IReadOnlyList<HostMenuSection> sections)
    {
        // A group's parts stand together in the menu, and a section without a group is one by itself.
        var groups = sections.GroupBy(s => (Title: s.Group ?? s.Title, IsPart: s.Group is not null)).ToList();
        var isAllTheirWork = groups.All(g => g.Key.Title is Administration or "Personal");
        return [.. groups.Select(g => new HostMenuGroup(g.Key.Title, [.. g], g.Key.Title != Administration || isAllTheirWork))];
    }

    private const string Administration = "Administration";

    private static IReadOnlyList<HostMenuSection> Read()
    {
        using var stream = typeof(HostMenu).Assembly.GetManifestResourceStream("Modules.Records.UI.Shared.menu.json")
            ?? throw new InvalidOperationException("Shared/menu.json is not embedded.");
        return JsonSerializer.Deserialize<IReadOnlyList<HostMenuSection>>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Shared/menu.json is empty.");
    }
}

/// <param name="Group">The group the section is a part of; without one it is a group by itself.</param>
public sealed record HostMenuSection(string Title, IReadOnlyList<HostMenuEntry> Entries, string? Group = null);

/// <param name="OpenAtFirst">Open for somebody who has neither folded nor opened it (<c>js/menu.js</c> keeps what they chose).</param>
public sealed record HostMenuGroup(string Title, IReadOnlyList<HostMenuSection> Parts, bool OpenAtFirst);

/// <param name="AnyOf">Shown to a holder of any of these permissions.</param>
/// <param name="AndAnyOf">When given, any one of these must be held too.</param>
/// <param name="Everyone">Shown to anybody signed in, whatever they hold.</param>
/// <param name="DemoOnly">Shown only where the public demo is offered.</param>
/// <param name="Count">Which count stands beside the label: <c>incoming</c> or <c>interfaces</c>.</param>
/// <param name="WhenOn">Shown only while the agency has this switched on: <c>recordsReview</c> (Records checks approved reports).</param>
/// <param name="Icon">The icon's SVG, as the React app draws it. Written at build time, never from anyone's input.</param>
public sealed record HostMenuEntry(
    string Label, string Address, IReadOnlyList<string> AnyOf, string Icon,
    IReadOnlyList<string>? AndAnyOf = null, bool Everyone = false, bool DemoOnly = false, string? Count = null, string? WhenOn = null)
{
    /// <summary>A screen of the React app: a full page load from here. Any other address is a page of this host.</summary>
    public bool IsAppScreen => Address.StartsWith("/app/", StringComparison.Ordinal);
}

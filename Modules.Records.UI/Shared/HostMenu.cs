using System.Text.Json;

namespace Modules.Records.UI.Shared;

/// <summary>
/// The menu the pages the host still serves show: the React app's own, from <c>Shared/menu.json</c>, which
/// <c>web/src/layout/hostFrame.test.tsx</c> writes from <c>web/src/layout/navigation.tsx</c> (<c>npm run menu</c> in <c>web/</c>)
/// and fails on when the two differ. So moving between a React screen and one of these pages changes the page, not the menu.
/// </summary>
public static class HostMenu
{
    private static readonly HostMenuFile Menu = Read();

    public static IReadOnlyList<HostMenuSection> Sections => Menu.Sections;

    /// <summary>The permissions <see cref="DailyPlaces"/> asks about.</summary>
    public static IReadOnlyList<string> DailyPermissions { get; } =
        [.. Menu.PlacesOfWriting.Keys.Concat(Menu.PlacesOfJob.Keys).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The addresses of the places a person's own job uses, the first first, as the React app's <c>dailyPlaces</c> works them out
    /// (<c>web/src/layout/dailyWork.ts</c>): each standard role's, and for a role the agency made, those of the work its
    /// permissions make somebody's job.
    /// </summary>
    public static IReadOnlyList<string> DailyPlaces(IReadOnlyCollection<string> roles, IReadOnlySet<string> held)
    {
        var standard = Menu.PlacesOfRole.Where(r => roles.Contains(r.Key)).ToList();
        var hasOneTheAgencyMade = roles.Any(r => !Menu.PlacesOfRole.ContainsKey(r));
        IEnumerable<string> Of(IReadOnlyDictionary<string, IReadOnlyList<string>> places) =>
            places.Where(p => held.Contains(p.Key)).SelectMany(p => p.Value);
        return [.. standard.SelectMany(r => r.Value)
            .Concat(hasOneTheAgencyMade && standard.Count == 0 ? Of(Menu.PlacesOfWriting) : [])
            .Concat(hasOneTheAgencyMade ? Of(Menu.PlacesOfJob) : [])
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The groups the menu folds, from the sections a user sees and the places their job uses, as the React app's
    /// <c>menuGroups</c> makes them: Daily work first, with those places taken out of their groups; the rest folded but Personal;
    /// and for somebody whose job names no place here, the first of the other groups open instead.
    /// </summary>
    public static IReadOnlyList<HostMenuGroup> Groups(IReadOnlyList<HostMenuSection> sections, IReadOnlyList<string> places)
    {
        var theirs = sections.Where(s => s.Title != Daily).SelectMany(s => s.Entries).ToDictionary(e => e.Address, StringComparer.Ordinal);
        HostMenuEntry[] daily = [.. places.Where(theirs.ContainsKey).Select(p => theirs[p])];
        HostMenuEntry[] first = [.. sections.Where(s => s.Title == Daily).SelectMany(s => s.Entries), .. daily];
        // A group's parts stand together in the menu, and a section without a group is one by itself.
        var others = sections
            .Select(s => s with { Entries = [.. s.Entries.Except(first)] })
            .Where(s => s.Entries.Count > 0)
            .GroupBy(s => (Title: s.Group ?? s.Title, IsPart: s.Group is not null))
            .ToList();
        var opened = daily.Length > 0 ? null : others.FirstOrDefault(g => g.Key.Title != Personal);
        var groups = others.Select(g => new HostMenuGroup(g.Key.Title, [.. g], g.Key.Title == Personal || g == opened));
        return first.Length == 0 ? [.. groups] : [new HostMenuGroup(Daily, [new HostMenuSection(Daily, first)], true), .. groups];
    }

    private const string Daily = "Daily work";
    private const string Personal = "Personal";

    private static HostMenuFile Read()
    {
        using var stream = typeof(HostMenu).Assembly.GetManifestResourceStream("Modules.Records.UI.Shared.menu.json")
            ?? throw new InvalidOperationException("Shared/menu.json is not embedded.");
        return JsonSerializer.Deserialize<HostMenuFile>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Shared/menu.json is empty.");
    }
}

/// <summary><c>Shared/menu.json</c>: the menu, and the places each role, job and kind of writing uses, by their entries' addresses.</summary>
public sealed record HostMenuFile(
    IReadOnlyList<HostMenuSection> Sections,
    IReadOnlyDictionary<string, IReadOnlyList<string>> PlacesOfRole,
    IReadOnlyDictionary<string, IReadOnlyList<string>> PlacesOfJob,
    IReadOnlyDictionary<string, IReadOnlyList<string>> PlacesOfWriting);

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

using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo's businesses, homes and public places are made up, on made-up streets of downtown Plano, so no real shop, apartment
/// house or library is the scene of a seeded crime (only two intersections, the courts and the jails are real public places).
/// <para>
/// A deploy keeps the demo's database, and one seeded before the places were made up still holds the former names. Nothing renames
/// them there: its approved reports say them. So a step that finds a seeded place or organization looks for either name
/// (<see cref="NamesOf"/>), and the simulated dispatch system names the places as that database does (<see cref="AsInAsync"/>).
/// </para>
/// </summary>
internal static class DemoPlaces
{
    /// <summary>What a seeded place or organization was called before, by its name now.</summary>
    private static readonly Dictionary<string, string> FormerNames = new(StringComparer.Ordinal)
    {
        ["Cottonbell Pharmacy"] = "Walgreens",
        ["Redbud Corner Store"] = "7-Eleven",
        ["Harvest Lane Market"] = "Walmart Neighborhood Market",
        ["Cedar Elm Library"] = "Harrington Library",
        ["Cedar Elm Public Library"] = "City of Plano Library Services",
        ["Pecan Row Senior Living"] = "Pioneer Place Senior Housing",
        ["Lantern Hill Park"] = "Haggard Park",
        ["Marlow Court Apartments"] = "Junction 15 Apartments",
        ["The Brass Finch Pub"] = "The Fillmore Pub",
        ["Juniper Gate Storage"] = "Public Storage",
        ["Alder Flats Apartments"] = "@15th Apartments",
        ["Quarry Bend Apartments"] = "Link at Plano Apartments",
        ["Prairie Creek High School"] = "Plano Senior High School",
        ["Cedar Elm Credit Union"] = "Lone Star Credit Union",
    };

    /// <summary>The street line each place of a dispatch call had before, by its line now.</summary>
    private static readonly Dictionary<string, string> FormerAddresses = new(StringComparer.Ordinal)
    {
        ["2300 E Wrenfield Blvd"] = "2300 E Park Blvd",
        ["3601 E Dovetail St"] = "3601 E 14th St",
        ["3513 E Wrenfield Blvd"] = "3513 E Park Blvd",
        ["1501 Quillwood St"] = "1501 18th St",
        ["1928 Harrow Ave"] = "1928 K Ave",
        ["901 E Marlow St"] = "901 E 15th St",
        ["930 E Marlow St"] = "930 E 15th St",
        ["1004 E Marlow St"] = "1004 E 15th St",
        ["2200 Harrow Ave"] = "2200 K Ave",
        ["1200 E Marlow St"] = "1200 E 15th St",
        ["1045 Marlow Pl"] = "1045 15th Pl",
    };

    /// <summary>The name now, and the one a database seeded earlier may hold.</summary>
    public static string[] NamesOf(string name) => FormerNames.TryGetValue(name, out var former) ? [name, former] : [name];

    /// <summary>A seeded text, as a citation's description, and the one a database seeded earlier may hold.</summary>
    public static string[] TextsOf(string text)
    {
        var former = FormerNames.Aggregate(text, (t, name) => t.Replace(name.Key, name.Value, StringComparison.Ordinal))
            .Replace("E Marlow St", "E 15th St", StringComparison.Ordinal);
        return former == text ? [text] : [text, former];
    }

    /// <summary>The calls as the jurisdiction's own places are named: with the former names and addresses while it holds those places.</summary>
    public static async Task<IReadOnlyList<DemoDispatchCalls.Call>> AsInAsync(
        AppDbContext db, Guid jurisdictionId, IReadOnlyList<DemoDispatchCalls.Call> calls, CancellationToken cancellationToken)
    {
        // One place tells: they were all seeded together.
        var (now, before) = ("Lantern Hill Park", FormerNames["Lantern Hill Park"]);
        var held = await db.Locations.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId && !l.IsDeleted && (l.CommonPlaceName == now || l.CommonPlaceName == before))
            .Select(l => l.CommonPlaceName)
            .Distinct()
            .ToListAsync(cancellationToken);
        return held.Contains(before) && !held.Contains(now) ? [.. calls.Select(Former)] : calls;
    }

    internal static DemoDispatchCalls.Call Former(DemoDispatchCalls.Call call) => call with
    {
        Address = FormerAddresses.GetValueOrDefault(call.Address, call.Address),
        Place = call.Place is { } place ? FormerNames.GetValueOrDefault(place, place) : null,
    };
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.EntryTypes;

/// <summary>
/// The twelve types every agency starts with (roadmap 4.13, entry by type, E4), in the owner's approved order. Names, hints and
/// order are the same in every state. A default names no charge of its own: it follows its state's usual charges
/// (<see cref="StateProfile.EntryTypeChargeCodes"/>), looked up in the agency's catalog each time the list is read, so no Texas
/// charge reaches another state's agency and a Texas agency's defaults name theirs from the moment its DPS list is loaded.
/// </summary>
internal static class EntryTypeDefaults
{
    /// <summary>A default: the key a configuration file matches it by, what the list says, and its pattern.</summary>
    public sealed record DefaultType(string Key, string Name, string Hint, string Pattern);

    public static readonly IReadOnlyList<DefaultType> All =
    [
        new("theft", "Theft", "Shoplifting, taken from a yard or porch", EntryPatterns.Theft),
        new("vehicle-burglary", "Vehicle burglary", "Something taken from a car", EntryPatterns.VehicleBurglary),
        new("assault", "Assault or family violence", "Asks the family violence questions first", EntryPatterns.Assault),
        new("vandalism", "Vandalism", "Damage and what it will cost", EntryPatterns.Vandalism),
        new("burglary", "Burglary", "Home, business or building", EntryPatterns.Burglary),
        new("stolen-vehicle", "Stolen vehicle", "Starts with the plate", EntryPatterns.StolenVehicle),
        new("drugs-or-weapon", "Drugs or weapon found", "Starts with the arrest and the evidence", EntryPatterns.DrugsOrWeapon),
        new("fraud", "Fraud or identity theft", "Accounts, amounts and dates", EntryPatterns.Fraud),
        new("missing-person", "Missing person or runaway", "", EntryPatterns.MissingPerson),
        new("found-property", "Found property", "", EntryPatterns.FoundProperty),
        new("welfare-check", "Welfare check", "", EntryPatterns.WelfareCheck),
        new("information", "Other information report", "", EntryPatterns.Information),
    ];

    /// <summary>Whether <paramref name="key"/> is a default's: only such a type may follow its state's usual charges.</summary>
    public static bool IsDefaultKey(string key) => All.Any(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    /// <summary>
    /// Adds the twelve to <paramref name="db"/> when the agency has no type at all, on or off, and returns them; the caller
    /// saves. An agency that has any is left as it is: a list it has shaped is never added to.
    /// </summary>
    public static async Task<IReadOnlyList<ReportEntryType>> AddMissingAsync(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            return [];
        // Setup writes for an agency the caller may not be working in, so the agency is named here and not left to the filter.
        if (await db.ReportEntryTypes.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency])
                .AnyAsync(t => t.JurisdictionId == jurisdictionId && t.AgencyId == agencyId, cancellationToken))
            return [];

        // Rows are saved in the order of their ids. Ascending in the list's order, two first reads at once write the same keys in the
        // same order: the second waits for the first and is refused. With ids in any order each could hold a key the other waits
        // for, and PostgreSQL would end one of them as a deadlock.
        var ids = All.Select(_ => Guid.NewGuid()).Order().ToList();
        var added = new List<ReportEntryType>();
        foreach (var d in All)
        {
            // The narrative starts from sentences (E17) and no optional part starts open, until the agency says otherwise.
            var content = EntryTypeContent.Of(d.Name, d.Hint, group: null, d.Pattern, kind: null, openParts: null, sentencesStartNarrative: true);
            var type = ReportEntryType.Default(ids[added.Count], jurisdictionId, agencyId, d.Key, content, added.Count);
            db.ReportEntryTypes.Add(type);
            added.Add(type);
        }
        return added;
    }

    /// <summary>
    /// Gives an agency that has no type its defaults and saves, the way a picklist's defaults reach an agency: when its list is
    /// first read. An agency that began before types existed gets them here. Two first reads at once are settled by the unique
    /// key: the second waits for the first (<see cref="AddMissingAsync"/>), is refused, and adds nothing.
    /// </summary>
    public static async Task EnsureAsync(IApplicationDbContext db, ITenantProvider tenant, CancellationToken cancellationToken)
    {
        var (jurisdictionId, agencyId) = (tenant.GetJurisdictionId(), tenant.GetAgencyId());
        var added = await AddMissingAsync(db, jurisdictionId, agencyId, cancellationToken);
        if (added.Count == 0)
            return;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request gave the agency its defaults first: these twelve are not added a second time.
            db.ReportEntryTypes.RemoveRange(added);
            // Any other failure is one: an agency left with no type would read as one that switched them all off.
            if (!await db.ReportEntryTypes.AnyAsync(t => t.AgencyId == agencyId, cancellationToken))
                throw;
        }
    }
}

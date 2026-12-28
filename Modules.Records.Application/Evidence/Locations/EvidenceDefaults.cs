using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Picklists.Region;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Locations;

/// <summary>
/// An agency's evidence defaults (roadmap 1.11, D10 and its picklists table): the starter storage location tree and the default
/// items of the evidence picklists. Shared by <see cref="SeedEvidenceDefaultsCommand"/> (an existing agency) and new-agency
/// setup (1.26, <c>AgencyDefaults</c>). Adds only what the agency has none of, and saves nothing itself.
/// </summary>
public static class EvidenceDefaults
{
    /// <summary>The refusal when another request added the same defaults at the same moment.</summary>
    public const string ChangedMeanwhileCode = "evidence-defaults.changed";

    /// <summary>The evidence picklists, each given its default items when the agency has none of that type.</summary>
    public static readonly IReadOnlyList<string> Picklists =
    [
        PicklistTypes.EvidenceCategory, PicklistTypes.EvidencePackaging, PicklistTypes.EvidenceExternalParty,
        PicklistTypes.EvidenceCheckoutPurpose, PicklistTypes.EvidenceDestructionMethod, PicklistTypes.DigitalEvidenceSystem,
        PicklistTypes.DigitalEvidenceCategory,
    ];

    /// <summary>One starter location: its code, name and kind, whether it is temporary, and its parent's code (null: the top).</summary>
    public sealed record StarterLocation(string Code, string Name, EvidenceLocationKind Kind, bool IsTemporary, string? ParentCode);

    /// <summary>
    /// The starter tree (D10): the main property room, with its drop lockers, shelving, vaults, safe, refrigerator and bulk
    /// storage, and the vehicle lot. Parents before children.
    /// </summary>
    public static readonly IReadOnlyList<StarterLocation> StarterTree =
    [
        new("MAIN", "Main property room", EvidenceLocationKind.Facility, false, null),
        new("MAIN-DROP", "Drop lockers", EvidenceLocationKind.Locker, true, "MAIN"),
        new("MAIN-GEN", "General shelving", EvidenceLocationKind.Shelf, false, "MAIN"),
        new("MAIN-DRUG", "Drug vault", EvidenceLocationKind.Vault, false, "MAIN"),
        new("MAIN-GUN", "Firearms vault", EvidenceLocationKind.Vault, false, "MAIN"),
        new("MAIN-CASH", "Currency safe", EvidenceLocationKind.Vault, false, "MAIN"),
        new("MAIN-FRIDGE", "Refrigerator", EvidenceLocationKind.Refrigerator, false, "MAIN"),
        new("MAIN-BULK", "Bulk storage", EvidenceLocationKind.Room, false, "MAIN"),
        new("LOT", "Vehicle lot", EvidenceLocationKind.Lot, false, null),
    ];

    /// <summary>The starter tree as new locations of the agency, parents before children.</summary>
    public static IReadOnlyList<EvidenceStorageLocation> CreateStarterTree(Guid jurisdictionId, Guid agencyId)
    {
        var created = new Dictionary<string, EvidenceStorageLocation>(StringComparer.Ordinal);
        var order = 0;
        foreach (var starter in StarterTree)
        {
            var parent = starter.ParentCode is null ? null : created[starter.ParentCode];
            created[starter.Code] = EvidenceStorageLocation.Create(jurisdictionId, agencyId, starter.Code, starter.Name, starter.Kind,
                starter.IsTemporary, address: null, sortOrder: order++, parent);
        }
        return [.. created.Values];
    }

    /// <summary>
    /// Adds to <paramref name="db"/> the starter tree when the agency has no storage location (active or not), and each evidence
    /// picklist's default items when the agency has no item of that type (switched off or not), so a tree or a list the agency
    /// has shaped is never added to. The caller saves.
    /// </summary>
    public static async Task<EvidenceDefaultsSeeded> AddMissingAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var locations = 0;
        if (!await db.EvidenceStorageLocations.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(l => l.JurisdictionId == jurisdictionId && l.AgencyId == agencyId, cancellationToken))
        {
            foreach (var location in CreateStarterTree(jurisdictionId, agencyId))
            {
                db.EvidenceStorageLocations.Add(location);
                locations++;
            }
        }

        var withItems = (await db.PicklistItems
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && Picklists.Contains(p.PicklistType))
                .Select(p => p.PicklistType)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var seeded = new List<string>();
        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        foreach (var type in Picklists.Where(t => !withItems.Contains(t)))
        {
            // The region's items where it publishes the list (roadmap 3.11, D31), else the defaults.
            var region = await RegionPicklists.FindAsync(db, jurisdictionId, type, cancellationToken);
            if (RegionPicklists.Start(db, jurisdictionId, agencyId, type, PicklistDefaults.For(type), state, region) > 0)
                seeded.Add(type);
        }
        return new EvidenceDefaultsSeeded(locations, seeded);
    }
}

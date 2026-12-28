using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists;

/// <summary>A default item an agency's list lacks: the code records hold and the label the lists show.</summary>
public sealed record PicklistDefaultDto(string Value, string Label);

/// <summary>
/// The default items an agency's list lacks, which its administrator may add (arrest to court, after PR 4). An agency gets a
/// list's defaults when it first reads the list, so one that began before a default existed does not have it.
/// </summary>
internal static class MissingPicklistDefaults
{
    /// <summary>
    /// The lists this is offered for. The arrest types' defaults changed in December 2026 and agencies already
    /// running were not given the new ones. None may be in <see cref="PicklistDefaults.StateDependent"/>, whose defaults need the agency's state.
    /// </summary>
    public static readonly IReadOnlyList<string> Lists = [PicklistTypes.ArrestType];

    /// <summary>
    /// The defaults of <paramref name="picklistType"/> whose code no item of the agency's has, switched off or not and in any
    /// letter case. None for a list the region publishes, or gave the agency before it stopped: what the region left out does
    /// not come back (roadmap 3.11, D31). None either for a list with no items yet, which gets every default when it is read.
    /// </summary>
    public static async Task<IReadOnlyList<PicklistDefaultDto>> FindAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, string picklistType, CancellationToken cancellationToken)
    {
        if (!Lists.Contains(picklistType)
            || await db.JurisdictionPicklists.AnyAsync(l => l.JurisdictionId == jurisdictionId && l.PicklistType == picklistType, cancellationToken)
            || await db.JurisdictionPicklistCopies.AnyAsync(
                c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.PicklistType == picklistType, cancellationToken))
            return [];

        var held = (await db.PicklistItems
                .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && p.PicklistType == picklistType)
                .Select(p => p.Value)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return held.Count == 0
            ? []
            : [.. PicklistDefaults.For(picklistType).Where(d => !held.Contains(d.Value)).Select(d => new PicklistDefaultDto(d.Value, d.Label))];
    }
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>
/// Loads an incident's property as the NIBRS check and the projection read it (roadmap 1.10N, D11 and D12): every property
/// involvement on the incident, in the incident's agency, whoever is asking (the view, review, the tracker in a request, or
/// the outbox processor with no user), so the projection cannot differ by viewer or by delivery path. Only entries in an
/// official role are in the list (D1); local roles, unlinked entries and other records' property are left out.
/// </summary>
/// <remarks>
/// Every read is pinned to the incident's jurisdiction and agency as well as going through the query filters, so the
/// outbox processor, whose filters are jurisdiction-wide, reads what a request does. The involvements carry no visibility
/// filter of their own: who may open the incident is decided before this runs. Only the live item's code, for RMS-012, is
/// read past a filter: the item's agency filter (an item that cannot be told apart from others is its entering agency's,
/// 1.10 D6), and only its code.
/// </remarks>
public static class IncidentNibrsProperty
{
    /// <summary>The incident's property entries and the count of official-role entries on its linked arrests and citations.</summary>
    /// <param name="arrests">The incident's linked arrests and citations, as the context loaded them for the arrestees.</param>
    public static async Task<(IReadOnlyList<NibrsPropertyEntry> Entries, int LinkedRecordPropertyCount)> LoadAsync(
        IApplicationDbContext db, Incident incident, NibrsArrestSet arrests, CancellationToken cancellationToken)
    {
        var jurisdictionId = incident.JurisdictionId;
        var agencyId = incident.AgencyId;

        // D12: the incident's own entries, still linked, with the role's value from the agency's picklist, the report's copy
        // of the item's code (D1: DE 15 is the report's copy) and the drug lines as codes. One query.
        var rows = await db.PropertyInvolvements.AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.AgencyId == agencyId
                        && x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incident.Id
                        && x.UnlinkedAtUtc == null)
            .Select(x => new
            {
                x.Id,
                x.PropertyItemId,
                x.ItemNumber,
                Role = db.PicklistItems
                    .Where(p => p.Id == x.RoleId && p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId
                                && p.PicklistType == PicklistTypes.PropertyInvolvementRole)
                    .Select(p => p.Value)
                    .FirstOrDefault(),
                Code = x.Snapshot == null ? null : x.Snapshot.PropertyDescriptionCode,
                x.Value,
                x.IsValueUnknown,
                x.InvolvedOn,
                Drugs = x.DrugLines
                    .OrderBy(d => d.LineNumber)
                    .Select(d => new { d.DrugTypeCode, d.Quantity, d.MeasurementCode })
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        // RMS-012 compares the report's copy with the live item: its code alone, past only the item's agency filter (an
        // unidentifiable item another agency entered is that agency's; this incident's copy of it is not).
        var itemIds = rows.Where(r => PropertyInvolvementRoles.LossTypeOf(r.Role) is not null).Select(r => r.PropertyItemId).Distinct().ToList();
        var liveCodes = itemIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PropertyItems.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .Where(p => p.JurisdictionId == jurisdictionId && itemIds.Contains(p.Id))
                .Select(p => new { p.Id, p.PropertyDescriptionCode })
                .ToDictionaryAsync(p => p.Id, p => p.PropertyDescriptionCode, cancellationToken);

        // D1: only an official role's entries are reported; a local role (Evidence, Found, the agency's own) is not.
        var entries = rows
            .Where(r => PropertyInvolvementRoles.LossTypeOf(r.Role) is not null)
            .OrderBy(r => r.ItemNumber).ThenBy(r => r.Id)
            .Select(r =>
            {
                var live = liveCodes.GetValueOrDefault(r.PropertyItemId);
                return new NibrsPropertyEntry(
                    r.Id,
                    r.ItemNumber,
                    PropertyInvolvementRoles.LossTypeOf(r.Role)!,
                    r.Code ?? live ?? string.Empty,
                    live,
                    r.IsValueUnknown ? null : r.Value,
                    r.IsValueUnknown,
                    r.InvolvedOn is { } on ? DateOnly.FromDateTime(on) : null,
                    r.Drugs.Select(d => new NibrsPropertyDrugLine(d.DrugTypeCode, d.Quantity, d.MeasurementCode)).ToList());
            })
            .ToList();

        return (entries, await LinkedRecordPropertyCountAsync(db, incident, arrests, cancellationToken));
    }

    /// <summary>
    /// RMS-019's count (D1): entries in an official role on the arrests and citations linked to the incident, of the
    /// incident's agency. NIBRS reports property per incident, so these are never reported.
    /// </summary>
    private static async Task<int> LinkedRecordPropertyCountAsync(
        IApplicationDbContext db, Incident incident, NibrsArrestSet arrests, CancellationToken cancellationToken)
    {
        var links = arrests.Links.Where(l => l.IncidentId == incident.Id).ToList();
        var arrestIds = links.Where(l => l.Kind == NibrsArrestSourceKind.Arrest).Select(l => l.RecordId).Distinct().ToList();
        var citationIds = links.Where(l => l.Kind == NibrsArrestSourceKind.Citation).Select(l => l.RecordId).Distinct().ToList();
        if (arrestIds.Count == 0 && citationIds.Count == 0)
            return 0;

        var jurisdictionId = incident.JurisdictionId;
        var agencyId = incident.AgencyId;
        var official = PropertyInvolvementRoles.OfficialLossTypes.ToList();
        return await db.PropertyInvolvements.AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.AgencyId == agencyId && x.UnlinkedAtUtc == null
                        && ((x.OwnerType == InvolvementOwnerTypes.Arrest && arrestIds.Contains(x.OwnerId))
                            || (x.OwnerType == InvolvementOwnerTypes.Citation && citationIds.Contains(x.OwnerId))))
            .Where(x => db.PicklistItems.Any(p => p.Id == x.RoleId && p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId
                                                  && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                                                  && official.Contains(p.Value)))
            .CountAsync(cancellationToken);
    }
}

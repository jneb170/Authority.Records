using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs;

/// <summary>
/// Loads an incident's property as the NIBRS check and the projection read it (roadmap 1.10N, D11 and D12): every property
/// involvement on the incident, in the incident's agency, whoever is asking (the view, review, the tracker in a request, or
/// the outbox processor with no user), so the projection cannot differ by viewer or by delivery path. Only entries in an
/// official role are in the list (D1); unlinked entries and other records' property are left out. Entries in a local role
/// are returned apart, by item number and role label only, for the messages of 074 and 078 (D18).
/// </summary>
/// <remarks>
/// Every read is pinned to the incident's jurisdiction and agency as well as going through the query filters, so the
/// outbox processor, whose filters are jurisdiction-wide, reads what a request does. The involvements carry no visibility
/// filter of their own: who may open the incident is decided before this runs. Two reads go past a filter, each for one
/// value: the live item's code, for RMS-012, past the item's agency filter (an item that cannot be told apart from others
/// is its entering agency's, 1.10 D6); and RMS-019's count, past the arrests' and citations' Visibility filter, so no
/// reader's scope or restrictions change it.
/// </remarks>
public static class IncidentNibrsProperty
{
    /// <summary>
    /// The incident's property entries in an official role, those in a local role, and the count of official-role entries on
    /// its linked arrests and citations.
    /// </summary>
    public static async Task<(IReadOnlyList<NibrsPropertyEntry> Entries, IReadOnlyList<NibrsLocalPropertyEntry> LocalEntries, int LinkedRecordPropertyCount)> LoadAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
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
                // D18: the role's label, for 074's and 078's messages about an item in a local role (a scalar read, as the
                // value is: SQLite has no APPLY for a two-column one).
                RoleLabel = db.PicklistItems
                    .Where(p => p.Id == x.RoleId && p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId
                                && p.PicklistType == PicklistTypes.PropertyInvolvementRole)
                    .Select(p => p.Label)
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

        // D18: a local role's entries are never reported; 074's and 078's messages name them (an item held as Evidence on a
        // drug case is the usual cause). An entry whose role is not in the agency's picklist is left out.
        var localEntries = rows
            .Where(r => r.Role is not null && PropertyInvolvementRoles.LossTypeOf(r.Role) is null
                        && !PropertyInvolvementRoles.NotItemRoles.Contains(r.Role))
            .OrderBy(r => r.ItemNumber).ThenBy(r => r.Id)
            .Select(r => new NibrsLocalPropertyEntry(r.Id, r.ItemNumber, string.IsNullOrWhiteSpace(r.RoleLabel) ? r.Role! : r.RoleLabel))
            .ToList();

        return (entries, localEntries, await LinkedRecordPropertyCountAsync(db, incident, itemIds, cancellationToken));
    }

    /// <summary>
    /// RMS-019's count (D1): entries in an official role on the arrests and citations linked to the incident, of the
    /// incident's agency. NIBRS reports property per incident, so these are never reported. The same whoever asks (D12):
    /// the links are read by the incident's id, not through the arrests a reader may open, and the arrests and citations
    /// past their Visibility filter (a read scope or a restriction would otherwise lower the count for one reader), which
    /// leaves a deleted one out and keeps the agency. An item the incident itself holds in an official role
    /// (<paramref name="reportedItemIds"/>) is reported already, so it is not counted. Nor is property on a sealed arrest or
    /// citation (roadmap 1.20; 3.3 D25), again whoever asks: the finding would say that there is one, and it is advice only,
    /// so nothing the state is sent changes with it (3.3 D24). It decides a count; nothing of those records is read.
    /// </summary>
    private static Task<int> LinkedRecordPropertyCountAsync(IApplicationDbContext db, Incident incident, IReadOnlyList<Guid> reportedItemIds,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = incident.JurisdictionId;
        var agencyId = incident.AgencyId;
        var incidentId = incident.Id;
        var official = PropertyInvolvementRoles.OfficialLossTypes.ToList();
        var sealedRecords = SealedRecords.Ids(db);
        return db.PropertyInvolvements.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Visibility])
            .Where(x => x.JurisdictionId == jurisdictionId && x.AgencyId == agencyId && x.UnlinkedAtUtc == null
                        && !reportedItemIds.Contains(x.PropertyItemId) && !sealedRecords.Contains(x.OwnerId))
            .Where(x => (x.OwnerType == InvolvementOwnerTypes.Arrest
                         && db.IncidentArrestLinks.Any(l => l.IncidentId == incidentId && l.ArrestId == x.OwnerId && l.JurisdictionId == jurisdictionId)
                         && db.Arrests.Any(a => a.Id == x.OwnerId && a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId))
                        || (x.OwnerType == InvolvementOwnerTypes.Citation
                            && db.IncidentCitationLinks.Any(l => l.IncidentId == incidentId && l.CitationId == x.OwnerId && l.JurisdictionId == jurisdictionId)
                            && db.Citations.Any(c => c.Id == x.OwnerId && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId)))
            .Where(x => db.PicklistItems.Any(p => p.Id == x.RoleId && p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId
                                                  && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                                                  && official.Contains(p.Value)))
            .CountAsync(cancellationToken);
    }
}

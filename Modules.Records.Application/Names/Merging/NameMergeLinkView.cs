using Modules.Records.Application.Cases.Filing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging;

/// <summary>
/// Which of a name merge's links on agency records the current user can see (roadmap 1.3, D35): links on their own
/// agency's records, of a type they can read, a deleted record only for those who may see deleted ones (D30), and a
/// person on a report only with a report they can see. Counts that describe a shared name's links (a merge's report
/// links moved, an unmerge's counts, a merge's entry count) count only these, as the merge preview does, so a reader
/// cannot learn that another agency's report names the person. The names' own changes (fields, detail rows, photos,
/// employer references) are the shared index's (D29) and are counted whoever's they are, but for a detail row or a photo that a report
/// closed to the reader told of (3.3 D18).
/// </summary>
internal sealed class NameMergeLinkView
{
    /// <summary>
    /// The query filters a merge and its undoing switch off on incidents, arrests and citations: they move the person's
    /// links on every record, whoever is merging. Another agency's (the index is shared by the jurisdiction), a deleted
    /// one (so a restored record points at the right name), and a restricted one the reviewer may not see (roadmap 1.3:
    /// a link left behind would split the person's history, and say by its absence that a hidden record exists). What
    /// the reviewer is told of them is this view's to decide, and it sees no more than the reviewer does; taking part
    /// in a record this way gives no access to it (<c>RecordRestrictionStamper</c>).
    /// </summary>
    public static readonly string[] EveryRecord = [QueryFilterNames.Agency, QueryFilterNames.SoftDelete, QueryFilterNames.Visibility];

    private readonly HashSet<(string Kind, Guid Id)> _visible;
    private readonly HashSet<Guid> _visibleIncidents;

    private NameMergeLinkView(HashSet<(string Kind, Guid Id)> visible, HashSet<Guid> visibleIncidents)
    {
        _visible = visible;
        _visibleIncidents = visibleIncidents;
    }

    /// <summary>True when the user can see the link an entry recorded, or the entry is a change to the names themselves.</summary>
    public bool Sees(NameMergeEntry entry) => Sees(entry.Kind, entry.ItemId, entry.Detail);

    /// <summary>
    /// True when the user can see the link of <paramref name="kind"/> on <paramref name="itemId"/> (an arrest, citation,
    /// filing or involvement), or on the incident <paramref name="detail"/> names (a NIBRS victim or offender), or the
    /// kind is not a link on agency records.
    /// </summary>
    public bool Sees(string kind, Guid? itemId, string? detail) => kind switch
    {
        NameMergeEntryKinds.IncidentVictim or NameMergeEntryKinds.IncidentOffender =>
            Guid.TryParse(detail, out var incidentId) && _visibleIncidents.Contains(incidentId),
        _ when NameMergeEntryKinds.IsReportLink(kind) => itemId is { } id && _visible.Contains((kind, id)),
        _ => true,
    };

    /// <summary>
    /// The user's agency's filings on a case they can see: a case follows its incident (D30), so a filing on a deleted
    /// incident's case only for those who may see deleted incidents; and the case itself must be within the user's case
    /// read scope (roadmap 1.3, PR 5). Read for <see cref="Permissions.CaseRead"/> holders only; the merge preview counts
    /// these too.
    /// </summary>
    public static IQueryable<CaseFiling> FilingsOnVisibleCases(IApplicationDbContext db, RecordAccess access)
    {
        var agencyId = access.AgencyId;
        var incidents = db.IncidentReadModels.WhereVisibleTo(access);
        var cases = db.CaseReadModels.WhereVisibleTo(access);
        return db.CaseFilings.AsNoTracking().WhereArrestOpenTo(access)
            .Where(f => f.AgencyId == agencyId && incidents.Any(i => i.Id == f.IncidentId) && cases.Any(c => c.Id == f.CaseId));
    }

    /// <summary>
    /// How many of <paramref name="rows"/>, a name's rows of repeating detail, the user may be told of: not one learned from a report closed
    /// to them (3.3 D18), nor an organization's contact they may not see (<see cref="VisibleContactRowsAsync"/>).
    /// </summary>
    public static async Task<int> VisibleDetailRowsAsync(
        IApplicationDbContext db, IReadOnlyCollection<NameProfileItem> rows, CancellationToken cancellationToken)
    {
        var closed = await AgencyScopeExtensions.ClosedSourcesAsync(db.Access, rows.Select(r => r.SourceOwnerId), cancellationToken);
        var open = rows.Where(r => r.SourceOwnerId is not { } source || !closed.Contains(source)).ToList();
        var contacts = open.OfType<NameOrganizationContact>().ToList();
        return open.Count - contacts.Count + await VisibleContactRowsAsync(db, contacts, cancellationToken);
    }

    /// <summary>
    /// How many of an organization's contact rows (roadmap 1.13, D14) name someone the user may see in the name index. A
    /// contact is a second name, read only through the people view (A3), so a row naming a name hidden from the user (a
    /// juvenile-only person, D19) is moved by a merge but neither counted in its preview nor in its result.
    /// </summary>
    public static async Task<int> VisibleContactRowsAsync(
        IApplicationDbContext db, IReadOnlyCollection<NameOrganizationContact> rows, CancellationToken cancellationToken)
    {
        var visible = await VisibleNamesAsync(db, rows.Select(r => r.ContactNameId), cancellationToken);
        return rows.Count(r => visible.Contains(r.ContactNameId));
    }

    /// <summary>
    /// Which of <paramref name="nameIds"/> the user may see in the name index (D19: not a juvenile-only name they do not
    /// qualify for, not a deleted one): for counts of organization contact rows, never to show a name.
    /// </summary>
    public static async Task<HashSet<Guid>> VisibleNamesAsync(
        IApplicationDbContext db, IEnumerable<Guid> nameIds, CancellationToken cancellationToken)
    {
        var ids = nameIds.Distinct().ToList();
        if (ids.Count == 0)
            return [];
        return (await db.NameReadModels.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .Where(n => ids.Contains(n.Id))
            .Select(n => n.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>Looks up, for the current user, the records behind <paramref name="links"/>.</summary>
    public static async Task<NameMergeLinkView> LoadAsync(
        IApplicationDbContext db,
        IEnumerable<(string Kind, Guid? ItemId, string? Detail)> links,
        CancellationToken cancellationToken)
    {
        var access = db.Access;
        var visible = new HashSet<(string, Guid)>();
        var list = links.Where(l => NameMergeEntryKinds.IsReportLink(l.Kind)).ToList();
        if (list.Count == 0 || access.AgencyId == Guid.Empty)
            return new NameMergeLinkView(visible, []);

        List<Guid> Ids(string kind) => list.Where(l => l.Kind == kind && l.ItemId.HasValue).Select(l => l.ItemId!.Value).Distinct().ToList();
        void Add(string kind, IEnumerable<Guid> ids)
        {
            foreach (var id in ids)
                visible.Add((kind, id));
        }

        // Past the soft-delete filter, then WhereVisibleTo: the agency, the read permission, and a deleted record only
        // for those who may see it.
        var arrestIds = Ids(NameMergeEntryKinds.Arrest);
        if (arrestIds.Count > 0)
            Add(NameMergeEntryKinds.Arrest, await db.Arrests.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereVisibleTo(access)
                .Where(a => arrestIds.Contains(a.Id))
                .Select(a => a.Id)
                .ToListAsync(cancellationToken));

        var citationIds = Ids(NameMergeEntryKinds.Citation);
        if (citationIds.Count > 0)
            Add(NameMergeEntryKinds.Citation, await db.Citations.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereVisibleTo(access)
                .Where(c => citationIds.Contains(c.Id))
                .Select(c => c.Id)
                .ToListAsync(cancellationToken));

        var filingIds = Ids(NameMergeEntryKinds.CaseFiling);
        if (filingIds.Count > 0 && access.CanReadCases)
            Add(NameMergeEntryKinds.CaseFiling, await FilingsOnVisibleCases(db, access)
                .Where(f => filingIds.Contains(f.Id))
                .Select(f => f.Id)
                .ToListAsync(cancellationToken));

        // A person on a report goes with the report: the user's agency, a report type they can read, one they can see.
        var involvementIds = Ids(NameMergeEntryKinds.Involvement);
        var involvements = new List<(Guid Id, string OwnerType, Guid OwnerId)>();
        if (involvementIds.Count > 0)
        {
            var agencyId = access.AgencyId;
            involvements = (await db.NameInvolvements.AsNoTracking()
                    .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .Where(i => involvementIds.Contains(i.Id) && i.AgencyId == agencyId)
                    .Select(i => new { i.Id, i.OwnerType, i.OwnerId })
                    .ToListAsync(cancellationToken))
                .Where(i => access.CanReadOwner(i.OwnerType))
                .Select(i => (i.Id, i.OwnerType, i.OwnerId))
                .ToList();
        }

        // An owner of property on a report (D11) goes with the report too, and with the property read permission, as
        // the merge preview counts them.
        var propertyOwnerIds = Ids(NameMergeEntryKinds.PropertyOwner);
        var propertyOwners = new List<(Guid Id, string OwnerType, Guid OwnerId)>();
        if (propertyOwnerIds.Count > 0 && access.CanReadProperty)
        {
            var agencyId = access.AgencyId;
            propertyOwners = (await db.PropertyInvolvements.AsNoTracking()
                    .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .Where(i => propertyOwnerIds.Contains(i.Id) && i.AgencyId == agencyId)
                    .Select(i => new { i.Id, i.OwnerType, i.OwnerId })
                    .ToListAsync(cancellationToken))
                .Where(i => access.CanReadOwner(i.OwnerType))
                .Select(i => (i.Id, i.OwnerType, i.OwnerId))
                .ToList();
        }

        // The driver and owner a report records for a vehicle on it (roadmap 1.9, D12) go with the report too, and with the
        // vehicle read permission.
        var vehicleLinkIds = Ids(NameMergeEntryKinds.VehicleDriver).Concat(Ids(NameMergeEntryKinds.VehicleOwner)).Distinct().ToList();
        var vehicleLinks = new List<(Guid Id, string OwnerType, Guid OwnerId)>();
        if (vehicleLinkIds.Count > 0 && access.CanReadVehicles)
        {
            var agencyId = access.AgencyId;
            vehicleLinks = (await db.VehicleInvolvements.AsNoTracking()
                    .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                    .Where(i => vehicleLinkIds.Contains(i.Id) && i.AgencyId == agencyId)
                    .Select(i => new { i.Id, i.OwnerType, i.OwnerId })
                    .ToListAsync(cancellationToken))
                .Where(i => access.CanReadOwner(i.OwnerType))
                .Select(i => (i.Id, i.OwnerType, i.OwnerId))
                .ToList();
        }

        var owned = involvements.Concat(propertyOwners).Concat(vehicleLinks).ToList();
        var incidentIds = list
            .Where(l => l.Kind is NameMergeEntryKinds.IncidentVictim or NameMergeEntryKinds.IncidentOffender)
            .Select(l => Guid.TryParse(l.Detail, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Concat(owned.Where(i => i.OwnerType == InvolvementOwnerTypes.Incident).Select(i => i.OwnerId))
            .Distinct()
            .ToList();
        var visibleIncidents = incidentIds.Count == 0
            ? []
            : (await db.Incidents.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereVisibleTo(access)
                .Where(i => incidentIds.Contains(i.Id))
                .Select(i => i.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        var arrestOwners = owned.Where(i => i.OwnerType == InvolvementOwnerTypes.Arrest).Select(i => i.OwnerId).Distinct().ToList();
        var visibleArrestOwners = arrestOwners.Count == 0
            ? []
            : (await db.Arrests.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereVisibleTo(access)
                .Where(a => arrestOwners.Contains(a.Id))
                .Select(a => a.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        var citationOwners = owned.Where(i => i.OwnerType == InvolvementOwnerTypes.Citation).Select(i => i.OwnerId).Distinct().ToList();
        var visibleCitationOwners = citationOwners.Count == 0
            ? []
            : (await db.Citations.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .WhereVisibleTo(access)
                .Where(c => citationOwners.Contains(c.Id))
                .Select(c => c.Id)
                .ToListAsync(cancellationToken)).ToHashSet();

        bool OwnerVisible((Guid Id, string OwnerType, Guid OwnerId) i) => i.OwnerType switch
        {
            InvolvementOwnerTypes.Incident => visibleIncidents.Contains(i.OwnerId),
            InvolvementOwnerTypes.Arrest => visibleArrestOwners.Contains(i.OwnerId),
            InvolvementOwnerTypes.Citation => visibleCitationOwners.Contains(i.OwnerId),
            _ => false,
        };
        Add(NameMergeEntryKinds.Involvement, involvements.Where(OwnerVisible).Select(i => i.Id));
        Add(NameMergeEntryKinds.PropertyOwner, propertyOwners.Where(OwnerVisible).Select(i => i.Id));
        var visibleVehicleLinks = vehicleLinks.Where(OwnerVisible).Select(i => i.Id).ToList();
        Add(NameMergeEntryKinds.VehicleDriver, visibleVehicleLinks);
        Add(NameMergeEntryKinds.VehicleOwner, visibleVehicleLinks);

        return new NameMergeLinkView(visible, visibleIncidents);
    }
}

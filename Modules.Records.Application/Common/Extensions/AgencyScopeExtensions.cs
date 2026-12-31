using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Common.Extensions;

/// <summary>
/// Limits agency-owned records (incidents, arrests, citations, field contacts, cases, and the involvements that belong to their
/// report's agency) to what the current user may see (<see cref="RecordAccess"/>): the active agency, and only the
/// record types the user can read, so a type whose module is switched off or whose read permission the user lacks is
/// absent from every list, count and related-record query, not only from its own pages (roadmap 1.3). Names and
/// locations are a master index shared by every agency in the jurisdiction (issue #118), so they are limited by the
/// read permission alone. The aggregates are also covered by the Agency global query filter on AppDbContext.
/// <para>
/// Deleted records (D30): a deleted record is kept only for a user who may see that type's deleted records
/// (<see cref="RecordAccess.CanSeeDeletedIncidents"/> and the like). The incident and field contact read models keep deleted
/// records, so this is what hides them; the aggregates' SoftDelete filter hides deleted rows already, so the rule matters on an
/// aggregate query that switches it off (<c>IgnoreQueryFilters([QueryFilterNames.SoftDelete])</c>) to reach deleted
/// records: such a query applies <c>WhereVisibleTo</c> to keep them for those who may see them only.
/// </para>
/// </summary>
/// <remarks>Take the access once per query: <c>var access = db.Access;</c>.</remarks>
internal static class AgencyScopeExtensions
{
    public static IQueryable<IncidentReadModel> WhereVisibleTo(this IQueryable<IncidentReadModel> query, RecordAccess access)
    {
        if (!access.CanReadIncidents || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = access.CanSeeDeletedIncidents
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
        return query.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.Incident, x => x.Id, x => x.OwningUnitId);
    }

    public static IQueryable<ArrestReadModel> WhereVisibleTo(this IQueryable<ArrestReadModel> query, RecordAccess access)
        => !access.CanReadArrests || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId).WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
                .WhereInReadScope(access, RestrictableRecordTypes.Arrest, x => x.Id, x => x.OwningUnitId);

    public static IQueryable<CitationReadModel> WhereVisibleTo(this IQueryable<CitationReadModel> query, RecordAccess access)
        => !access.CanReadCitations || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId).WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
                .WhereInReadScope(access, RestrictableRecordTypes.Citation, x => x.Id, x => x.OwningUnitId);

    /// <summary>
    /// The agency's field contacts the user can read (roadmap 1.17, D17), with the module on and <c>fieldcontact.read</c> held.
    /// The read model keeps deleted contacts, as the incidents' does, so this is what hides them, and an expired one from everyone
    /// (D19; <see cref="WhereNotExpired{T}"/>). Every list, count and link of contacts reads through here.
    /// </summary>
    public static IQueryable<FieldContactReadModel> WhereVisibleTo(this IQueryable<FieldContactReadModel> query, RecordAccess access)
    {
        if (!access.CanReadFieldContacts || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = access.CanSeeDeletedFieldContacts
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
        return query.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.FieldContact, x => x.Id, x => x.OwningUnitId)
            .WhereNotExpired(access, x => x.Id, x => x.ContactedAtUtc);
    }

    /// <summary>
    /// The agency's cases the user can read; a case follows its incident's restrictions and grants (a unit or division grant
    /// covering it by its incident's unit or by the unit it is assigned to, <see cref="WhereCaseRestrictionsAllow{T}"/>), and
    /// the user's scopes for cases and for incidents (roadmap 1.3, PR 5).
    /// </summary>
    public static IQueryable<CaseReadModel> WhereVisibleTo(this IQueryable<CaseReadModel> query, RecordAccess access)
        => !access.CanReadCases || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId).WhereNotHeld(access, x => x.Id)
                .WhereCaseRestrictionsAllow(access, x => x.IncidentId, x => x.AssignedUnitId)
                .WhereCaseInReadScope(access, x => x.IncidentId, x => x.AssignedUnitId);

    /// <summary>
    /// Involvements of the agency's reports, only on report types the user can read, and only of names, locations,
    /// property and vehicles when the user can read that index.
    /// <para>
    /// A person on a report goes with the report (D30): the read model keeps the involvements of a deleted report, so
    /// a restore brings them back, and they are kept here only for a user who may see that type's deleted records, as
    /// <c>NameMergeLinkView</c> counts them. <paramref name="db"/> is the context <paramref name="query"/> comes from;
    /// its reports decide.
    /// </para>
    /// </summary>
    public static IQueryable<InvolvementReadModel> WhereVisibleTo(
        this IQueryable<InvolvementReadModel> query, RecordAccess access, IApplicationDbContext db)
    {
        var types = access.ReadableReportTypes;
        if (access.AgencyId == Guid.Empty || types.Count == 0)
            return query.Where(_ => false);

        var agencyId = access.AgencyId;
        var names = access.CanReadNames;
        var locations = access.CanReadLocations;
        // Property on a report is part of the property index (roadmap 1.10): without its read it is left out.
        var property = access.CanReadProperty;
        // A vehicle on a report is part of the vehicle index too (roadmap 1.9): without its read it is left out.
        var vehicles = access.CanReadVehicles;
        query = query.Where(x => x.AgencyId == agencyId
                                 && types.Contains(x.OwnerType)
                                 && (names || x.IndexType != MasterIndexTypes.Name)
                                 && (locations || x.IndexType != MasterIndexTypes.Location)
                                 && (property || x.IndexType != MasterIndexTypes.Property)
                                 && (vehicles || x.IndexType != MasterIndexTypes.Vehicle));

        // Asked of the read models, which have no query filters to be switched off: the incident's keeps a deleted
        // incident flagged, and a deleted arrest or citation leaves its own.
        if (!access.CanSeeDeletedIncidents)
            query = query.Where(x => x.OwnerType != InvolvementOwnerTypes.Incident
                                     || db.IncidentReadModels.Any(i => i.Id == x.OwnerId && !i.IsDeleted));
        if (!access.CanSeeDeletedArrests)
            query = query.Where(x => x.OwnerType != InvolvementOwnerTypes.Arrest || db.ArrestReadModels.Any(a => a.Id == x.OwnerId));
        if (!access.CanSeeDeletedCitations)
            query = query.Where(x => x.OwnerType != InvolvementOwnerTypes.Citation || db.CitationReadModels.Any(c => c.Id == x.OwnerId));
        // A person on a restricted report, or on one outside the user's read scope for its type, goes with the report.
        return query.WhereRestrictionsAllow(access, x => x.OwnerId).WhereInReadScope(access, x => x.OwnerType, x => x.OwnerId);
    }

    /// <summary>
    /// The shared name index, for users who can read names; a name that is only a juvenile subject only for those who
    /// qualify for Juvenile or can see one of its records (D15, <see cref="WhereNameAllows{T}"/>).
    /// </summary>
    public static IQueryable<NameReadModel> WhereVisibleTo(this IQueryable<NameReadModel> query, RecordAccess access)
        => access.CanReadNames ? query.WhereNameAllows(access, x => x.Id) : query.Where(_ => false);

    /// <summary>
    /// The people a protection order or a warrant names, for a reader who can read names, past D15 (roadmap 1.3, PR 4c
    /// fourth part): Family Code 86.001 keeps an order and the people on it before every officer who reads orders, and a
    /// warrant names its subject, so each shows the person whose name record is only a juvenile subject as it shows any
    /// other, and does not tell the reader which records are hidden. Only for the people of an order or warrant the reader
    /// may see (<c>ProtectionOrderPresenter</c>, <c>WarrantPresenter</c>); the name record itself stays not found.
    /// </summary>
    public static IQueryable<NameReadModel> ReadAsNamedOnOrder(this IQueryable<NameReadModel> query, RecordAccess access)
        => access.CanReadNames ? query : query.Where(_ => false);

    /// <summary>The shared location index, for users who can read locations.</summary>
    public static IQueryable<LocationReadModel> WhereVisibleTo(this IQueryable<LocationReadModel> query, RecordAccess access)
        => access.CanReadLocations ? query : query.Where(_ => false);

    /// <summary>
    /// The shared vehicle index, for users who can read vehicles (roadmap 1.14, D6). The read model's own Agency filter
    /// still keeps a vehicle with no VIN, plate or owner-applied number to the agency that entered it (1.9 D1).
    /// </summary>
    public static IQueryable<VehicleReadModel> WhereVisibleTo(this IQueryable<VehicleReadModel> query, RecordAccess access)
        => access.CanReadVehicles ? query : query.Where(_ => false);

    /// <summary>
    /// The shared property index, for users who can read property (roadmap 1.14, D6). The read model's own Agency filter
    /// still keeps an item that cannot be told apart from others like it to the agency that entered it (1.10 D6).
    /// </summary>
    public static IQueryable<PropertyItemReadModel> WhereVisibleTo(this IQueryable<PropertyItemReadModel> query, RecordAccess access)
        => access.CanReadProperty ? query : query.Where(_ => false);

    /// <summary>The agency's protection orders (roadmap 1.18), for users who can read them.</summary>
    public static IQueryable<ProtectionOrder> WhereVisibleTo(this IQueryable<ProtectionOrder> query, RecordAccess access)
        => !access.CanReadProtectionOrders || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The agency's warrants (roadmap 1.16), for users who can read them; a sealed warrant only for users who may read
    /// sealed warrants (D21).
    /// </summary>
    public static IQueryable<Warrant> WhereVisibleTo(this IQueryable<Warrant> query, RecordAccess access)
        => !access.CanReadWarrants || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : access.CanReadSealedWarrants
                ? query.Where(x => x.AgencyId == access.AgencyId)
                : query.Where(x => x.AgencyId == access.AgencyId && !x.IsSealed);

    public static IQueryable<Incident> WhereVisibleTo(this IQueryable<Incident> query, RecordAccess access)
    {
        if (!access.CanReadIncidents || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = access.CanSeeDeletedIncidents
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
        // The Visibility filter applies this already; repeated for a query that switches every filter off.
        return query.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.Incident, x => x.Id, x => x.OwningUnitId);
    }

    public static IQueryable<Arrest> WhereVisibleTo(this IQueryable<Arrest> query, RecordAccess access)
    {
        if (!access.CanReadArrests || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = access.CanSeeDeletedArrests
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
        // The Visibility filter applies this already; repeated for a query that switches every filter off.
        return query.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.Arrest, x => x.Id, x => x.OwningUnitId);
    }

    public static IQueryable<Citation> WhereVisibleTo(this IQueryable<Citation> query, RecordAccess access)
    {
        if (!access.CanReadCitations || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = access.CanSeeDeletedCitations
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
        // The Visibility filter applies this already; repeated for a query that switches every filter off.
        return query.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.Citation, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>The agency's field contacts the user can read (roadmap 1.17, D17), as <c>WhereVisibleTo</c> on their read model keeps them.</summary>
    public static IQueryable<FieldContact> WhereVisibleTo(this IQueryable<FieldContact> query, RecordAccess access)
    {
        if (!access.CanReadFieldContacts || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = access.CanSeeDeletedFieldContacts
            ? query.Where(x => x.AgencyId == agencyId && x.DisposedAtUtc == null)
            : query.Where(x => x.AgencyId == agencyId && x.DisposedAtUtc == null && !x.IsDeleted);
        // The Visibility filter applies the restrictions and the scope already, and the Disposed one that it is still there; repeated for a
        // query that switches every filter off. It does not apply the expiry, which a protective check (ReadToDecide) and a court order (WhereReadableDeletedOrNot) read past.
        return query.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId)
            .WhereInReadScope(access, RestrictableRecordTypes.FieldContact, x => x.Id, x => x.OwningUnitId)
            .WhereNotExpired(access, x => x.Id, x => x.ContactedAtUtc);
    }

    /// <summary>
    /// The agency's expired field contacts (roadmap 1.17, D17 and D19), which <c>WhereVisibleTo</c> keeps from everyone: read for the
    /// retention queue and the view and holds opened from it, by holders of <c>fieldcontact.manage</c>, and nowhere else. Deleted ones are
    /// among them, since they are disposed of on the same clock, and so are those outside the reader's own read scope, as the
    /// permission is held for the whole agency. A contact restricted from the reader is not.
    /// </summary>
    public static IQueryable<FieldContactReadModel> ReadExpired(this IQueryable<FieldContactReadModel> query, RecordAccess access)
    {
        if (!access.ManagesFieldContactRetention)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.Where(x => x.AgencyId == agencyId).WhereExpired(access, x => x.Id, x => x.ContactedAtUtc)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>
    /// The aggregates <see cref="ReadExpired(IQueryable{FieldContactReadModel}, RecordAccess)"/> keeps the rows of. It switches the
    /// SoftDelete and Visibility filters off for the whole query, so nothing else is joined to it.
    /// </summary>
    public static IQueryable<FieldContact> ReadExpired(this IQueryable<FieldContact> query, RecordAccess access)
    {
        if (!access.ManagesFieldContactRetention)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
            .Where(x => x.AgencyId == agencyId && x.DisposedAtUtc == null)
            .WhereExpired(access, x => x.Id, x => x.ContactedAtUtc)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>
    /// The agency's field contacts with a hold nobody released (roadmap 1.17, D19) that are not expired, for the same readers and places as
    /// <see cref="ReadExpired(IQueryable{FieldContactReadModel}, RecordAccess)"/>, and as wide: a hold on a deleted contact, or on one outside
    /// the reader's own read scope, has to be found again to be released. A contact restricted from the reader is not among them.
    /// </summary>
    public static IQueryable<FieldContactReadModel> ReadHeld(this IQueryable<FieldContactReadModel> query, RecordAccess access)
    {
        if (access is not { ManagesFieldContactRetention: true, FieldContactKeeping.Holds: { } holds })
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.Where(x => x.AgencyId == agencyId && holds.Any(h => h.FieldContactId == x.Id && h.ReleasedAtUtc == null))
            .WhereNotExpired(access, x => x.Id, x => x.ContactedAtUtc)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>
    /// The aggregates <see cref="ReadHeld(IQueryable{FieldContactReadModel}, RecordAccess)"/> keeps the rows of. It switches the SoftDelete
    /// and Visibility filters off for the whole query, so nothing else is joined to it.
    /// </summary>
    public static IQueryable<FieldContact> ReadHeld(this IQueryable<FieldContact> query, RecordAccess access)
    {
        if (access is not { ManagesFieldContactRetention: true, FieldContactKeeping.Holds: { } holds })
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility])
            .Where(x => x.AgencyId == agencyId && x.DisposedAtUtc == null
                && holds.Any(h => h.FieldContactId == x.Id && h.ReleasedAtUtc == null))
            .WhereNotExpired(access, x => x.Id, x => x.ContactedAtUtc)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>
    /// How many of the agency's contacts are expired and restricted from a reader of the retention queue, who is told that they are
    /// there for somebody else to decide on. Of a sealed one nothing is said: it does not expire (<see cref="FieldContactKept"/>).
    /// </summary>
    public static IQueryable<FieldContactReadModel> ExpiredButRestricted(this IQueryable<FieldContactReadModel> query, RecordAccess access)
    {
        if (!access.ManagesFieldContactRetention)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        var expired = query.Where(x => x.AgencyId == agencyId).WhereExpired(access, x => x.Id, x => x.ContactedAtUtc);
        var open = expired.WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId).Select(x => x.Id);
        return expired.Where(x => !open.Contains(x.Id));
    }

    /// <summary>
    /// Leaves out the field contacts past their retention period that nothing keeps (roadmap 1.17, D19): expired ones, on no list, search,
    /// count or page for anyone (D17). Worked out in the query from the agency's cut-offs, so a shorter period, a hold whose review date
    /// passes and a report deleted or restored each act at once; nothing is stored and nothing removed. Not applied in system mode, as the
    /// restrictions are not.
    /// </summary>
    internal static IQueryable<T> WhereNotExpired<T>(
        this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> contactId, Expression<Func<T, DateTime>> contactedAtUtc)
        => FieldContactKept(access) is { } kept ? query.Where(Of(kept, contactId, contactedAtUtc)) : query;

    /// <summary>The rows <see cref="WhereNotExpired{T}"/> leaves out; none in system mode.</summary>
    private static IQueryable<T> WhereExpired<T>(
        this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> contactId, Expression<Func<T, DateTime>> contactedAtUtc)
    {
        if (FieldContactKept(access) is not { } kept)
            return query.Where(_ => false);
        var keeps = Of(kept, contactId, contactedAtUtc);
        return query.Where(Expression.Lambda<Func<T, bool>>(Expression.Not(keeps.Body), keeps.Parameters[0]));
    }

    private static Expression<Func<T, bool>> Of<T>(
        Expression<Func<Guid, DateTime, bool>> kept, Expression<Func<T, Guid>> contactId, Expression<Func<T, DateTime>> contactedAtUtc)
    {
        var parameter = contactId.Parameters[0];
        var at = new ReplaceParameter(contactedAtUtc.Parameters[0], parameter).Visit(contactedAtUtc.Body);
        return Expression.Lambda<Func<T, bool>>(
            new ReplaceParameter(kept.Parameters[1], at).Visit(new ReplaceParameter(kept.Parameters[0], contactId.Body).Visit(kept.Body)), parameter);
    }

    /// <summary>
    /// Whether a field contact is kept today (D19): within its period, a juvenile's within the shorter one; or tied to an incident, arrest
    /// or citation that is not deleted; or on hold, its review date not yet past. One a court sealed, or that a court order is taking away,
    /// is kept too, whatever its age: what happens to it is the court's to say. Null when nothing expires for this access.
    /// </summary>
    private static Expression<Func<Guid, DateTime, bool>>? FieldContactKept(RecordAccess access)
    {
        if (SystemAccess.IsActive || access.FieldContactCutoffs == FieldContactCutoffs.Never)
            return null;
        var (today, before, juvenileBefore) = access.FieldContactCutoffs;
        // Without the tables to ask, only a contact within the shorter period is known to be kept (fails closed).
        if (access is not { FieldContactKeeping: { } keeping, RestrictedRecords: { } restricted })
            return (_, at) => at >= juvenileBefore;
        var (holds, links) = keeping;
        const int juvenile = (int)RecordRestrictions.Juvenile;
        const int courts = (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder);
        return (id, at) => at >= juvenileBefore
            || (at >= before && !restricted.Any(r => r.RecordId == id && (r.Restrictions & juvenile) != 0))
            || links.Any(l => l.FieldContactId == id)
            || holds.Any(h => h.FieldContactId == id && h.ReleasedAtUtc == null && h.ReviewOn >= today)
            || restricted.Any(r => r.RecordId == id && (r.Restrictions & courts) != 0);
    }

    /// <summary>
    /// The shared name index (D29) for users who can read names; a deleted name only for those who may see deleted
    /// names (D30), jurisdiction-wide. For a query that switches the SoftDelete filter off to reach deleted names.
    /// </summary>
    public static IQueryable<Name> WhereVisibleTo(this IQueryable<Name> query, RecordAccess access)
    {
        if (!access.CanReadNames)
            return query.Where(_ => false);
        // The Visibility filter applies D15 already; repeated for a query that switches every filter off.
        query = query.WhereNameAllows(access, x => x.Id);
        return access.CanSeeDeletedNames ? query : query.Where(x => !x.IsDeleted);
    }

    /// <summary>The shared location index (D29); a deleted location only for those who may see deleted locations (D30).</summary>
    public static IQueryable<Location> WhereVisibleTo(this IQueryable<Location> query, RecordAccess access)
    {
        if (!access.CanReadLocations)
            return query.Where(_ => false);
        return access.CanSeeDeletedLocations ? query : query.Where(x => !x.IsDeleted);
    }

    /// <summary>
    /// Narratives, by deletion alone (D30): a deleted narrative only for those who may see deleted narratives. Who may
    /// read a narrative at all is its owner's question (<c>AgencyRecordAccess.CanAccessNarrativeAsync</c>).
    /// </summary>
    public static IQueryable<Narrative> WhereVisibleTo(this IQueryable<Narrative> query, RecordAccess access)
        => access.CanSeeDeletedNarratives ? query : query.Where(x => !x.IsDeleted);

    /// <summary>
    /// The active agency's NIBRS report states (roadmap 1.2) whose source record type the user can read: an incident's
    /// report needs <c>incident.read</c>, a Group B report <c>arrest.read</c> or <c>citation.read</c>, as its source.
    /// A report on a restricted source (roadmap 1.3, D17) goes with it: listed only for a user who may see the source.
    /// <para>
    /// A report is not part of its source for the deleted-record rule (D30, the ruling of 2026-11-29): it stays listed
    /// after its source is deleted, for the same readers, because that is when the state must be asked to delete it, and
    /// that duty is <c>nibrs.report</c>'s, not the duty of whoever may restore the record. The row names the report by
    /// the keys the state accepted it under; the deleted record itself stays "not found" for a reader who may not see it.
    /// </para>
    /// </summary>
    public static IQueryable<NibrsReportState> WhereVisibleTo(this IQueryable<NibrsReportState> query, RecordAccess access)
    {
        if (access.AgencyId == Guid.Empty || !(access.CanReadIncidents || access.CanReadArrests || access.CanReadCitations))
            return query.Where(_ => false);

        var agencyId = access.AgencyId;
        var incidents = access.CanReadIncidents;
        var arrests = access.CanReadArrests;
        var citations = access.CanReadCitations;
        return query.Where(x => x.AgencyId == agencyId
                                && ((incidents && x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Incident)
                                    || (arrests && x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Arrest)
                                    || (citations && x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Citation)))
            .WhereRestrictionsAllow(access, x => x.SourceId)
            // A report goes with its source for the read scope too (roadmap 1.3, PR 5).
            .WhereInReadScope(access, RestrictableRecordTypes.Incident,
                x => x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Incident, x => x.SourceId)
            .WhereInReadScope(access, RestrictableRecordTypes.Arrest,
                x => x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Arrest, x => x.SourceId)
            .WhereInReadScope(access, RestrictableRecordTypes.Citation,
                x => x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Citation, x => x.SourceId);
    }

    // ---- A duty that outlives the record's deletion ----
    //
    // D30 hides a deleted record from everyone but who may restore it. One duty survives the deletion and belongs to
    // someone else: the state must be asked to delete the NIBRS report of a deleted record (roadmap 1.2), which is the work
    // of nibrs.report. A second is a court order (roadmap 1.20 and 3.3, D8): an order to destroy or seal reaches a
    // deleted record too, and the records clerk who puts it in the order's scope is not the one who may restore it.
    // A third is a field contact's tie to a report since deleted (roadmap 1.17), which stays its officer's to take away.
    // WhereReadableDeletedOrNot is the read for those three and nothing else: the read permission, the agency and the
    // record's restrictions still apply, and only the deleted-record rule is lifted. It decides whether the caller may act;
    // never select a deleted record's values through it to show them (the court order's scope line takes the number, for the
    // register's readers who could open the record; the contact's view, for those who may see that type's deleted records).

    /// <summary>The active agency's incidents the user could read were none of them deleted. See the note above.</summary>
    public static IQueryable<Incident> WhereReadableDeletedOrNot(this IQueryable<Incident> query, RecordAccess access)
    {
        if (!access.CanReadIncidents || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == agencyId)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>The active agency's arrests the user could read were none of them deleted. See the note above.</summary>
    public static IQueryable<Arrest> WhereReadableDeletedOrNot(this IQueryable<Arrest> query, RecordAccess access)
    {
        if (!access.CanReadArrests || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == agencyId)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>The active agency's citations the user could read were none of them deleted. See the note above.</summary>
    public static IQueryable<Citation> WhereReadableDeletedOrNot(this IQueryable<Citation> query, RecordAccess access)
    {
        if (!access.CanReadCitations || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == agencyId)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>The active agency's field contacts the user could read were none of them deleted. See the note above.</summary>
    public static IQueryable<FieldContact> WhereReadableDeletedOrNot(this IQueryable<FieldContact> query, RecordAccess access)
    {
        if (!access.CanReadFieldContacts || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == agencyId)
            .WhereRestrictionsAllow(access, x => x.Id, x => x.OwningUnitId);
    }

    /// <summary>The active agency's public information requests, for users who can read the request log (roadmap 1.19).</summary>
    public static IQueryable<ReleaseRequest> WhereVisibleTo(this IQueryable<ReleaseRequest> query, RecordAccess access)
        => !access.CanReadRelease || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's victim pseudonyms on incidents the user can read. To decide a protection (a release copy, a
    /// print), use <see cref="ReadToDecide(IQueryable{VictimPseudonym}, RecordAccess)"/> instead.
    /// </summary>
    public static IQueryable<VictimPseudonym> WhereVisibleTo(this IQueryable<VictimPseudonym> query, RecordAccess access)
        => !access.CanReadIncidents || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId && x.OwnerType == InvolvementOwnerTypes.Incident);

    /// <summary>
    /// The active agency's digital evidence references on incidents, for users who can read incidents (roadmap 1.11, D22). Whether
    /// this user sees the incident itself (its restrictions, its scope) is the caller's to ask, as for a pseudonym.
    /// </summary>
    public static IQueryable<DigitalEvidenceReference> WhereVisibleTo(this IQueryable<DigitalEvidenceReference> query, RecordAccess access)
        => !access.CanReadIncidents || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's court orders, for users who can read the register (roadmap 1.20, decision D21). The register
    /// names people a court has ordered the agency to forget or to shield, so no other permission opens it. An order to seal is worked by all of them
    /// until it is carried out; from then on, and after a lift, only a custodian of records sees it, whatever its lines did: it says whose records are
    /// sealed. An order that lets somebody see sealed records says the same from its logging, so only a custodian ever sees one (D19), nor one to destroy a record kept closed (PR 7b-4). Written here alone.
    /// </summary>
    public static IQueryable<CourtOrder> WhereVisibleTo(this IQueryable<CourtOrder> query, RecordAccess access)
    {
        if (!access.CanReadCourtOrders || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var ofAgency = query.Where(x => x.AgencyId == access.AgencyId);
        return access.SealedRecordsHidden
            ? ofAgency.Where(x => x.Effect != CourtOrders.Inspect && x.OfRetainedLineId == null && (x.Effect != CourtOrders.Seal || x.CarriedOutAtUtc == null))
            : ofAgency;
    }

    /// <summary>
    /// The active agency's evidence items the user sees (roadmap 1.11, D23 and D24): none without <c>evidence.read</c> (its
    /// module on); those its scope covers (<see cref="EvidenceInScope"/>); and of those taken in from a report that carries a
    /// restriction (juvenile, sensitive or internal), only what a holder of <c>evidence.custody</c> sees within that scope,
    /// or a user who qualifies for the report (<see cref="WhereEvidenceReportAllows{T}"/>: the categories they hold, their part in
    /// it, or its access list). Of a sealed report, only a custodian of records: the property room is told of its items by
    /// <see cref="WhereTagOnlyTo"/>. A custodian of evidence who does not qualify sees the
    /// item and its chain, never the report: whether a read may name the report is the report's own read
    /// (<c>EvidenceItemViews.VisibleReportsAsync</c>: its type, scope, restrictions and deletion). Another agency's item is
    /// never seen, whatever the property item it holds. Every read, count and list of items, and every command's lookup of the
    /// items it names, goes through this, so an item the user may not see reads as one that does not exist.
    /// </summary>
    public static IQueryable<EvidenceItem> WhereVisibleTo(this IQueryable<EvidenceItem> query, RecordAccess access) =>
        query.WhereEvidenceReadCovers(access).WhereEvidenceReportAllows(access, i => i.OwnerId);

    /// <summary>
    /// The items a holder of <c>evidence.custody</c> is told of by their tag, their shelf and "legal hold" alone (roadmap 1.20; the owner's
    /// ruling of 23 December 2026): those <c>evidence.read</c>'s scope covers that were taken in from a report whose seal is closed to them.
    /// None for anyone else, to whom such an item is one that does not exist, nor for a custodian of records, who sees it in full. Never
    /// one <see cref="WhereVisibleTo(IQueryable{EvidenceItem}, RecordAccess)"/> shows: whoever asks for these shows no more of them.
    /// </summary>
    internal static IQueryable<EvidenceItem> WhereTagOnlyTo(this IQueryable<EvidenceItem> query, RecordAccess access) =>
        access.IsToldOfSealedEvidence() ? query.WhereEvidenceReadCovers(access).WhereReportSealedTo(access) : query.Where(_ => false);

    /// <summary>
    /// Both: the items the user sees and those they are told of by their tag alone. For a read that shows each as it may
    /// (<c>EvidenceItemRules.TagOnlyAmongAsync</c> says which are which).
    /// </summary>
    internal static IQueryable<EvidenceItem> WhereVisibleOrTagOnlyTo(this IQueryable<EvidenceItem> query, RecordAccess access) =>
        // The holder of evidence.custody sees every item in scope, but for the sealed ones they are told of.
        access.IsToldOfSealedEvidence() ? query.WhereEvidenceReadCovers(access) : query.WhereVisibleTo(access);

    /// <summary>True for a user who may be told of an item by its tag alone: a holder of <c>evidence.custody</c> to whom the agency's seals are closed.</summary>
    internal static bool IsToldOfSealedEvidence(this RecordAccess access) =>
        access.ScopeFor(Permissions.EvidenceCustody) is not null && access.EvidenceSealsHidden();

    /// <summary>
    /// The items taken in from a report whose seal is closed to the user (<see cref="SealsClosedTo"/>), whether or not they are told that
    /// there are any: to decide with what of a shared thing (a request, a hold) would tell of one.
    /// </summary>
    internal static IQueryable<EvidenceItem> WhereReportSealedTo(this IQueryable<EvidenceItem> query, RecordAccess access)
    {
        if (!access.EvidenceSealsHidden())
            return query.Where(_ => false);
        var closed = access.RestrictedRecords!.SealsClosedTo(access);
        return query.Where(i => closed.Contains(i.OwnerId));
    }

    /// <summary>An evidence item is its agency's own, as its report is: a custodian of records, of that agency, has none closed to them.</summary>
    private static bool EvidenceSealsHidden(this RecordAccess access) =>
        !SystemAccess.IsActive && !access.SeesEverySeal && access.SealedRecordsHidden;

    /// <summary>The active agency's items <c>evidence.read</c>'s scope covers, whatever mark their report carries: none without the permission.</summary>
    private static IQueryable<EvidenceItem> WhereEvidenceReadCovers(this IQueryable<EvidenceItem> query, RecordAccess access)
    {
        if (access.AgencyId == Guid.Empty || access.ScopeFor(Permissions.EvidenceRead) is not { } scope)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        query = query.Where(i => i.AgencyId == agencyId);
        return !SystemAccess.IsActive && EvidenceInScope(access, scope) is { } inScope ? query.Where(inScope) : query;
    }

    /// <summary>
    /// Of the items the user sees, those the scope at which they hold <paramref name="permission"/> covers, in the terms
    /// <c>evidence.read</c>'s scope has (<see cref="EvidenceInScope"/>): a second permission a role may hold for some records only
    /// (<c>records.print</c>, roadmap 1.11 PR 7a). None without the permission.
    /// </summary>
    internal static IQueryable<EvidenceItem> WhereScopeCovers(this IQueryable<EvidenceItem> query, RecordAccess access, string permission)
    {
        if (SystemAccess.IsActive)
            return query;
        if (access.ScopeFor(permission) is not { } scope)
            return query.Where(_ => false);
        return EvidenceInScope(access, scope) is { } inScope ? query.Where(inScope) : query;
    }

    /// <summary>
    /// The items <c>evidence.read</c> at <paramref name="scope"/> (as it applies in the agency, D8) covers (D23); null at agency
    /// scope, which lets every item through:
    /// <list type="bullet">
    /// <item><b>Own:</b> the user submitted it, holds it, or must receive it or confirm it as a witness (a submission handed to
    /// a custodian waits for them as its receiver).</item>
    /// <item><b>Assigned:</b> own, or the report it was taken in from is one whose case is assigned to them: they hold its
    /// investigator or open task assignee grant (roadmap 1.3, which writes those on the incident and the arrests and citations
    /// linked to it).</item>
    /// <item><b>Unit, division:</b> assigned, or the item is owned by a unit in their unit (or division) subtree, or by no unit
    /// (1.3, D9). An item's owning unit is its submitter's unit at intake.</item>
    /// </list>
    /// </summary>
    private static Expression<Func<EvidenceItem, bool>>? EvidenceInScope(RecordAccess access, PermissionScope scope)
    {
        if (scope == PermissionScope.Agency)
            return null;
        var me = access.UserId;
        Expression<Func<EvidenceItem, bool>> own = i =>
            i.SubmittedByUserId == me || i.HolderUserId == me || i.PendingReceiverUserId == me || i.PendingWitnessUserId == me;
        if (scope == PermissionScope.Own)
            return own;

        // A context without grants, or no user, covers their own items alone: it fails closed.
        var assigned = own;
        if (access.Grants is { } grants && me != Guid.Empty)
            assigned = i => i.SubmittedByUserId == me || i.HolderUserId == me || i.PendingReceiverUserId == me || i.PendingWitnessUserId == me
                            || grants.Any(g => g.RecordId == i.OwnerId && g.UserId == me
                                               && (g.Reason == RecordAccessReason.Investigator || g.Reason == RecordAccessReason.TaskAssignee));
        if (scope == PermissionScope.Assigned)
            return assigned;

        var units = (scope == PermissionScope.Unit ? access.UnitSubtree : access.DivisionSubtree).ToList();
        Expression<Func<EvidenceItem, bool>> owned = i => i.OwningUnitId == null || units.Contains(i.OwningUnitId.Value);
        var item = assigned.Parameters[0];
        return Expression.Lambda<Func<EvidenceItem, bool>>(
            Expression.OrElse(assigned.Body, new ReplaceParameter(owned.Parameters[0], item).Visit(owned.Body)), item);
    }

    /// <summary>
    /// Keeps the rows whose report (<paramref name="recordId"/>), the one an evidence item was taken in from, lets
    /// <paramref name="access"/>'s user see the item (D24): for a holder of <c>evidence.custody</c>, every row but those of a report whose
    /// seal is closed to them (the owner's ruling of 23 December 2026); otherwise a report
    /// that carries no restriction they do not qualify for, or one they took part in or are listed on, as
    /// <see cref="WhereRestrictionsAllow{T}(IQueryable{T}, RecordAccess, Expression{Func{T, Guid}})"/> tests it. What <see cref="WhereVisibleTo(IQueryable{EvidenceItem}, RecordAccess)"/> applies,
    /// and, for a decision about another user (one an act names), on their access carrying this context's restriction tables.
    /// </summary>
    internal static IQueryable<T> WhereEvidenceReportAllows<T>(this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> recordId)
    {
        Expression<Func<Guid, bool>>? allows;
        if (access.ScopeFor(Permissions.EvidenceCustody) is null)
            allows = RecordAllows(access);
        else if (!access.EvidenceSealsHidden())
            allows = null;
        else
        {
            var closed = access.RestrictedRecords!.SealsClosedTo(access);
            allows = id => !closed.Contains(id);
        }
        if (allows is null)
            return query;
        var body = new ReplaceParameter(allows.Parameters[0], recordId.Body).Visit(allows.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, recordId.Parameters[0]));
    }

    /// <summary>
    /// Keeps the rows whose restrictable record (an incident, arrest, citation or field contact id, picked by <paramref name="recordId"/>)
    /// the user may see (roadmap 1.3, D11 to D21): one that carries no restriction the user does not qualify for, or one
    /// they took part in. The same test as the aggregates' Visibility filter, in SQL as correlated <c>EXISTS</c>. A category
    /// the user holds at unit or division scope (PR 5, second part) qualifies them where the record's owning unit, looked up
    /// in its type's read model, is in their unit or division subtree, or it has none; a record with no read-model row there
    /// (a deleted arrest or citation) is then qualified for agency-wide only (fails closed).
    /// </summary>
    internal static IQueryable<T> WhereRestrictionsAllow<T>(
        this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> recordId)
    {
        if (RecordAllows(access) is not { } allows)
            return query;
        var body = new ReplaceParameter(allows.Parameters[0], recordId.Body).Visit(allows.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, recordId.Parameters[0]));
    }

    /// <summary>
    /// <see cref="WhereRestrictionsAllow{T}(IQueryable{T}, RecordAccess, Expression{Func{T, Guid}})"/> for rows that carry
    /// their record's owning unit (<paramref name="owningUnit"/>: the incident, arrest, citation and field contact aggregates and read
    /// models), which a unit or division grant then decides on without a lookup, deleted records included.
    /// </summary>
    internal static IQueryable<T> WhereRestrictionsAllow<T>(
        this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> recordId, Expression<Func<T, Guid?>> owningUnit)
        => query.WhereRestrictionsAllow(access, recordId, owningUnit, UnitOf.Owned);

    /// <summary>
    /// <see cref="WhereRestrictionsAllow{T}(IQueryable{T}, RecordAccess, Expression{Func{T, Guid}})"/> for cases, whose
    /// restrictions, grants and access list are their incident's (<paramref name="incidentId"/>): a restricted-access grant
    /// held at unit or division scope covers a case where its incident's owning unit, looked up in the incident read model, is
    /// within the user's unit or division subtree (or it has none), or where the unit the case is assigned to
    /// (<paramref name="assignedUnit"/>) is (owner, 6 December 2026, 15:41 UTC). An unassigned case is covered by its incident's
    /// unit alone. The same test as the Visibility filter on cases.
    /// </summary>
    internal static IQueryable<T> WhereCaseRestrictionsAllow<T>(
        this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> incidentId, Expression<Func<T, Guid?>> assignedUnit)
        => query.WhereRestrictionsAllow(access, incidentId, assignedUnit, UnitOf.LookedUpOrAssigned);

    private static IQueryable<T> WhereRestrictionsAllow<T>(
        this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> recordId, Expression<Func<T, Guid?>> unit, UnitOf unitOf)
    {
        if (RecordAllows(access, unitOf) is not { } allows)
            return query;
        var parameter = recordId.Parameters[0];
        var unitBody = new ReplaceParameter(unit.Parameters[0], parameter).Visit(unit.Body);
        var body = new ReplaceParameter(allows.Parameters[1], unitBody).Visit(
            new ReplaceParameter(allows.Parameters[0], recordId.Body).Visit(allows.Body));
        return query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    /// <summary>
    /// Keeps the rows the user may see for where they were learned (roadmap 1.20; 3.3 D18): details of a person or a vehicle in the
    /// shared index whose source, a report picked by <paramref name="sourceId"/>, is none or carries no mark that closes it to them.
    /// A row learned from a closed report is left out whole, value and source. A report that is only another agency's, or of a type the
    /// user does not read, is not closed: its row stays without naming it, as before.
    /// </summary>
    internal static IQueryable<T> WhereSourceAllows<T>(this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid?>> sourceId) =>
        SourceAllows(access, sourceId) is { } allows ? query.Where(allows) : query;

    /// <summary>
    /// The rows <see cref="WhereSourceAllows{T}"/> leaves out; none for a user from whom no record is closed. Asked of every detail of the
    /// index on each name search, so it starts from the closed records, few beside the details, and not from each detail.
    /// </summary>
    internal static IQueryable<T> WhereSourceCloses<T>(this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid?>> sourceId)
    {
        if (ClosedRecords(access) is not { } closed)
            return query.Where(_ => false);
        Expression<Func<Guid?, bool>> closes = id => id != null && closed.Contains(id.Value);
        return query.Where(Expression.Lambda<Func<T, bool>>(
            new ReplaceParameter(closes.Parameters[0], sourceId.Body).Visit(closes.Body), sourceId.Parameters[0]));
    }

    /// <summary>
    /// Which of <paramref name="sourceIds"/>, the reports details were learned from, are closed to the reader
    /// (<see cref="WhereSourceAllows{T}"/>): for details already read, to be changed or counted.
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>> ClosedSourcesAsync(
        RecordAccess access, IEnumerable<Guid?> sourceIds, CancellationToken cancellationToken)
    {
        var ids = sourceIds.OfType<Guid>().Distinct().ToList();
        return ids.Count == 0 || ClosedRecords(access) is not { } closed
            ? new HashSet<Guid>()
            : await closed.Where(id => ids.Contains(id)).ToHashSetAsync(cancellationToken);
    }

    private static Expression<Func<T, bool>>? SourceAllows<T>(RecordAccess access, Expression<Func<T, Guid?>> sourceId)
    {
        if (ClosedRecords(access) is not { } closed)
            return null;
        Expression<Func<Guid?, bool>> allows = id => id == null || !closed.Any(c => c == id.Value);
        return Expression.Lambda<Func<T, bool>>(
            new ReplaceParameter(allows.Parameters[0], sourceId.Body).Visit(allows.Body), sourceId.Parameters[0]);
    }

    /// <summary>
    /// The records a mark closes to the reader, of every agency (3.3 D18): those the records' own test does not let through, and, for a
    /// custodian of records, whom that test lets past every seal, the ones another agency sealed. Null where nobody in particular reads.
    /// </summary>
    private static IQueryable<Guid>? ClosedRecords(RecordAccess access)
    {
        if (SystemAccess.IsActive || access.SeesEverySeal)
            return null;
        var restricted = access.RestrictedRecords!;
        var agencyId = access.AgencyId;
        Expression<Func<RestrictedRecord, bool>> anothersSeal = r => (r.Restrictions & (int)RecordRestrictions.Sealed) != 0 && r.AgencyId != agencyId;
        if (RecordAllows(access) is not { } allows)
            return restricted.Where(anothersSeal).Select(r => r.RecordId);
        Expression<Func<RestrictedRecord, Guid>> recordId = r => r.RecordId;
        var record = recordId.Parameters[0];
        Expression closed = Expression.Not(new ReplaceParameter(allows.Parameters[0], recordId.Body).Visit(allows.Body));
        if (!access.SealedRecordsHidden)
            closed = Expression.OrElse(new ReplaceParameter(anothersSeal.Parameters[0], record).Visit(anothersSeal.Body), closed);
        return restricted.Where(Expression.Lambda<Func<RestrictedRecord, bool>>(closed, record)).Select(r => r.RecordId);
    }

    /// <summary>
    /// Of <paramref name="restricted"/>, the records whose seal closes them to the reader (3.3 D18): every sealed one, less, for a
    /// custodian of records, those of the agency they are signed in to. For what is shared by the agencies of a jurisdiction (a detail in
    /// the index, a photograph, the audit log); an agency's own records are never another's to read.
    /// </summary>
    /// <param name="asCustodian">
    /// As they are closed to a custodian of records of the reader's agency, whoever reads: for a question about a record that a custodian put on a court order,
    /// answered without saying of which record it is.
    /// </param>
    /// <param name="orNames">
    /// Also the names that stay closed by a mark of their own (<see cref="RestrictedRecord.NameStillClosed"/>). Only for a question about the rows that close a name
    /// (<see cref="JuvenileOnlyNameRecord"/>): such a mark is no record's seal, and once a live record opens the name it closes nothing (roadmap 1.20 PR 7b-4).
    /// </param>
    internal static IQueryable<Guid> SealsClosedTo(
        this IQueryable<RestrictedRecord> restricted, RecordAccess access, bool asCustodian = false, bool orNames = false)
    {
        var (all, agencyId) = (access.SealedRecordsHidden && !asCustodian, access.AgencyId);
        return restricted.Where(r => (r.Restrictions & (int)RecordRestrictions.Sealed) != 0 && (orNames || r.RecordType != CourtOrders.NameRecord)
            && (all || r.AgencyId != agencyId)).Select(r => r.RecordId);
    }

    /// <summary>The records' test on a record id (see <see cref="WhereRestrictionsAllow{T}(IQueryable{T}, RecordAccess, Expression{Func{T, Guid}})"/>); null when it lets every record through.</summary>
    private static Expression<Func<Guid, bool>>? RecordAllows(RecordAccess access)
        => RecordAllows(access, UnitOf.LookedUp) is { } allows
            ? Expression.Lambda<Func<Guid, bool>>(allows.Body, allows.Parameters[0])
            : null;

    /// <summary>Where a unit or division grant reads a restricted record's unit from (roadmap 1.3, PR 5, second part).</summary>
    private enum UnitOf
    {
        /// <summary>Looked up in the record type's read model; the test's second parameter is unused.</summary>
        LookedUp,

        /// <summary>The second parameter is the record's own owning unit (null: none, which every subtree covers, D9).</summary>
        Owned,

        /// <summary>
        /// A case: its incident's unit looked up, or the second parameter, the unit the case is assigned to (null: unassigned,
        /// which adds nothing).
        /// </summary>
        LookedUpOrAssigned,
    }

    /// <summary>
    /// The records' test on a record id and a unit the second parameter holds, read as <paramref name="unitOf"/> says; null
    /// when it lets every record through.
    /// </summary>
    private static Expression<Func<Guid, Guid?, bool>>? RecordAllows(RecordAccess access, UnitOf unitOf)
    {
        if (SystemAccess.IsActive || access.SeesEveryRestriction)
            return null;
        var restricted = access.RestrictedRecords!;
        var grants = access.Grants!;
        var unqualified = access.UnqualifiedRestrictions;
        var userId = access.UserId;
        var units = access.CoveringUnitIds.ToList();
        // Asked only of a record the user does not qualify for: a held or sealed one is closed to them whatever their part in it (1.20, D18 and D29).
        var held = access.HiddenWhateverTheirPart;
        Expression<Func<Guid, Guid?, bool>> template = access.AccessLists is not { } lists || units.Count == 0
            ? (id, unit) => !restricted.Any(r => r.RecordId == id && Lacks(r, unqualified, unit))
                            || (grants.Any(g => g.RecordId == id && g.UserId == userId)
                                && !restricted.Any(r => r.RecordId == id && (r.Restrictions & held) != 0))
            // A unit on the record's access list covers the user (PR 4c), as in the Visibility filter; an entry a unit's default
            // wrote lets them past its own category only.
            : (id, unit) => !restricted.Any(r => r.RecordId == id && Lacks(r, unqualified, unit))
                            || ((grants.Any(g => g.RecordId == id && g.UserId == userId)
                                 || lists.Any(l => l.RecordId == id && l.UnitId != null && units.Contains(l.UnitId.Value)
                                                   && (l.LimitedTo == null
                                                       || !restricted.Any(r => r.RecordId == id && Lacks(r, unqualified & ~l.LimitedTo.Value, unit)))))
                                && !restricted.Any(r => r.RecordId == id && (r.Restrictions & held) != 0));
        return (Expression<Func<Guid, Guid?, bool>>)new InlineLacks(access, unitOf).Visit(template);
    }

    /// <summary>
    /// A marker in <see cref="RecordAllows(RecordAccess, UnitOf)"/>'s template, replaced before EF Core sees it: true when the
    /// restricted record <paramref name="record"/> carries a category of <paramref name="mask"/> the user does not qualify for
    /// on it by permission, its owning unit being <paramref name="owningUnit"/> (or looked up).
    /// </summary>
    private static bool Lacks(RestrictedRecord record, int mask, Guid? owningUnit) => throw new InvalidOperationException("Replaced before translation.");

    /// <summary>
    /// Replaces <see cref="Lacks"/>: <c>(r.Restrictions &amp; mask) != 0</c> for a user who holds no category at unit or
    /// division scope; otherwise also not covered by those grants (PR 5, second part): the record's bits of the mask left once
    /// a covering grant's categories are taken away must still be some.
    /// </summary>
    private sealed class InlineLacks(RecordAccess access, UnitOf unitOf) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(AgencyScopeExtensions) || node.Method.Name != nameof(Lacks))
                return base.VisitMethodCall(node);
            var record = Visit(node.Arguments[0]);
            var mask = Visit(node.Arguments[1]);
            var unit = Visit(node.Arguments[2]);

            Expression<Func<RestrictedRecord, int, bool>> carries = (r, m) => (r.Restrictions & m) != 0;
            var body = Bind(carries, record, mask);
            if (!access.QualifiesByUnit)
                return body;

            var inUnits = (int)access.QualifiesInUnitSubtree;
            var inDivisions = (int)access.QualifiesInDivisionSubtree;
            Expression<Func<RestrictedRecord, int, bool>> pastUnits = (r, m) => (r.Restrictions & m & ~inUnits) == 0;
            Expression<Func<RestrictedRecord, int, bool>> pastDivisions = (r, m) => (r.Restrictions & m & ~inDivisions) == 0;
            // carries && !(in the division subtree && past division grants) && !(in the unit subtree && past unit grants)
            if (inDivisions != 0)
                body = Expression.AndAlso(body, Expression.Not(Expression.AndAlso(
                    Within(record, unit, access.DivisionSubtree), Bind(pastDivisions, record, mask))));
            return Expression.AndAlso(body, Expression.Not(Expression.AndAlso(
                Within(record, unit, access.UnitSubtree), Bind(pastUnits, record, mask))));
        }

        /// <summary>
        /// True when the record's owning unit is one of <paramref name="subtree"/>, or it has none (D9); for a case, also when the
        /// unit it is assigned to is one of them.
        /// </summary>
        private Expression Within(Expression record, Expression unit, IReadOnlyList<Guid> subtree)
        {
            var ids = subtree.ToList();
            if (unitOf == UnitOf.Owned)
            {
                Expression<Func<Guid?, bool>> within = u => u == null || ids.Contains(u.Value);
                return new ReplaceParameter(within.Parameters[0], unit).Visit(within.Body);
            }
            // Looked up in the record type's read model; a record with no row there is within nothing (fails closed), nor is another
            // agency's, with a unit or without: a unit or division grant reaches the reader's own agency (a detail in the shared index
            // can come from any).
            Expression lookedUpBody = Expression.Constant(false);
            if (access.RecordUnits is { } sources)
            {
                var agencyId = access.AgencyId;
                Expression<Func<RestrictedRecord, bool>> lookedUp = r => r.AgencyId == agencyId
                    && ((r.RecordType == RestrictableRecordTypes.Incident
                         && sources.Incidents.Any(i => i.Id == r.RecordId && (i.OwningUnitId == null || ids.Contains(i.OwningUnitId.Value))))
                        || (r.RecordType == RestrictableRecordTypes.Arrest
                            && sources.Arrests.Any(a => a.Id == r.RecordId && (a.OwningUnitId == null || ids.Contains(a.OwningUnitId.Value))))
                        || (r.RecordType == RestrictableRecordTypes.Citation
                            && sources.Citations.Any(c => c.Id == r.RecordId && (c.OwningUnitId == null || ids.Contains(c.OwningUnitId.Value))))
                        || (r.RecordType == RestrictableRecordTypes.FieldContact
                            && sources.FieldContacts.Any(f => f.Id == r.RecordId && (f.OwningUnitId == null || ids.Contains(f.OwningUnitId.Value)))));
                lookedUpBody = new ReplaceParameter(lookedUp.Parameters[0], record).Visit(lookedUp.Body);
            }
            if (unitOf == UnitOf.LookedUp)
                return lookedUpBody;
            // A case assigned to a unit within the subtree; an unassigned one adds nothing (its incident's unit decides).
            Expression<Func<Guid?, bool>> assigned = u => u != null && ids.Contains(u.Value);
            return Expression.OrElse(lookedUpBody, new ReplaceParameter(assigned.Parameters[0], unit).Visit(assigned.Body));
        }

        private static Expression Bind(Expression<Func<RestrictedRecord, int, bool>> template, Expression record, Expression mask)
            => new ReplaceParameter(template.Parameters[1], mask).Visit(new ReplaceParameter(template.Parameters[0], record).Visit(template.Body));
    }

    /// <summary>
    /// Keeps the rows whose name (picked by <paramref name="nameId"/>) the user may see under D15 (roadmap 1.3, PR 4c, fourth
    /// part), widened from Juvenile to every restriction (roadmap 1.20; 3.3 D18): a name some live record of which is closed to
    /// nobody, or one of whose records the user can see (of their agency, of a type they read, not deleted unless they may see
    /// deleted ones of its type, and passing <see cref="WhereRestrictionsAllow{T}(IQueryable{T}, RecordAccess, Expression{Func{T, Guid}})"/>),
    /// or a live record of which carries no mark that closes its names to them (<see cref="RecordAccess.NameClosingRestrictions"/>).
    /// The same test as the Visibility filter on names. Whether the user reads names at all is the caller's to check.
    /// </summary>
    internal static IQueryable<T> WhereNameAllows<T>(this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> nameId)
    {
        query = query.WhereNotHeld(access, nameId);
        if (access.SeesEveryName || SystemAccess.IsActive)
            return query;
        var allows = NameAllows(access);
        var body = new ReplaceParameter(allows.Parameters[0], nameId.Body).Visit(allows.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, nameId.Parameters[0]));
    }

    /// <summary>
    /// Leaves out the rows whose case or name record (picked by <paramref name="recordId"/>) is itself held for a court order
    /// (roadmap 1.20, D29), unless the user may open one. A report's is part of
    /// <see cref="WhereRestrictionsAllow{T}(IQueryable{T}, RecordAccess, Expression{Func{T, Guid}})"/>. It is asked for alone: any other mark on a
    /// name (<see cref="RestrictedRecord.NameStillClosed"/>) closes it as a record would, under D15, and not whatever else names them.
    /// </summary>
    internal static IQueryable<T> WhereNotHeld<T>(this IQueryable<T> query, RecordAccess access, Expression<Func<T, Guid>> recordId)
    {
        if (SystemAccess.IsActive || !access.HeldRecordsHidden || access.RestrictedRecords is not { } restricted)
            return query;
        Expression<Func<Guid, bool>> open = id => !restricted.Any(r => r.RecordId == id && (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0);
        var body = new ReplaceParameter(open.Parameters[0], recordId.Body).Visit(open.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, recordId.Parameters[0]));
    }

    /// <summary>
    /// The ids among <paramref name="nameIds"/> of names the user may not see: under D15, or held for a court order
    /// (<see cref="HeldNamesAsync"/>).
    /// </summary>
    internal static async Task<HashSet<Guid>> HiddenNamesAsync(
        IQueryable<JuvenileOnlyNameRecord> juvenileOnlyNames, RecordAccess access, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var held = await HeldNamesAsync(access, nameIds, cancellationToken);
        held.UnionWith(await HiddenByD15Async(juvenileOnlyNames, access, nameIds, cancellationToken));
        return held;
    }

    /// <summary>
    /// The ids among <paramref name="nameIds"/> of names held for a court order (roadmap 1.20, D29) that the user may not open, whether
    /// or not they see every other name.
    /// </summary>
    internal static async Task<HashSet<Guid>> HeldNamesAsync(
        RecordAccess access, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (SystemAccess.IsActive || nameIds.Count == 0 || !access.HeldRecordsHidden || access.RestrictedRecords is not { } restricted)
            return [];
        var ids = nameIds.Distinct().ToList();
        return await restricted.Where(r => ids.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0)
            .Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
    }

    /// <summary>The ids among <paramref name="nameIds"/> of names the user may not see under D15 alone; none when they see every name.</summary>
    private static async Task<HashSet<Guid>> HiddenByD15Async(
        IQueryable<JuvenileOnlyNameRecord> juvenileOnlyNames, RecordAccess access, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (access.SeesEveryName || SystemAccess.IsActive || nameIds.Count == 0)
            return [];
        var ids = nameIds.Distinct().ToList();
        var juvenileOnly = await juvenileOnlyNames.Where(j => ids.Contains(j.NameId)).Select(j => j.NameId).Distinct()
            .ToListAsync(cancellationToken);
        if (juvenileOnly.Count == 0)
            return [];
        var seen = await juvenileOnlyNames.Where(j => juvenileOnly.Contains(j.NameId)).Select(j => j.NameId).Distinct()
            .WhereNameAllows(access, id => id)
            .ToListAsync(cancellationToken);
        return juvenileOnly.Except(seen).ToHashSet();
    }

    /// <summary>
    /// D15's test on a name id: a name none of whose records carries a mark that closes its names to them, or one with a record the user
    /// can see, or with a live one that carries no such mark. What is asked of an expired field contact is asked once: each time more made
    /// PostgreSQL plan and compile the statement for a second longer. Only for an access that does not see every name
    /// (<see cref="RecordAccess.SeesEveryName"/> false), whose sources are all set. The same test as the Visibility filter on names.
    /// </summary>
    private static Expression<Func<Guid, bool>> NameAllows(RecordAccess access)
    {
        var names = access.JuvenileOnlyNames!;
        var agencyId = access.AgencyId;
        var types = access.NameOpeningTypes.ToList();
        var deleted = access.DeletedRestrictableTypesSeen.ToList();
        var restricted = access.RestrictedRecords!;
        var closing = access.NameClosingRestrictions;
        // Who is shown an expired contact in the retention queue sees who is on it.
        var unexpired = access.ManagesFieldContactRetention ? null : Unexpired(access);
        Expression<Func<Guid, bool>> template = id =>
            !names.Any(j => j.NameId == id && restricted.Any(r => r.RecordId == j.RecordId && (r.Restrictions & closing) != 0))
            || names.Any(j => j.NameId == id
                              && RecordUnexpired(j.AgencyId, j.RecordType, j.RecordId)
                              && ((!j.RecordDeleted && !restricted.Any(r => r.RecordId == j.RecordId && (r.Restrictions & closing) != 0))
                                  || (j.AgencyId == agencyId
                                      && types.Contains(j.RecordType)
                                      && (!j.RecordDeleted || deleted.Contains(j.RecordType))
                                      && RecordSeen(j.RecordId)
                                      && RecordInScope(j.RecordType, j.RecordId))));
        return (Expression<Func<Guid, bool>>)new InlineRecordSeen(RecordAllows(access), ReadScopeExtensions.ByTypeTest(access), unexpired).Visit(template);
    }

    /// <summary>A marker in <see cref="NameAllows"/>'s template, replaced by the records' test before EF Core sees it.</summary>
    private static bool RecordSeen(Guid recordId) => throw new InvalidOperationException("Replaced before translation.");

    /// <summary>
    /// A marker in <see cref="NameAllows"/>'s template, replaced by the read scope's test on a record's type and id (roadmap
    /// 1.3, PR 5) before EF Core sees it: a juvenile-only name's record outside the user's read scope does not show it.
    /// </summary>
    private static bool RecordInScope(string recordType, Guid recordId) => throw new InvalidOperationException("Replaced before translation.");

    /// <summary>
    /// A marker in <see cref="NameAllows"/>'s template, replaced by <see cref="Unexpired"/>'s test on a record's agency, type and id before
    /// EF Core sees it: an expired field contact opens a name no more than a deleted one does.
    /// </summary>
    private static bool RecordUnexpired(Guid agencyId, string recordType, Guid recordId) => throw new InvalidOperationException("Replaced before translation.");

    /// <summary>
    /// Whether a record, by its agency, type and id, is not one of the agency's expired field contacts (roadmap 1.17, D17), which nobody but
    /// who manages retention is shown. Another agency's contact is not judged: its periods are its own. Null when nothing expires for this access.
    /// </summary>
    private static Expression<Func<Guid, string, Guid, bool>>? Unexpired(RecordAccess access)
    {
        if (FieldContactKept(access) is null)
            return null;
        var agencyId = access.AgencyId;
        // Without the contacts to ask, none is known to be kept (fails closed). A reader of no agency has none, nor a jurisdiction for their holds' filter to ask by (a Super user).
        if (agencyId == Guid.Empty || access.RecordUnits?.FieldContacts.WhereNotExpired(access, c => c.Id, c => c.ContactedAtUtc) is not { } unexpired)
            return (agency, type, _) => type != RestrictableRecordTypes.FieldContact || agency != agencyId;
        return (agency, type, id) => type != RestrictableRecordTypes.FieldContact || agency != agencyId || unexpired.Any(c => c.Id == id);
    }

    /// <summary>
    /// Replaces <see cref="RecordSeen"/> with the records' test on its argument, <see cref="RecordInScope"/> with the read
    /// scope's and <see cref="RecordUnexpired"/> with the expiry's (each true when it lets every record through).
    /// </summary>
    private sealed class InlineRecordSeen(
        Expression<Func<Guid, bool>>? allows, Expression<Func<string, Guid, bool>>? inScope, Expression<Func<Guid, string, Guid, bool>>? unexpired) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType != typeof(AgencyScopeExtensions))
                return base.VisitMethodCall(node);
            if (node.Method.Name == nameof(RecordSeen))
            {
                var argument = Visit(node.Arguments[0]);
                return allows is null
                    ? Expression.Constant(true)
                    : new ReplaceParameter(allows.Parameters[0], argument).Visit(allows.Body);
            }
            if (node.Method.Name == nameof(RecordInScope))
            {
                var type = Visit(node.Arguments[0]);
                var id = Visit(node.Arguments[1]);
                return inScope is null
                    ? Expression.Constant(true)
                    : new ReplaceParameter(inScope.Parameters[1], id).Visit(new ReplaceParameter(inScope.Parameters[0], type).Visit(inScope.Body));
            }
            if (node.Method.Name == nameof(RecordUnexpired))
            {
                if (unexpired is null)
                    return Expression.Constant(true);
                var body = unexpired.Body;
                for (var i = 0; i < unexpired.Parameters.Count; i++)
                    body = new ReplaceParameter(unexpired.Parameters[i], Visit(node.Arguments[i])!).Visit(body);
                return body;
            }
            return base.VisitMethodCall(node);
        }
    }

    private sealed class ReplaceParameter(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    // ---- Reads to decide, not to show ----
    //
    // A protective check (withholding a juvenile's row, marking a print JUVENILE, a restriction decided from a linked
    // record) must not weaken because the caller sees less. ReadToDecide reads what the check needs whatever the
    // caller's read permissions, module switches and record restrictions, deleted rows included (a deleted name still holds a true date of
    // birth), but never outside the jurisdiction or, for agency-owned records, the caller's active agency. Its values
    // decide and are never shown: never select them into a DTO, a page, a CSV or a PDF, and take the ids from rows the
    // caller already got. Without an active agency nothing agency-owned is read, so the check must fail closed
    // (withhold) when it cannot decide. Prefer it to a bare IgnoreQueryFilters, so every such read is greppable. EF Core
    // switches a filter off for the WHOLE query: joined into another, it says WhereVisibleTo and !IsDeleted for the rest itself.

    /// <summary>The active agency's incidents, deleted ones included, read only to decide a protective check.</summary>
    public static IQueryable<Incident> ReadToDecide(this IQueryable<Incident> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's arrests, deleted ones included, read only to decide a protective check.</summary>
    public static IQueryable<Arrest> ReadToDecide(this IQueryable<Arrest> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's citations, deleted ones included, read only to decide a protective check.</summary>
    public static IQueryable<Citation> ReadToDecide(this IQueryable<Citation> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's field contacts, deleted ones included, read only to decide a protective check (roadmap 1.17, D18).</summary>
    public static IQueryable<FieldContact> ReadToDecide(this IQueryable<FieldContact> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's cases, those of deleted incidents included, read only to decide a protective check or to record
    /// an access to a restricted record (D22): a case follows its incident's restrictions.
    /// </summary>
    public static IQueryable<Case> ReadToDecide(this IQueryable<Case> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's court orders, whatever the caller's permission on the register, read only to decide whether one holds
    /// evidence (roadmap 1.11, D11). Who may learn that an order exists is <c>court-order.read</c>'s to say (D24, 3.3 D21).
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: "no order" would release what one holds.</exception>
    public static IQueryable<CourtOrder> ReadToDecide(this IQueryable<CourtOrder> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Holds cannot be read without an active agency.")
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The jurisdiction's names (a shared index, D29), deleted ones and those hidden from the caller as only a juvenile
    /// subject (D15) included, read only to decide a protective check. <paramref name="access"/> is taken for symmetry and
    /// so a later restriction can narrow it.
    /// </summary>
    public static IQueryable<Name> ReadToDecide(this IQueryable<Name> query, RecordAccess access)
        => query.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility]);

    /// <summary>
    /// The active agency's release copies, read only to decide (roadmap 1.19, D8): whether an issued copy under a request
    /// withholds under an exception that needs a ruling, whatever incidents the caller can see.
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: an empty read would look like no copy.</exception>
    public static IQueryable<ReleaseCopy> ReadToDecide(this IQueryable<ReleaseCopy> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's victim pseudonyms in force or withdrawn, read only to decide a protection (roadmap 1.19):
    /// a pseudonym victim's name is substituted whatever the caller can read. Filter to those in force.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Without an active agency. "No pseudonym" is the usual answer, so an empty read could not fail closed.
    /// </exception>
    public static IQueryable<VictimPseudonym> ReadToDecide(this IQueryable<VictimPseudonym> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's person involvements, read only to decide a protection (roadmap 1.19): a juvenile or a
    /// protected victim on an incident is found whatever the caller can read. Unlinked rows are the caller's to filter.
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: an empty read would look like no one on the report.</exception>
    public static IQueryable<NameInvolvement> ReadToDecide(this IQueryable<NameInvolvement> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's vehicle involvements, unlinked ones included, read only to decide a protection (roadmap 1.27): a vehicle a
    /// report ties to a protected victim is theirs whatever the caller can read.
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: an empty read would look like no vehicle of theirs.</exception>
    public static IQueryable<VehicleInvolvement> ReadToDecide(this IQueryable<VehicleInvolvement> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's property entries on its reports, unlinked ones included, read only to decide a protection (roadmap 1.27): a
    /// vehicle listed as a protected victim's property is theirs whatever the caller can read.
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: an empty read would look like no vehicle of theirs.</exception>
    public static IQueryable<PropertyInvolvement> ReadToDecide(this IQueryable<PropertyInvolvement> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The jurisdiction's vehicles (a shared index), deleted ones included, read only to decide a protection (roadmap 1.27: a protected
    /// victim's vehicle). <paramref name="access"/> is taken for symmetry, as for names.
    /// </summary>
    public static IQueryable<Vehicle> ReadToDecide(this IQueryable<Vehicle> query, RecordAccess access)
        => query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);

    /// <summary>
    /// The jurisdiction's locations (a shared index), deleted ones included, read only to decide a protection (roadmap
    /// 1.19: a protected person's recorded address). <paramref name="access"/> is taken for symmetry, as for names.
    /// </summary>
    public static IQueryable<Location> ReadToDecide(this IQueryable<Location> query, RecordAccess access)
        => query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);

    /// <summary>The active agency's arrest name copies, read only to decide a protection (a juvenile arrestee, D12).</summary>
    public static IQueryable<ArrestNameSnapshot> ReadToDecide(this IQueryable<ArrestNameSnapshot> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's citation name copies, read only to decide a protection (a juvenile cited, D12).</summary>
    public static IQueryable<CitationNameSnapshot> ReadToDecide(this IQueryable<CitationNameSnapshot> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's warrants, sealed and deleted ones included, whatever the caller's warrant permissions or the
    /// module's switch, read only to decide (roadmap 3.3 PR 3b: a court order's search for the person's other records,
    /// counted for a caller who cannot open them).
    /// </summary>
    public static IQueryable<Warrant> ReadToDecide(this IQueryable<Warrant> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's protection orders, deleted ones included, whatever the caller's permissions or the module's
    /// switch, read only to decide (roadmap 3.3 PR 3b, as for warrants).
    /// </summary>
    public static IQueryable<ProtectionOrder> ReadToDecide(this IQueryable<ProtectionOrder> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's release copies the caller may read (roadmap 1.19); the incident's own visibility is checked by the handler.</summary>
    public static IQueryable<ReleaseCopy> WhereVisibleTo(this IQueryable<ReleaseCopy> query, RecordAccess access)
        => access.CanReadRelease && access.AgencyId != Guid.Empty
            ? query.Where(x => x.AgencyId == access.AgencyId)
            : query.Where(_ => false);
}

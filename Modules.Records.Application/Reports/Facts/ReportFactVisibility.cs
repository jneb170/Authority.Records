using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Facts;

/// <summary>
/// Internal counts follow the reader's visibility, by the lists' own rule (roadmap 1.21, D10). Every query over the facts
/// keeps only the rows whose record is in that record type's visible set: a semi-join on the record id against the type's
/// own records, filtered by <c>WhereVisibleTo</c> on the aggregate, never on the read models (the maintenance rebuild
/// empties and refills those outside a transaction, and a report run then would count nothing). So the agency, the read
/// permission, the module, the restrictions and grants, and the read's scope (roadmap 1.3, PR 5), decide what a report
/// counts exactly as they decide what a list shows. There is no second copy of the rule. One read-model lookup remains, by
/// the aggregates' own filter: a case read at unit or division scope takes its incident's owning unit from the incident
/// read model, so during a rebuild such a reader counts only the cases their grants cover (it fails closed).
/// <para>
/// Take the access once per query (<c>var access = db.Access;</c>), as for the lists.
/// </para>
/// </summary>
public static class ReportFactVisibility
{
    /// <summary>Incident, offense and victim rows whose incident the reader may open.</summary>
    public static IQueryable<TFact> WhereVisibleTo<TFact>(this IQueryable<TFact> facts, IApplicationDbContext db, RecordAccess access)
        where TFact : IncidentFactColumns
    {
        var visible = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
        return facts.Where(f => visible.Contains(f.IncidentId));
    }

    /// <summary>Arrest and arrest charge rows whose arrest the reader may open.</summary>
    public static IQueryable<TFact> WhereArrestVisibleTo<TFact>(this IQueryable<TFact> facts, IApplicationDbContext db, RecordAccess access)
        where TFact : ArrestFactColumns
    {
        var visible = db.Arrests.WhereVisibleTo(access).Select(a => a.Id);
        return facts.Where(f => visible.Contains(f.ArrestId));
    }

    /// <summary>Citation and violation rows whose citation the reader may open.</summary>
    public static IQueryable<TFact> WhereCitationVisibleTo<TFact>(this IQueryable<TFact> facts, IApplicationDbContext db, RecordAccess access)
        where TFact : CitationFactColumns
    {
        var visible = db.Citations.WhereVisibleTo(access).Select(c => c.Id);
        return facts.Where(f => visible.Contains(f.CitationId));
    }

    /// <summary>
    /// Clearance rows the reader may count (D7, D11): the incident is one they may open, and so is the arrest or citation
    /// that cleared it. An incident cleared only through records the reader cannot open is, for them, not cleared.
    /// </summary>
    public static IQueryable<ClearanceFact> WhereVisibleTo(this IQueryable<ClearanceFact> facts, IApplicationDbContext db, RecordAccess access)
    {
        var incidents = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
        var arrests = db.Arrests.WhereVisibleTo(access).Select(a => a.Id);
        var citations = db.Citations.WhereVisibleTo(access).Select(c => c.Id);
        return facts.Where(f => incidents.Contains(f.IncidentId)
                                && ((f.SourceType == ReportFactRecordTypes.Arrest && arrests.Contains(f.SourceId))
                                    || (f.SourceType == ReportFactRecordTypes.Citation && citations.Contains(f.SourceId))));
    }

    /// <summary>
    /// The areas of one of the agency's layers that records are in, to be joined by the record's id to rows one of the others has let through: an area
    /// says where a record happened, and says nothing by itself of who may open it (roadmap 1.12, D20). None for a reader who may not read locations.
    /// </summary>
    public static IQueryable<ReportFactArea> AreasIn(this IApplicationDbContext db, RecordAccess access, Guid layerId)
    {
        var agencyId = access.AgencyId;
        return access.CanReadLocations
            ? db.ReportFactAreas.AsNoTracking().Where(a => a.LayerId == layerId && a.AgencyId == agencyId)
            : db.ReportFactAreas.AsNoTracking().Where(_ => false);
    }

    /// <summary>
    /// Case rows the reader may open, by the case list's rule: the agency's cases, for a reader who may read cases, each
    /// following its incident's restrictions and grants (a unit or division grant covering it by its incident's unit or by the
    /// unit it is assigned to).
    /// </summary>
    public static IQueryable<CaseFact> WhereVisibleTo(this IQueryable<CaseFact> facts, IApplicationDbContext db, RecordAccess access)
    {
        if (!access.CanReadCases || access.AgencyId == Guid.Empty)
            return facts.Where(_ => false);
        var agencyId = access.AgencyId;
        var visible = db.Cases.Where(c => c.AgencyId == agencyId)
            .WhereNotHeld(access, c => c.Id)
            .WhereCaseRestrictionsAllow(access, c => c.IncidentId, c => c.AssignedUnitId)
            .Select(c => c.Id);
        return facts.Where(f => visible.Contains(f.CaseId));
    }
}

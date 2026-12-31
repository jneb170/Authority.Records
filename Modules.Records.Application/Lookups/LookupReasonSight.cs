using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Lookups;

/// <summary>A record a lookup was run for, as this reader may be told of it.</summary>
/// <param name="Number">The number people know it by; null for one that is not there any more.</param>
/// <param name="IsOpen">It can be opened from here: it was not deleted, and the reader reads its type.</param>
internal sealed record ReasonRecord(string Type, Guid Id, string? Number, bool IsOpen);

/// <summary>
/// Which of the records lookups were run for this reader may be told of (roadmap 1G.1, D18). One they may not see (restricted, sealed, a juvenile's, outside their scope) is not
/// told of, and what was asked for it with it.
/// </summary>
/// <remarks>
/// Of a type of record they read at all, a reader is told of what its own page would show them. Of a type they do not read (an auditor reads no reports), they are told of what no
/// restriction closes, as the audit log tells them (1.3, D36): <c>lookup.audit</c> is what lets them read the log. That a record was deleted hides nothing, since the lookup was run
/// all the same; its restrictions still count. One that is gone altogether can say nothing of the marks it had, so it is told of only to who would see any juvenile, sensitive and internal
/// record (fails closed).
/// </remarks>
internal sealed class LookupReasonSight
{
    private readonly IReadOnlyDictionary<(string Type, Guid Id), ReasonRecord> _told;

    private LookupReasonSight(IReadOnlyDictionary<(string Type, Guid Id), ReasonRecord> told) => _told = told;

    /// <summary>The record as this reader may be told of it; null when they may not.</summary>
    public ReasonRecord? Of(string type, Guid id) => _told.GetValueOrDefault((type, id));

    /// <param name="ownList">For a list of one's own lookups: a type of record the person does not read any more is one whose records they lost.</param>
    public static async Task<LookupReasonSight> ForAsync(
        IApplicationDbContext db, IEnumerable<(string Type, Guid Id)> records, bool ownList, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var told = new Dictionary<(string Type, Guid Id), ReasonRecord>();
        foreach (var group in records.Distinct().GroupBy(r => r.Type, r => r.Id))
        {
            var (type, ids) = (group.Key, group.ToList());
            var reads = Reads(access, type);
            if (ownList && !reads)
                continue;
            foreach (var row in await Seen(db, access, type, ids, reads).ToListAsync(cancellationToken))
                told[(type, row.Id)] = new ReasonRecord(type, row.Id, row.Number, reads && !row.IsDeleted);
            var rest = ids.Where(id => !told.ContainsKey((type, id))).ToList();
            if (rest.Count == 0 || (access.UnqualifiedRestrictions & (int)(RecordRestrictions.Juvenile | RecordRestrictions.Sensitive | RecordRestrictions.Internal)) != 0)
                continue;
            var there = await There(db, type, rest).ToListAsync(cancellationToken);
            foreach (var gone in rest.Except(there))
                told[(type, gone)] = new ReasonRecord(type, gone, null, false);
        }
        return new LookupReasonSight(told);
    }

    private static bool Reads(RecordAccess access, string type) => type switch
    {
        AuditSubjects.Incident => access.CanReadIncidents,
        AuditSubjects.Arrest => access.CanReadArrests,
        AuditSubjects.Citation => access.CanReadCitations,
        AuditSubjects.FieldContact => access.CanReadFieldContacts,
        AuditSubjects.Case => access.CanReadCases,
        AuditSubjects.Warrant => access.CanReadWarrants,
        AuditSubjects.EvidenceItem => access.ScopeFor(Permissions.EvidenceRead) is not null,
        AuditSubjects.CallForService => access.CanReadCalls,
        _ => false,
    };

    private sealed record Row(Guid Id, string? Number, bool IsDeleted);

    /// <summary>
    /// Those of <paramref name="ids"/> the reader may be told of. The Visibility filter, which stays on, holds a report, a contact and a case to the reader's scope and to its
    /// restrictions, and to its restrictions alone for a type they do not read; the soft-delete filter alone is off.
    /// </summary>
    private static IQueryable<Row> Seen(IApplicationDbContext db, RecordAccess access, string type, List<Guid> ids, bool reads)
    {
        var agencyId = access.AgencyId;
        var reports = db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);
        return type switch
        {
            AuditSubjects.Incident => db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.AgencyId == agencyId && ids.Contains(r.Id))
                .Select(r => new Row(r.Id, r.IncidentNum, r.IsDeleted)),
            AuditSubjects.Arrest => db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.AgencyId == agencyId && ids.Contains(r.Id))
                .Select(r => new Row(r.Id, r.ArrestNum, r.IsDeleted)),
            AuditSubjects.Citation => db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.AgencyId == agencyId && ids.Contains(r.Id))
                .Select(r => new Row(r.Id, r.CitationNum, r.IsDeleted)),
            AuditSubjects.FieldContact => db.FieldContacts.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(r => r.AgencyId == agencyId && ids.Contains(r.Id)).WhereNotExpired(access, r => r.Id, r => r.ContactedAtUtc)
                .Select(r => new Row(r.Id, r.RecordNumber.ToString(), r.IsDeleted)),
            // A case is known by its report's number.
            AuditSubjects.Case => db.Cases.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(r => r.AgencyId == agencyId && ids.Contains(r.Id))
                .Select(r => new Row(r.Id, reports.Where(i => i.Id == r.IncidentId).Select(i => i.IncidentNum).FirstOrDefault(), r.IsDeleted)),
            AuditSubjects.Warrant => db.Warrants.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(r => r.AgencyId == agencyId && ids.Contains(r.Id) && (!r.IsSealed || access.CanReadSealedWarrants))
                .Select(r => new Row(r.Id, r.WarrantNumber, r.IsDeleted)),
            AuditSubjects.EvidenceItem => (reads ? db.EvidenceItems.AsNoTracking().WhereVisibleTo(access) : db.EvidenceItems.AsNoTracking().WhereEvidenceReportAllows(access, r => r.OwnerId))
                .Where(r => r.AgencyId == agencyId && ids.Contains(r.Id))
                .Select(r => new Row(r.Id, r.TagNumber, r.IsDeleted)),
            AuditSubjects.CallForService => (reads ? db.CallsForService.AsNoTracking().WhereVisibleTo(access, db) : UnreadCalls(db, access))
                .Where(r => r.AgencyId == agencyId && ids.Contains(r.Id))
                .Select(r => new Row(r.Id, r.CallNumber, r.IsDeleted)),
            _ => db.Incidents.Where(_ => false).Select(r => new Row(r.Id, null, false)),
        };
    }

    /// <summary>The calls whose type tells of no child, but for who sees every juvenile record, and none linked to a report that a restriction closes: for somebody who reads no calls.</summary>
    private static IQueryable<CallForService> UnreadCalls(IApplicationDbContext db, RecordAccess access)
    {
        var agencyId = access.AgencyId;
        var links = db.CallIncidentLinks.Where(l => l.AgencyId == agencyId);
        var open = links.WhereRestrictionsAllow(access, l => l.IncidentId).Select(l => l.Id);
        var calls = db.CallsForService.AsNoTracking().Where(c => c.AgencyId == agencyId && !links.Any(l => l.CallId == c.Id && !open.Contains(l.Id)));
        return access.QualifiesForUnownedJuvenile ? calls : calls.WhereTypeIsGeneral(db.GeneralCallTypes(agencyId));
    }

    /// <summary>Those of <paramref name="ids"/> that are still there, whoever may see them: read to decide, and told to nobody.</summary>
    private static IQueryable<Guid> There(IApplicationDbContext db, string type, List<Guid> ids)
    {
        string[] off = [QueryFilterNames.SoftDelete, QueryFilterNames.Visibility];
        return type switch
        {
            AuditSubjects.Incident => db.Incidents.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            AuditSubjects.Arrest => db.Arrests.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            AuditSubjects.Citation => db.Citations.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            // One that was disposed of is not there: its filter stays on.
            AuditSubjects.FieldContact => db.FieldContacts.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            AuditSubjects.Case => db.Cases.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            AuditSubjects.Warrant => db.Warrants.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            AuditSubjects.EvidenceItem => db.EvidenceItems.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            AuditSubjects.CallForService => db.CallsForService.IgnoreQueryFilters(off).Where(r => ids.Contains(r.Id)).Select(r => r.Id),
            // A kind of record the log does not know is never taken for one that is gone.
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No lookup is run for such a record."),
        };
    }
}

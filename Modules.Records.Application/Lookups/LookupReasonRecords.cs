using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// The records a lookup may be run for (roadmap 1G.1, D9): a report, a case, a contact, a warrant, an evidence item or a call, each only for who may see it. A name, a vehicle
/// or a property item is none of them: having a record is not a reason to run someone.
/// </summary>
internal static class LookupReasonRecords
{
    public static readonly IReadOnlyList<string> Types =
    [
        AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation, AuditSubjects.FieldContact, AuditSubjects.Case, AuditSubjects.Warrant,
        AuditSubjects.EvidenceItem, AuditSubjects.CallForService,
    ];

    /// <summary>Whether the signed-in person may see it now, as its own page decides.</summary>
    public static Task<bool> SeesAsync(IApplicationDbContext db, string type, Guid id, CancellationToken cancellationToken)
    {
        var access = db.Access;
        return type switch
        {
            AuditSubjects.Incident => db.Incidents.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.Arrest => db.Arrests.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.Citation => db.Citations.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.FieldContact => db.FieldContacts.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.Case => db.CaseReadModels.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.Warrant => db.Warrants.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.EvidenceItem => db.EvidenceItems.AsNoTracking().WhereVisibleTo(access).AnyAsync(r => r.Id == id, cancellationToken),
            AuditSubjects.CallForService => db.CallsForService.AsNoTracking().WhereVisibleTo(access, db).AnyAsync(r => r.Id == id, cancellationToken),
            _ => Task.FromResult(false),
        };
    }

    /// <summary>
    /// What each of <paramref name="records"/> leads to: a warrant's report, citation and case, the record an evidence item is on, a call's reports and a case's own report; and first
    /// itself. Read to decide, whoever may see them, and told to nobody.
    /// </summary>
    public static async Task<List<(string Type, Guid Id, string LinkType, Guid LinkId)>> LinksAsync(
        IApplicationDbContext db, IReadOnlyList<(string Type, Guid Id)> records, CancellationToken cancellationToken)
    {
        var access = db.Access;
        List<Guid> Of(string type) => records.Where(r => r.Type == type).Select(r => r.Id).ToList();
        var links = records.Select(r => (r.Type, r.Id, r.Type, r.Id)).ToList();
        if (Of(AuditSubjects.Case) is { Count: > 0 } cases)
            links.AddRange((await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => cases.Contains(c.Id)).Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken))
                .Select(c => (AuditSubjects.Case, c.Id, AuditSubjects.Incident, c.IncidentId)));
        if (Of(AuditSubjects.Warrant) is { Count: > 0 } warrants)
            foreach (var w in await db.Warrants.AsNoTracking().ReadToDecide(access).Where(w => warrants.Contains(w.Id))
                         .Select(w => new { w.Id, w.IncidentId, w.CitationId, w.CaseId }).ToListAsync(cancellationToken))
                foreach (var (type, id) in new[] { (AuditSubjects.Incident, w.IncidentId), (AuditSubjects.Citation, w.CitationId), (AuditSubjects.Case, w.CaseId) })
                    if (id is { } linked)
                        links.Add((AuditSubjects.Warrant, w.Id, type, linked));
        if (Of(AuditSubjects.EvidenceItem) is { Count: > 0 } items)
            links.AddRange((await db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == access.AgencyId && items.Contains(i.Id))
                .Select(i => new { i.Id, i.OwnerType, i.OwnerId }).ToListAsync(cancellationToken)).Select(i => (AuditSubjects.EvidenceItem, i.Id, i.OwnerType, i.OwnerId)));
        if (Of(AuditSubjects.CallForService) is { Count: > 0 } calls)
            links.AddRange((await db.CallIncidentLinks.AsNoTracking().Where(l => l.AgencyId == access.AgencyId && calls.Contains(l.CallId))
                .Select(l => new { l.CallId, l.IncidentId }).ToListAsync(cancellationToken)).Select(l => (AuditSubjects.CallForService, l.CallId, AuditSubjects.Incident, l.IncidentId)));
        return links;
    }
}

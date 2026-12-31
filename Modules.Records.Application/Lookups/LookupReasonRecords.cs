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
}

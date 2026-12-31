using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Lookups;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows about lookups of the state system (roadmap 1G.1, D34): that somebody ran one, when and of what kind is told only to who holds <c>lookup.audit</c>, as the
/// lookup log tells it. They are left out of everything the log is asked, its counts included, by what each row is and never by what a search found, so no count moves with a guess.
/// </summary>
internal static class AuditLogLookups
{
    /// <summary>The rows that stand under no lookup of their own when the ask was refused, and every other of a lookup by its name (<c>AuditLogLookupTests</c> holds them to those there are).</summary>
    internal static readonly string[] OfALookup =
    [
        nameof(RunLookupCommand),
        nameof(GetLookupQuery),
        nameof(GetMyLookupsQuery),
        nameof(GetRecordLookupsQuery),
        nameof(GetLookupLogQuery),
        nameof(OpenLookupAskedQuery),
        nameof(PrintLookupLogCommand),
        nameof(ExportLookupLogCommand),
        GetLookupHandler.AnswerShownAction,
        AuditEventTypeFormatter.FromType(typeof(LookupAskedDomainEvent)),
    ];

    public static bool MayBeToldWhoAsked(ICurrentUserContext? reader) => reader?.HasPermission(Permissions.LookupAudit) == true;

    public static IQueryable<AuditLogReadModel> WithoutThem(IQueryable<AuditLogReadModel> query) =>
        query.Where(x => x.RecordType != AuditSubjects.Lookup && !OfALookup.Contains(x.EventType) && !x.Subjects.Any(s => s.RecordType == AuditSubjects.Lookup));
}

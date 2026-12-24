using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows of what an outside system says of our own records (roadmap 1G.0): a jail calls about an arrest it was sent, so whoever
/// counts its calls beside the lines of what was sent could tell that a line is kept from them for a court order (the owner's ruling of 23
/// December 2026 on what names a record). They are left out for a reader who does not carry court orders out or may not read the register.
/// </summary>
internal static class AuditLogInterfaceCalls
{
    /// <summary>The types whose messages say something of a record of ours, as the other system's own calls about it (a custody status).</summary>
    private static readonly IReadOnlyList<string> AboutOurRecords =
        InterfaceMessageTypes.All.Where(t => t is { Direction: InterfaceDirection.Inbound, ContentGoesWithOutcome: true }).Select(t => t.Key).Distinct().ToList();

    /// <summary>
    /// <paramref name="query"/> without the rows about such a message, the call that handed it in, what somebody did with it since and each list
    /// that showed it, which says how many it showed, and without the calls refused to the key of a connection that takes such messages, which have no message to go by. A message that is held or failed waits for
    /// a person, and is told to all; so is a test one, which is about no record. That a key was let in, once an hour, and that one was refused at
    /// the door stay: they count no call, and whoever looks after the keys goes by them.
    /// </summary>
    /// <param name="registry">What each connection's connector takes; without it no call is refused to such a connection as far as can be told.</param>
    public static async Task<IQueryable<AuditLogReadModel>> WithoutThoseAboutOurRecordsAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, RecordAccess reader, IInterfaceConnectorRegistry? registry, CancellationToken cancellationToken)
    {
        if (!InterfaceReleaseReading.LeavesOutCourtOrders(reader))
            return query;

        // Every agency's: the platform's reader is of none. They decide, and are never shown.
        var messages = db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(m => !m.TestMode && m.Outcome != InterfaceMessageOutcome.Held && m.Outcome != InterfaceMessageOutcome.Failed
                        && AboutOurRecords.Contains(m.MessageTypeKey));
        // Each row's own messages are looked up by their id, so that the table, which holds every agency's, is never read whole.
        query = query.Where(x => x.RecordType != AuditSubjects.InterfaceMessage
            || !(messages.Any(m => m.Id == x.AggregateId)
                 || x.Subjects.Any(s => s.RecordType == AuditSubjects.InterfaceMessage && messages.Any(m => m.Id == s.RecordId))));

        if (registry is null)
            return query;
        // One this release no longer has may have taken them.
        var others = registry.All.Where(c => !c.Descriptor.MessageTypes.Any(t => AboutOurRecords.Contains(t.Key))).Select(c => c.Descriptor.Key).ToList();
        var keys = await db.InterfaceKeys.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency]).AsNoTracking()
            .Where(k => k.Mode == InterfaceKeyMode.Live
                        && db.InterfaceConnections.Any(c => c.Id == k.ConnectionId && !others.Contains(c.ConnectorKey)))
            .Select(k => k.Identifier)
            .ToListAsync(cancellationToken);
        return keys.Count == 0 ? query : query.Where(x => x.Source != AuditSources.Interface || x.Category == AuditCategories.Authentication
            || x.Outcome == AuditOutcomes.Succeeded || x.SessionId == null || !keys.Contains(x.SessionId));
    }
}

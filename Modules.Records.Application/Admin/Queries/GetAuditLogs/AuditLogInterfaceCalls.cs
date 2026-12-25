using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Systems;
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
    /// <summary>How the row of a refused message says that its connection does not take the type; such a connection takes every type about our records.</summary>
    private const string OfATypeNotTaken = "\"Code\":\"" + InterfaceCallRefusedException.MessageTypeNotAllowedCode + "\"";

    /// <summary>
    /// <paramref name="query"/> without the rows about a message that the interface's own pages keep from the reader
    /// (<see cref="InterfaceMessageReading.ToldTo"/>): the call that handed it in, what somebody did with it since, and each list that showed it
    /// and said how many it showed. And without the calls refused to the key of a connection that takes such messages, which have no message to
    /// go by. A message that is held or failed waits for a person, and is told to all; so is a test one, which is about no record. What says that a
    /// key may be misused stays, and counts nothing about a record: that it was let in, once an hour, refused at the door, asked for a message
    /// that is not there, or sent a type its connection does not take.
    /// </summary>
    /// <param name="registry">What each connection's connector takes; without it no call is refused to such a connection as far as can be told.</param>
    public static async Task<IQueryable<AuditLogReadModel>> WithoutThoseAboutOurRecordsAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, RecordAccess reader, IInterfaceConnectorRegistry? registry, CancellationToken cancellationToken)
    {
        if (!InterfaceReleaseReading.LeavesOutCourtOrders(reader))
            return query;

        var aboutOurRecords = InterfaceMessageReading.AboutOurRecords;
        // Every agency's: the platform's reader is of none. They decide, and are never shown.
        var messages = db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(m => !m.TestMode && m.Outcome != InterfaceMessageOutcome.Held && m.Outcome != InterfaceMessageOutcome.Failed
                        && aboutOurRecords.Contains(m.MessageTypeKey));
        // Most agencies have no such connection, and are spared the look at each row's messages.
        if (await messages.AnyAsync(cancellationToken))
            query = query.Where(x => x.RecordType != AuditSubjects.InterfaceMessage
                || !(messages.Any(m => m.Id == x.AggregateId)
                     || x.Subjects.Any(s => s.RecordType == AuditSubjects.InterfaceMessage && messages.Any(m => m.Id == s.RecordId))));

        if (registry is null)
            return query;
        // One this release no longer has may have taken them.
        var others = registry.All.Where(c => !c.Descriptor.MessageTypes.Any(t => aboutOurRecords.Contains(t.Key))).Select(c => c.Descriptor.Key).ToList();
        var keys = await db.InterfaceKeys.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency]).AsNoTracking()
            .Where(k => k.Mode == InterfaceKeyMode.Live
                        && db.InterfaceConnections.Any(c => c.Id == k.ConnectionId && !others.Contains(c.ConnectorKey)))
            .Select(k => k.Identifier)
            .ToListAsync(cancellationToken);
        return keys.Count == 0 ? query : query.Where(x => x.Source != AuditSources.Interface || x.Category == AuditCategories.Authentication
            || x.Outcome == AuditOutcomes.Succeeded || x.SessionId == null || !keys.Contains(x.SessionId)
            || (x.EventType == nameof(GetReceivedMessageStatusQuery) && x.Outcome == AuditOutcomes.NotFound)
            || (x.EventType == nameof(ReceiveInterfaceMessageCommand) && x.Payload.Contains(OfATypeNotTaken)));
    }
}

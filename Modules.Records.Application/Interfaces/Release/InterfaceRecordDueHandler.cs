using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>
/// Raises "due" for an arrest that changed (roadmap 1G.0 PR 12b, D21): one <see cref="InterfaceSendState"/> for each live rule about
/// arrests of its agency, on a connection that is live or paused. It evaluates no condition and asks no release decision: the delivery worker does both
/// on the arrest as it stands once it is quiet. In an agency with no such rule it reads the rules and stops.
/// </summary>
/// <remarks>
/// <para>
/// It listens for what the message is built from and decided by: the arrest itself, its charges, its custody record, its approval, and a mark a
/// person put on it or lifted. What it reads is past the agency filter, so it does the same work whoever saved. An event delivered
/// twice, or late, raises "due" again and sends nothing twice: the worker compares what it would send with what was sent.
/// </para>
/// <para>
/// It cannot fail the save it follows: where it fails, the outbox delivers the event again. Each state is saved by itself and tried again
/// when the worker, or another change of the same arrest, saved it at the same moment.
/// </para>
/// </remarks>
public sealed class InterfaceRecordDueHandler(IApplicationDbContext db, TimeProvider? clock = null) :
    INotificationHandler<RecordContentChangedDomainEvent<Arrest>>,
    INotificationHandler<ArrestReviewApprovedDomainEvent>,
    INotificationHandler<ArrestChargeLinkedDomainEvent>,
    INotificationHandler<ArrestChargeChangedDomainEvent>,
    INotificationHandler<ArrestChargeUnlinkedDomainEvent>,
    INotificationHandler<ArrestCustodyUpdatedDomainEvent>,
    INotificationHandler<RecordRestrictionChangedDomainEvent>
{
    /// <summary>How often one state is tried again when somebody else saved it at the same moment; then the outbox delivers the event again.</summary>
    private const int SaveTries = 5;

    // Optional, as elsewhere: a handler that cannot be made takes the event's other handlers with it, the read models' among them.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The message types a rule can send about an arrest.</summary>
    private static readonly List<string> AboutArrests = InterfaceMessageTypes.All
        .Where(t => t.RecordKind == RestrictableRecordTypes.Arrest && t.Triggers.Count > 0).Select(t => t.Key).Distinct().ToList();

    public Task Handle(RecordContentChangedDomainEvent<Arrest> notification, CancellationToken cancellationToken) =>
        RaiseAsync(notification.AggregateId, cancellationToken);

    // The approval is saved beside the report and moves no content version.
    public Task Handle(ArrestReviewApprovedDomainEvent notification, CancellationToken cancellationToken) =>
        RaiseAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestChargeLinkedDomainEvent notification, CancellationToken cancellationToken) =>
        RaiseAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestChargeChangedDomainEvent notification, CancellationToken cancellationToken) =>
        RaiseAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestChargeUnlinkedDomainEvent notification, CancellationToken cancellationToken) =>
        RaiseAsync(notification.ArrestId, cancellationToken);

    public Task Handle(ArrestCustodyUpdatedDomainEvent notification, CancellationToken cancellationToken) =>
        RaiseAsync(notification.ArrestId, cancellationToken);

    public Task Handle(RecordRestrictionChangedDomainEvent notification, CancellationToken cancellationToken) =>
        notification.RecordType == RestrictableRecordTypes.Arrest ? RaiseAsync(notification.AggregateId, cancellationToken) : Task.CompletedTask;

    private async Task RaiseAsync(Guid arrestId, CancellationToken cancellationToken)
    {
        // The jurisdiction filter stays on. A connection being set up or tested is sent nothing by a rule, and a retired one never again.
        var rules = await db.InterfaceRules.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(r => r.Status == InterfaceRuleStatus.Live && AboutArrests.Contains(r.MessageTypeKey))
            .Join(db.InterfaceConnections.Where(c => c.Status == InterfaceConnectionStatus.Live || c.Status == InterfaceConnectionStatus.Paused),
                r => r.ConnectionId, c => c.Id, (r, c) => new { r.AgencyId, r.MessageTypeKey, Connection = c })
            .ToListAsync(cancellationToken);
        if (rules.Count == 0)
            return;

        // A deleted arrest too: that something of it was sent is then listed (D23).
        var agencyId = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Agency]).AsNoTracking()
            .Where(a => a.Id == arrestId).Select(a => (Guid?)a.AgencyId).FirstOrDefaultAsync(cancellationToken);
        foreach (var rule in rules.Where(r => r.AgencyId == agencyId))
            await RaiseAsync(rule.Connection, rule.MessageTypeKey, arrestId, cancellationToken);
    }

    private async Task RaiseAsync(InterfaceConnection connection, string messageTypeKey, Guid arrestId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var state = await db.InterfaceSendStates.IgnoreQueryFilters([QueryFilterNames.Agency])
                .FirstOrDefaultAsync(s => s.ConnectionId == connection.Id && s.MessageTypeKey == messageTypeKey
                                          && s.RecordType == RestrictableRecordTypes.Arrest && s.RecordId == arrestId, cancellationToken);
            if (state is null)
                db.InterfaceSendStates.Add(state = InterfaceSendState.Due(connection, messageTypeKey, RestrictableRecordTypes.Arrest, arrestId, now));
            else
                state.Raise(now);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            // The row version (a try began or ended) or the record's one row (another change added it): read it again.
            catch (DbUpdateException) when (attempt < SaveTries)
            {
                db.Detach(state);
            }
        }
    }
}

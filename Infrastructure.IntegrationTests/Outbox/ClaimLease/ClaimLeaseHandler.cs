using System.Collections.Concurrent;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Outbox.ClaimLease;

/// <summary>
/// Handles <see cref="ClaimLeaseDomainEvent"/> as each test arranges for its aggregate id:
/// count the delivery, simulate a shutdown mid-message, or simulate another processor taking
/// the message over while this one is still delivering it.
/// </summary>
internal sealed class ClaimLeaseHandler(IServiceScopeFactory scopeFactory)
    : INotificationHandler<ClaimLeaseDomainEvent>
{
    public enum Behavior { Count, ShutDown, ReclaimedElsewhere }

    private static readonly ConcurrentDictionary<Guid, Behavior> Behaviors = new();
    private static readonly ConcurrentDictionary<Guid, int> Deliveries = new();
    private static readonly ConcurrentDictionary<Guid, CancellationTokenSource> Shutdowns = new();

    public static void Arrange(Guid aggregateId, Behavior behavior, CancellationTokenSource? shutdown = null)
    {
        Behaviors[aggregateId] = behavior;
        if (shutdown is not null)
            Shutdowns[aggregateId] = shutdown;
    }

    public static int DeliveriesFor(Guid aggregateId) => Deliveries.GetValueOrDefault(aggregateId);

    public async Task Handle(ClaimLeaseDomainEvent notification, CancellationToken cancellationToken)
    {
        Deliveries.AddOrUpdate(notification.AggregateId, 1, (_, count) => count + 1);

        switch (Behaviors.GetValueOrDefault(notification.AggregateId))
        {
            case Behavior.ShutDown:
                await Shutdowns[notification.AggregateId].CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
                break;

            case Behavior.ReclaimedElsewhere:
                using (var scope = scopeFactory.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var message = await db.OutboxMessages.SingleAsync(
                        m => m.AggregateId == notification.AggregateId, CancellationToken.None);
                    message.MarkProcessing();
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                break;
        }
    }
}

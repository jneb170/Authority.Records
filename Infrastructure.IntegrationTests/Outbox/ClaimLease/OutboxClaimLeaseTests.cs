using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Outbox.ClaimLease;

/// <summary>
/// A message whose processor stopped mid-delivery used to stay claimed for good: never
/// processed, never retried, and reported by /health/ready as outbox lag on every request.
/// </summary>
public sealed class OutboxClaimLeaseTests : IntegrationTestBase
{
    private static readonly TimeSpan ClaimTimeout = new ApplicationMaintenanceOptions().OutboxClaimTimeout;

    [Fact]
    public async Task AbandonedClaim_OlderThanTimeout_IsClaimedAgainAndProcessed()
    {
        var aggregateId = Guid.NewGuid();
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
        await AddMessageAsync(aggregateId, claimedAtUtc: DateTime.UtcNow - ClaimTimeout - TimeSpan.FromSeconds(30));

        await ProcessAsync(CancellationToken.None);

        var message = await LoadAsync(aggregateId);
        Assert.NotNull(message.ProcessedOnUtc);
        Assert.Null(message.ProcessingStartedOnUtc);
        Assert.Equal(0, message.RetryCount);
        Assert.Equal(1, ClaimLeaseHandler.DeliveriesFor(aggregateId));
    }

    [Fact]
    public async Task LiveClaim_WithinTimeout_IsLeftToItsProcessor()
    {
        var aggregateId = Guid.NewGuid();
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
        var claimedAtUtc = DateTime.UtcNow - TimeSpan.FromSeconds(10);
        await AddMessageAsync(aggregateId, claimedAtUtc);

        await ProcessAsync(CancellationToken.None);

        var message = await LoadAsync(aggregateId);
        Assert.Null(message.ProcessedOnUtc);
        Assert.Equal(claimedAtUtc, message.ProcessingStartedOnUtc);
        Assert.Equal(0, ClaimLeaseHandler.DeliveriesFor(aggregateId));
    }

    [Fact]
    public async Task ShutdownMidMessage_ReleasesClaim_WithoutCountingAnAttempt()
    {
        var aggregateId = Guid.NewGuid();
        using var shutdown = new CancellationTokenSource();
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.ShutDown, shutdown);
        await AddMessageAsync(aggregateId);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessAsync(shutdown.Token));

        var message = await LoadAsync(aggregateId);
        Assert.Null(message.ProcessedOnUtc);
        Assert.Null(message.ProcessingStartedOnUtc);
        Assert.Equal(0, message.RetryCount);
        Assert.Null(message.Error);

        // The next start picks it up straight away rather than after the claim expires.
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
        await ProcessAsync(CancellationToken.None);

        Assert.NotNull((await LoadAsync(aggregateId)).ProcessedOnUtc);
    }

    [Fact]
    public async Task ExpiredClaimTakenOverByAnotherProcessor_DoesNotFailTheDrain()
    {
        var reclaimedId = Guid.NewGuid();
        var laterId = Guid.NewGuid();
        ClaimLeaseHandler.Arrange(reclaimedId, ClaimLeaseHandler.Behavior.ReclaimedElsewhere);
        ClaimLeaseHandler.Arrange(laterId, ClaimLeaseHandler.Behavior.Count);
        await AddMessageAsync(reclaimedId);
        await AddMessageAsync(laterId);

        await ProcessAsync(CancellationToken.None);

        // The other processor owns the first message now and records its outcome; this one
        // carried on with the rest of the outbox.
        var reclaimed = await LoadAsync(reclaimedId);
        Assert.Null(reclaimed.ProcessedOnUtc);
        Assert.NotNull(reclaimed.ProcessingStartedOnUtc);
        Assert.NotNull((await LoadAsync(laterId)).ProcessedOnUtc);
    }

    [Fact]
    public async Task Drain_DeliversEveryMessageOnce()
    {
        var aggregateIds = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid()).ToList();
        foreach (var aggregateId in aggregateIds)
        {
            ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
            await AddMessageAsync(aggregateId);
        }

        await ProcessAsync(CancellationToken.None);

        using var scope = ServiceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.OutboxMessages.AnyAsync(m => m.ProcessedOnUtc == null));
        Assert.All(aggregateIds, id => Assert.Equal(1, ClaimLeaseHandler.DeliveriesFor(id)));
    }

    private async Task AddMessageAsync(Guid aggregateId, DateTime? claimedAtUtc = null)
    {
        using var scope = ServiceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var message = new OutboxMessage(new ClaimLeaseDomainEvent(aggregateId), Guid.NewGuid());
        if (claimedAtUtc is { } claimed)
            message.MarkProcessing(claimed);

        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
    }

    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        using var scope = ServiceProvider.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
        await processor.ProcessOutboxMessages(cancellationToken);
    }

    private async Task<OutboxMessage> LoadAsync(Guid aggregateId)
    {
        using var scope = ServiceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.AggregateId == aggregateId);
    }
}

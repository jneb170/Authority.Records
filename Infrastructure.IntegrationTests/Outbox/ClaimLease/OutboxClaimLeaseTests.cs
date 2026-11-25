using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    private const int MaxRetries = 5;

    /// <summary>The abandoned claim counts as a failed attempt: the process that held it may have died delivering it.</summary>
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
        Assert.Equal(1, message.RetryCount);
        Assert.Equal(1, ClaimLeaseHandler.DeliveriesFor(aggregateId));
    }

    /// <summary>
    /// A message whose handler kills the process never reaches the failure path that counts attempts, so it used to
    /// be redelivered after every restart, forever. Each abandoned claim now counts, and the last one sends the
    /// message to the dead letter queue without delivering it again.
    /// </summary>
    [Fact]
    public async Task AbandonedClaim_OnTheLastAttempt_IsDeadLetteredWithoutDelivery()
    {
        var aggregateId = Guid.NewGuid();
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
        var abandonedAtUtc = DateTime.UtcNow - ClaimTimeout - TimeSpan.FromSeconds(30);
        await AddMessageAsync(aggregateId, abandonedAtUtc);
        await SetRetryCountAsync(aggregateId, MaxRetries - 1);

        await ProcessAsync(CancellationToken.None);

        Assert.Equal(0, ClaimLeaseHandler.DeliveriesFor(aggregateId));
        using var check = ServiceProvider.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.OutboxMessages.AnyAsync(m => m.AggregateId == aggregateId));
        var dead = await db.DeadLetterMessages.AsNoTracking().SingleAsync(d => d.Content.Contains(aggregateId.ToString()));
        Assert.Equal(MaxRetries, dead.RetryCount);
        Assert.StartsWith("Claim abandoned", dead.LastError);
    }

    /// <summary>
    /// The last abandoned attempt is moved to the dead letter queue in the same save that removes it from the outbox.
    /// When that save fails (here the dead letter table refuses the row) the message must not be left behind marked
    /// failed, where nothing would pick it up again: it stays as it was and is dead-lettered on the next pass.
    /// </summary>
    [Fact]
    public async Task AbandonedClaim_OnTheLastAttempt_IsNotLeftFailedInTheOutbox_WhenDeadLetteringFails()
    {
        var aggregateId = Guid.NewGuid();
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
        await AddMessageAsync(aggregateId, DateTime.UtcNow - ClaimTimeout - TimeSpan.FromSeconds(30));
        await SetRetryCountAsync(aggregateId, MaxRetries - 1);
        await ExecuteSqlAsync(
            "CREATE TRIGGER refuse_dead_letters BEFORE INSERT ON DeadLetterMessages BEGIN SELECT RAISE(ABORT, 'dead letters unavailable'); END;");

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => ProcessAsync(CancellationToken.None));

        var stranded = await LoadAsync(aggregateId);
        Assert.False(stranded.IsFailedPermanently);
        Assert.Equal(MaxRetries - 1, stranded.RetryCount);
        Assert.NotNull(stranded.ProcessingStartedOnUtc);   // still an abandoned claim, so the next pass takes it

        await ExecuteSqlAsync("DROP TRIGGER refuse_dead_letters;");
        await ProcessAsync(CancellationToken.None);

        using var scope = ServiceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.OutboxMessages.AnyAsync(m => m.AggregateId == aggregateId));
        Assert.True(await db.DeadLetterMessages.AnyAsync(d => d.Content.Contains(aggregateId.ToString())));
        Assert.Equal(0, ClaimLeaseHandler.DeliveriesFor(aggregateId));
    }

    [Fact]
    public async Task Drain_RecordsProgress_ForTheReadinessCheck()
    {
        var aggregateId = Guid.NewGuid();
        ClaimLeaseHandler.Arrange(aggregateId, ClaimLeaseHandler.Behavior.Count);
        await AddMessageAsync(aggregateId);
        var status = new OutboxProcessorStatus();
        var before = DateTime.UtcNow;

        await ProcessAsync(CancellationToken.None, status);

        Assert.True(status.LastProgressUtc >= before);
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

    // The production limit, rather than the shared test processor's single attempt, so that one abandoned
    // claim is retried rather than dead-lettered.
    private async Task SetRetryCountAsync(Guid aggregateId, int retryCount)
    {
        using var scope = ServiceProvider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().OutboxMessages
            .Where(m => m.AggregateId == aggregateId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.RetryCount, retryCount));
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        using var scope = ServiceProvider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(sql);
    }

    private async Task ProcessAsync(CancellationToken cancellationToken, OutboxProcessorStatus? status = null)
    {
        var processor = new OutboxProcessor(
            ServiceProvider,
            ServiceProvider.GetRequiredService<DomainEventTypeRegistry>(),
            ServiceProvider.GetRequiredService<IApplicationActivityTracker>(),
            ServiceProvider.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
            ServiceProvider.GetRequiredService<ILogger<OutboxProcessor>>(),
            MaxRetries,
            status);
        await processor.ProcessOutboxMessages(cancellationToken);
    }

    private async Task<OutboxMessage> LoadAsync(Guid aggregateId)
    {
        using var scope = ServiceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.AggregateId == aggregateId);
    }
}

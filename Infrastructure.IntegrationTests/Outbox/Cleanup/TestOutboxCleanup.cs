using System.Collections.Concurrent;
using Infrastructure.IntegrationTests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;
using Xunit;

namespace Infrastructure.IntegrationTests.Outbox.Cleanup;

public sealed class TestOutboxCleanupTest : IntegrationTestBase
{
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    /// <summary>A guard against a test that hangs, not a time anything is expected to take.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromMinutes(1);

    private readonly Log<OutboxCleanupProcessor> _log = new();

    [Fact]
    public async Task Cleanup_Should_Delete_Only_Old_Processed_Messages()
    {
        var recent = Delivered(daysAgo: 6);
        var waiting = Waiting();
        await SaveAsync(Delivered(daysAgo: 8), recent, waiting);

        Assert.Equal(1, await CleanupAsync());

        Assert.Equal(Ids(recent, waiting), await MessageIdsAsync());
        Assert.StartsWith("Outbox cleanup removed 1 delivered messages older than ", Assert.Single(_log.Messages));
    }

    /// <summary>
    /// What has not been delivered stays, however old it is: waiting, claimed, between two tries, failed for good, or moved
    /// to the dead letters and not queued again. Its event is nowhere else.
    /// </summary>
    [Fact]
    public async Task Cleanup_NeverDeletes_WhatWasNotDelivered()
    {
        var waiting = Waiting();
        var claimed = Waiting();
        claimed.MarkProcessing(DateTime.UtcNow.AddDays(-90));
        var retrying = Waiting();
        retrying.MarkFailed("a handler threw", maxRetries: 5);
        var failed = Waiting();
        failed.MarkFailed("a handler threw", maxRetries: 1);
        Assert.True(failed.IsFailedPermanently);
        await SaveAsync(waiting, claimed, retrying, failed, Delivered(daysAgo: 90));
        var dead = await SaveDeadLetterAsync(requeuedDaysAgo: null);
        await AgeAsync();

        Assert.Equal(1, await CleanupAsync());

        Assert.Equal(Ids(waiting, claimed, retrying, failed), await MessageIdsAsync());
        Assert.Equal([dead], await DeadLetterIdsAsync());
    }

    /// <summary>A dead letter queued again went back to the outbox as a message of its own, so its copy ages out as a delivered message does.</summary>
    [Fact]
    public async Task Cleanup_DeletesADeadLetter_OnlyOnceItWasRequeuedLongEnoughAgo()
    {
        await SaveDeadLetterAsync(requeuedDaysAgo: 8);
        var recent = await SaveDeadLetterAsync(requeuedDaysAgo: 6);
        var never = await SaveDeadLetterAsync(requeuedDaysAgo: null);
        await AgeAsync();

        Assert.Equal(1, await CleanupAsync());

        Assert.Equal(new[] { recent, never }.Order(), await DeadLetterIdsAsync());
        Assert.StartsWith("Outbox cleanup removed 1 requeued dead letters older than ", Assert.Single(_log.Messages));
    }

    [Fact]
    public async Task Cleanup_DeletesABacklogLargerThanABatch_InOnePass()
    {
        var waiting = Waiting();
        await SaveAsync([.. Enumerable.Range(0, 7).Select(_ => Delivered(daysAgo: 8)), waiting]);

        Assert.Equal(7, await CleanupAsync(batchSize: 3));

        Assert.Equal(Ids(waiting), await MessageIdsAsync());
    }

    /// <summary>
    /// Each batch commits by itself: a first pass over a long backlog that is stopped partway keeps what it deleted, where
    /// one statement would be undone and fail again at every pass. The log, all that is left of those rows, counts them.
    /// </summary>
    [Fact]
    public async Task Cleanup_StoppedPartway_KeepsTheBatchesBeforeIt_AndTheNextPassTakesUpTheRest()
    {
        await SaveAsync([.. Enumerable.Range(0, 7).Select(_ => Delivered(daysAgo: 8))]);
        await ExecuteSqlAsync(
            "CREATE TRIGGER refuse_the_second_batch BEFORE DELETE ON OutboxMessages WHEN (SELECT COUNT(*) FROM OutboxMessages) <= 4 "
            + "BEGIN SELECT RAISE(ABORT, 'refused'); END;");

        await Assert.ThrowsAsync<SqliteException>(() => CleanupAsync(batchSize: 3));
        Assert.Equal(4, (await MessageIdsAsync()).Count);
        Assert.StartsWith("Outbox cleanup removed 3 delivered messages older than ", Assert.Single(_log.Messages));

        await ExecuteSqlAsync("DROP TRIGGER refuse_the_second_batch;");
        Assert.Equal(4, await CleanupAsync(batchSize: 3));
        Assert.Empty(await MessageIdsAsync());
    }

    /// <summary>The service itself, as the host runs it: a pass at the start with the default options, then a clean stop.</summary>
    [Fact]
    public async Task Service_CleansUpWhenTheHostStarts()
    {
        var recent = Delivered(daysAgo: 6);
        var waiting = Waiting();
        await SaveAsync(Delivered(daysAgo: 8), recent, waiting);
        var passes = new Passes(ServiceProvider.GetRequiredService<IServiceScopeFactory>());
        var log = new Log<OutboxCleanupService>();
        using var service = new OutboxCleanupService(passes, Options.Create(new OutboxCleanupOptions()), log);

        await service.StartAsync(CancellationToken.None);
        await passes.NextEndAsync();
        await service.StopAsync(CancellationToken.None).WaitAsync(Guard);

        Assert.Equal(Ids(recent, waiting), await MessageIdsAsync());
        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
        Assert.False(log.FirstError.IsCompleted);
    }

    [Fact]
    public async Task Service_AfterAPassThatFailed_RunsAgainAtTheNextInterval()
    {
        await SaveAsync(Delivered(daysAgo: 8));
        await ExecuteSqlAsync("CREATE TRIGGER refuse_deletes BEFORE DELETE ON OutboxMessages BEGIN SELECT RAISE(ABORT, 'refused'); END;");
        var passes = new Passes(ServiceProvider.GetRequiredService<IServiceScopeFactory>());
        var log = new Log<OutboxCleanupService>();
        using var service = new OutboxCleanupService(
            passes,
            Options.Create(new OutboxCleanupOptions { ExecutionInterval = TimeSpan.FromMilliseconds(20) }),
            log);

        await service.StartAsync(CancellationToken.None);
        await log.FirstError.WaitAsync(Guard);
        await ExecuteSqlAsync("DROP TRIGGER refuse_deletes;");
        while ((await MessageIdsAsync()).Count > 0)
            await passes.NextEndAsync();

        await service.StopAsync(CancellationToken.None).WaitAsync(Guard);
    }

    /// <summary>A host that stops in the middle of a pass is no failure: nothing is logged as one, and the service ends.</summary>
    [Fact]
    public async Task Service_StoppedInTheMiddleOfAPass_EndsWithoutAnError()
    {
        var log = new Log<OutboxCleanupService>();
        var scopes = new StoppingScopes();
        using var service = new OutboxCleanupService(scopes, Options.Create(new OutboxCleanupOptions()), log);
        scopes.Stop = () => service.StopAsync(CancellationToken.None);

        await service.StartAsync(CancellationToken.None);
        scopes.Started.Set();
        await service.ExecuteTask!.WaitAsync(Guard);

        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
        Assert.False(log.FirstError.IsCompleted);
    }

    private static OutboxMessage Waiting() => new(new StubDomainEvent(), Guid.NewGuid());

    private static OutboxMessage Delivered(int daysAgo)
    {
        var message = Waiting();
        message.MarkAsProcessed(DateTime.UtcNow.AddDays(-daysAgo));
        return message;
    }

    private static List<Guid> Ids(params OutboxMessage[] messages) => [.. messages.Select(m => m.Id).Order()];

    private Task SaveAsync(params OutboxMessage[] messages) => InDatabaseAsync(async db =>
    {
        db.OutboxMessages.AddRange(messages);
        return await db.SaveChangesAsync();
    });

    /// <summary>Writes a dead letter as the outbox does; <paramref name="requeuedDaysAgo"/> says when it was queued again, if it was.</summary>
    private Task<Guid> SaveDeadLetterAsync(int? requeuedDaysAgo) => InDatabaseAsync(async db =>
    {
        var dead = DeadLetterMessage.From(Waiting());
        db.DeadLetterMessages.Add(dead);
        if (requeuedDaysAgo is { } days)
            db.Entry(dead).Property(d => d.RequeuedOnUtc).CurrentValue = DateTime.UtcNow.AddDays(-days);
        await db.SaveChangesAsync();
        return dead.Id;
    });

    /// <summary>Makes every event of the test 90 days old, so that only its state can keep a row.</summary>
    private Task AgeAsync() => InDatabaseAsync(async db =>
    {
        var longAgo = DateTime.UtcNow.AddDays(-90);
        await db.OutboxMessages.ExecuteUpdateAsync(set => set.SetProperty(m => m.OccurredOnUtc, longAgo));
        return await db.DeadLetterMessages.ExecuteUpdateAsync(set => set
            .SetProperty(m => m.OccurredOnUtc, longAgo)
            .SetProperty(m => m.DeadLetteredOnUtc, longAgo));
    });

    private Task<int> CleanupAsync(int? batchSize = null) => InDatabaseAsync(db =>
    {
        var processor = batchSize is { } size
            ? new OutboxCleanupProcessor(db, _log) { BatchSize = size }
            : new OutboxCleanupProcessor(db, _log);
        return processor.CleanupAsync(Week);
    });

    private Task<List<Guid>> MessageIdsAsync() => InDatabaseAsync(async db =>
        (await db.OutboxMessages.Select(m => m.Id).ToListAsync()).Order().ToList());

    private Task<List<Guid>> DeadLetterIdsAsync() => InDatabaseAsync(async db =>
        (await db.DeadLetterMessages.Select(m => m.Id).ToListAsync()).Order().ToList());

    private Task ExecuteSqlAsync(string sql) => InDatabaseAsync(db => db.Database.ExecuteSqlRawAsync(sql));

    private async Task<T> InDatabaseAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = ServiceProvider.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>Tells when a pass has ended: the service disposes the scope it ran in.</summary>
    private sealed class Passes(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        private readonly SemaphoreSlim _ended = new(0);

        public async Task NextEndAsync() => Assert.True(await _ended.WaitAsync(Guard), "The service ran no pass.");

        public IServiceScope CreateScope() => new Scope(inner.CreateScope(), _ended);

        private sealed class Scope(IServiceScope inner, SemaphoreSlim ended) : IServiceScope
        {
            public IServiceProvider ServiceProvider => inner.ServiceProvider;

            public void Dispose()
            {
                inner.Dispose();
                ended.Release();
            }
        }
    }

    /// <summary>Stops the service as its pass begins, and fails the pass as a cancelled query does.</summary>
    private sealed class StoppingScopes : IServiceScopeFactory
    {
        public Func<Task>? Stop { get; set; }

        /// <summary>Set once the service has started: a stop before that would find nothing to stop.</summary>
        public ManualResetEventSlim Started { get; } = new();

        public IServiceScope CreateScope()
        {
            Started.Wait(Guard);
            _ = Stop!();
            throw new OperationCanceledException();
        }
    }

    private sealed class Log<T> : ILogger<T>
    {
        private readonly TaskCompletionSource _firstError = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Messages { get; } = [];

        public Task FirstError => _firstError.Task;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception));
            if (logLevel >= LogLevel.Error)
                _firstError.TrySetResult();
        }
    }
}

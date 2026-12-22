using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Infrastructure.Outbox;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The outbox cleanup on PostgreSQL, the production database: its first pass over a backlog of several batches of the size
/// it runs with, deleting the delivered messages past the week and nothing else.
/// </summary>
public sealed class PostgresOutboxCleanupTests
{
    [PostgresFact]
    public async Task The_first_pass_deletes_a_backlog_of_delivered_messages_and_nothing_else()
    {
        using var database = new PostgresTestDatabase();
        await using var db = database.CreateAppContext();
        await db.Database.EnsureCreatedAsync();
        // One message an hour, back 12,000 hours. Every hundredth was never delivered, whatever its age.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "OutboxMessages" ("Id", "JurisdictionId", "AggregateId", "AggregateVersion", "OccurredOnUtc", "Type",
                                          "Content", "ProcessedOnUtc", "RetryCount", "IsFailedPermanently", "RowVersion")
            SELECT gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 1, now() - make_interval(hours => i), 'Event',
                   '', CASE WHEN i % 100 = 0 THEN NULL ELSE now() - make_interval(hours => i) END, 0, i % 200 = 0, ''
            FROM generate_series(1, 12000) AS i
            """);

        var deleted = await new OutboxCleanupProcessor(db, NullLogger<OutboxCleanupProcessor>.Instance)
            .CleanupAsync(TimeSpan.FromDays(7));

        // A week is hours 1 to 167 (the 168th is past it by the time the pass runs); 120 messages were never delivered, and
        // the one at hour 100 is both.
        Assert.Equal(12_000 - 167 - 120 + 1, deleted);
        Assert.Equal(120, await db.OutboxMessages.CountAsync(m => m.ProcessedOnUtc == null));
        Assert.Equal(166, await db.OutboxMessages.CountAsync(m => m.ProcessedOnUtc != null));
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <inheritdoc cref="IRecordRestrictionMaintenance"/>
public sealed class RecordRestrictionMaintenance(AppDbContext db) : IRecordRestrictionMaintenance
{
    public async Task RecomputeAsync(Guid? jurisdictionId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var touched = await RecordRestrictionStamper.EverythingAsync(db, jurisdictionId, agencyIds: null, cancellationToken);
            await RecordRestrictionStamper.ApplyAsync(db, touched, userId: null, actor: null, db.SaveStampsAsync, cancellationToken);
            await RecordRestrictionStamper.BackfillContributorsAsync(db, touched, db.SaveStampsAsync, cancellationToken);
            if (own is not null)
                await own.CommitAsync(cancellationToken);
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }
    }
}

/// <summary>
/// One-time, idempotent (roadmap 1.3, D14): computes the restrictions and access grants of records that existed before
/// 1.3. Runs when the database holds records but no restriction and no grant yet; a no-op afterwards, since every
/// save writes them from then on. Best effort: a failure is logged and retried on the next start, and the records stay
/// as visible as they were before 1.3 until it succeeds.
/// </summary>
public static class RecordRestrictionBackfill
{
    public static async Task RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        try
        {
            using var system = SystemAccess.Begin();
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Set<RecordAccessGrant>().AnyAsync(cancellationToken) || await db.Set<RestrictedRecord>().AnyAsync(cancellationToken))
                return;
            if (!await db.Set<Incident>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                && !await db.Set<Arrest>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                && !await db.Set<Citation>().IgnoreQueryFilters().AnyAsync(cancellationToken))
                return;

            await new RecordRestrictionMaintenance(db).RecomputeAsync(null, cancellationToken);
            logger.LogWarning("Computed the restrictions and access grants of the records that existed before them (roadmap 1.3).");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "The record restriction backfill failed. Continuing startup; records from before restrictions stay visible " +
                "as before until it succeeds on a later boot.");
        }
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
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
/// Idempotent (roadmap 1.3, D14): computes the restrictions and access grants of records that existed before 1.3. Every
/// save since writes its record's author grant, so a record that has an author and no author grant is one that neither a
/// save nor this backfill has reached; while any is left the backfill runs at start-up, and once none is it is a no-op.
/// Records with no author (a seed or an import that names none) are covered by the first run, when both tables are still
/// empty. Best effort: a failure is logged and the next start tries again, and until one succeeds (or a read-model
/// rebuild, which recomputes them too) the records from before stay as visible as they were before 1.3.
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
            if (!await IsNeededAsync(db, cancellationToken))
                return;

            await new RecordRestrictionMaintenance(db).RecomputeAsync(null, cancellationToken);
            logger.LogWarning("Computed the restrictions and access grants of the records that existed before them (roadmap 1.3).");
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "The record restriction backfill failed. Continuing startup; records from before restrictions stay visible " +
                "as before until it succeeds on a later boot or a read-model rebuild recomputes them.");
        }
    }

    /// <summary>True while a record from before restrictions has not been stamped. Reads past every filter: no user is signed in.</summary>
    internal static async Task<bool> IsNeededAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var grants = db.Set<RecordAccessGrant>();
        var authors = grants.Where(g => g.Reason == RecordAccessReason.Author);
        if (await db.Set<Incident>().IgnoreQueryFilters().AnyAsync(i => i.CreatedBy != Guid.Empty && !authors.Any(g => g.RecordId == i.Id), cancellationToken)
            || await db.Set<Arrest>().IgnoreQueryFilters().AnyAsync(a => a.CreatedBy != Guid.Empty && !authors.Any(g => g.RecordId == a.Id), cancellationToken)
            || await db.Set<Citation>().IgnoreQueryFilters().AnyAsync(c => c.CreatedBy != Guid.Empty && !authors.Any(g => g.RecordId == c.Id), cancellationToken))
            return true;

        // Nothing stamped at all yet, and records to stamp: the first run, which also covers records with no author.
        return !await grants.AnyAsync(cancellationToken)
               && !await db.Set<RestrictedRecord>().AnyAsync(cancellationToken)
               && (await db.Set<Incident>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                   || await db.Set<Arrest>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                   || await db.Set<Citation>().IgnoreQueryFilters().AnyAsync(cancellationToken));
    }
}

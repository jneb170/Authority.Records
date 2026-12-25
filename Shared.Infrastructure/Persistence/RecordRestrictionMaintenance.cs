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
    /// <summary>The key of the one-time step that worked out the juvenile-only names of the records before them (D15).</summary>
    internal const string JuvenileOnlyNamesStep = "1.3/juvenile-only-names";

    /// <summary>The names on every restricted record worked out once, since roadmap 1.20 widened D15 to every restriction (3.3 D18).</summary>
    internal const string NamesOfRestrictedRecordsStep = "1.20/names-of-restricted-records";

    /// <summary>
    /// Works out the names that are closed with their records (D15; 3.3 D18) of every restricted record, and marks both steps done,
    /// in one transaction: only a name on a restricted record can be one, so the records' own flags are left as they are and only
    /// those names are read.
    /// </summary>
    public async Task StampJuvenileOnlyNamesAsync(CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var touched = new RecordRestrictionStamper.Touched();
            foreach (var record in await db.Set<RestrictedRecord>().AsNoTracking()
                         .Select(r => new { r.RecordType, r.RecordId })
                         .ToListAsync(cancellationToken))
                touched.Add(record.RecordType, record.RecordId, contributed: false);
            if (touched.Any)
                await RecordRestrictionStamper.ApplyAsync(db, touched, userId: null, actor: null, db.SaveStampsAsync, cancellationToken);
            foreach (var step in new[] { JuvenileOnlyNamesStep, NamesOfRestrictedRecordsStep })
                if (!await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == step, cancellationToken))
                    db.Set<CompletedDataStep>().Add(new CompletedDataStep(step, DateTime.UtcNow));
            await db.SaveStampsAsync(cancellationToken);
            if (own is not null)
                await own.CommitAsync(cancellationToken);
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }
    }

    public async Task RecomputeAsync(Guid? jurisdictionId, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var touched = await RecordRestrictionStamper.EverythingAsync(db, jurisdictionId, agencyIds: null, cancellationToken);
            // A name that carries a mark of its own: no record need lead to one that a disposed contact closed (roadmap 1.17, D20).
            touched.NameIds.UnionWith(await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.RecordType == CourtOrders.NameRecord && (jurisdictionId == null || r.JurisdictionId == jurisdictionId))
                .Select(r => r.RecordId).ToListAsync(cancellationToken));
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
/// Idempotent (roadmap 1.3, D14): computes the restrictions and access grants of records that existed before 1.3, and once
/// (D15) the names that are only a juvenile subject of the records that existed before those were hidden. Every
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
            var maintenance = new RecordRestrictionMaintenance(db);
            if (await IsNeededAsync(db, cancellationToken))
            {
                await maintenance.RecomputeAsync(null, cancellationToken);
                logger.LogWarning("Computed the restrictions and access grants of the records that existed before them (roadmap 1.3).");
            }

            // Once (D15, PR 4c fourth part), and once more since 1.20 hides a name for any restriction (3.3 D18): the names on the
            // restricted records saved before.
            // Every save since keeps them, so a database that has run it, or started empty, needs it no more.
            if (!await db.Set<CompletedDataStep>().AnyAsync(s => s.Key == RecordRestrictionMaintenance.NamesOfRestrictedRecordsStep, cancellationToken))
            {
                await maintenance.StampJuvenileOnlyNamesAsync(cancellationToken);
                logger.LogWarning("Worked out the names that only restricted records show, for the records saved before them (roadmap 1.3, D15; 1.20).");
            }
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
            || await db.Set<Citation>().IgnoreQueryFilters().AnyAsync(c => c.CreatedBy != Guid.Empty && !authors.Any(g => g.RecordId == c.Id), cancellationToken)
            || await db.Set<FieldContact>().IgnoreQueryFilters().AnyAsync(
                c => c.CreatedBy != Guid.Empty && c.DisposedAtUtc == null && !authors.Any(g => g.RecordId == c.Id), cancellationToken))
            return true;

        // Nothing stamped at all yet, and records to stamp: the first run, which also covers records with no author.
        return !await grants.AnyAsync(cancellationToken)
               && !await db.Set<RestrictedRecord>().AnyAsync(cancellationToken)
               && (await db.Set<Incident>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                   || await db.Set<Arrest>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                   || await db.Set<Citation>().IgnoreQueryFilters().AnyAsync(cancellationToken)
                   || await db.Set<FieldContact>().IgnoreQueryFilters().AnyAsync(c => c.DisposedAtUtc == null, cancellationToken));
    }
}

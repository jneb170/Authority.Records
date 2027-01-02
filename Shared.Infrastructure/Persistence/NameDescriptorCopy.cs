using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.History;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Copies the descriptions that the release before roadmap 1.29 PR 2b-1 kept in a list, all five values in a row, into the facts, one for each value a row gave
/// (<see cref="NameDescriptorReplay"/>). At every start, for as long as the old table stands: after a rollback that release goes on writing its list, and the
/// next start of this one copies what is new. A row is copied once, and a start with nothing to do asks one question.
/// <para>
/// After the restrictions of older records are known, as what a sealed report gave is closed, and before anything else reads the facts. Deleted and retired names
/// too, as a merge can be undone. It changes no record and leaves no audit entry (D19). What fails is logged and the start goes on: until the next one the page
/// lacks those older descriptions, an order that would take the list of such a name waits (<see cref="NotCopiedAsync"/>), and whoever changes its description or
/// merges it copies it first (<see cref="CopyBeforeAChangeAsync"/>).
/// </para>
/// </summary>
public static class NameDescriptorCopy
{
    private const int NamesInASave = 200;

    /// <summary>Runs the step. Returns how many facts it wrote.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        using var system = SystemAccess.Begin();
        List<(Guid Jurisdiction, List<List<Guid>> Groups)> batches;
        try
        {
            await using var scope = services.CreateAsyncScope();
            batches = await BatchesAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The older descriptions of names could not be read. Continuing startup; the next start tries again.");
            return 0;
        }

        var (copied, failed) = (0, 0);
        foreach (var (jurisdiction, groups) in batches)
        {
            try
            {
                copied += await CopyAsync(services, jurisdiction, [.. groups.SelectMany(g => g)], cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The older descriptions of {Count} names could not be copied together. Each is tried by itself.", groups.Sum(g => g.Count));
                foreach (var group in groups)
                    try
                    {
                        copied += await CopyAsync(services, jurisdiction, group, cancellationToken);
                    }
                    catch (Exception alone) when (alone is not OperationCanceledException)
                    {
                        failed += group.Count;
                        logger.LogError(
                            alone, "The older descriptions of names {NameIds} could not be copied. Continuing startup; the next start tries again.", string.Join(", ", group));
                    }
            }
        }
        if (copied > 0 || failed > 0)
            logger.LogWarning(
                "Older descriptions of names copied into their history (roadmap 1.29): {Copied} values. Names whose descriptions could not be copied: {Failed}.", copied, failed);
        return copied;
    }

    /// <summary>
    /// Of these names, those with an older description that is not in the facts yet, because the copy failed at the last start. An order that takes the old list
    /// of a name would destroy what other reports said of the person.
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>> NotCopiedAsync(AppDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken) =>
        (await MissingAsync(db, jurisdictionId, names, cancellationToken)).Select(f => f.SubjectId).Where(names.Contains).ToHashSet();

    /// <summary>What the copy would still write of these names, and of those merged into them; nothing where the start copied it all.</summary>
    internal static async Task<IReadOnlyList<IndexFact>> MissingAsync(
        AppDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var all = new HashSet<Guid>();
        // With the names a merge took a value from, whose facts say which report it came from.
        for (var ids = names.Distinct().ToList(); ids.Count > 0;)
        {
            var waiting = await Waiting(db).Where(e => e.JurisdictionId == jurisdictionId && ids.Contains(e.SubjectId))
                .Select(e => e.SubjectId).Distinct().ToListAsync(cancellationToken);
            all.UnionWith(waiting);
            ids = waiting.Count == 0 ? [] : [.. (await db.NameMerges.IgnoreQueryFilters().AsNoTracking().Where(m => waiting.Contains(m.SurvivorNameId))
                .Select(m => m.RetiredNameId).Distinct().ToListAsync(cancellationToken)).Except(all)];
        }
        return all.Count == 0 ? [] : await NameDescriptorReplay.ReadAsync(db, jurisdictionId, all, cancellationToken);
    }

    /// <summary>
    /// The same for names that somebody is about to change, where the last start could not copy them. By itself, in the caller's context and before its own changes:
    /// what follows then reads the history whole, and a change that is refused takes nothing back.
    /// </summary>
    internal static async Task CopyBeforeAChangeAsync(AppDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var facts = await MissingAsync(db, jurisdictionId, names, cancellationToken);
        if (facts.Count == 0)
            return;
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("The older descriptions of a name are copied before anything of it is changed (roadmap 1.29, PR 2b-1).");
        var keeps = db.KeepsNoValues;
        db.KeepsNoValues = true; // what is saved are the facts themselves
        try
        {
            db.AddRange(facts);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            db.KeepsNoValues = keeps;
        }
    }

    /// <summary>The rows of the old list of which the facts say nothing. Among them any that gave nothing new: those are looked at again at each start.</summary>
    private static IQueryable<NameDescriptorEntry> Waiting(AppDbContext db)
    {
        var facts = db.IndexFacts.IgnoreQueryFilters().OfDescriptions();
        return db.Set<NameDescriptorEntry>().IgnoreQueryFilters().AsNoTracking().Where(e => !facts.Any(f => f.SubjectId == e.SubjectId && f.RecordedAtUtc == e.RecordedAtUtc));
    }

    /// <summary>
    /// The names to copy, of one jurisdiction in each batch. Those that were merged with each other are copied together or not at all: what a merge gave has the
    /// date and the report it had on the other one.
    /// </summary>
    private static async Task<List<(Guid Jurisdiction, List<List<Guid>> Groups)>> BatchesAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var waiting = await Waiting(db).Select(e => new { e.JurisdictionId, e.SubjectId }).Distinct().ToListAsync(cancellationToken);
        if (waiting.Count == 0)
            return [];
        var groupOf = waiting.Select(w => w.SubjectId).ToHashSet().ToDictionary(id => id);
        foreach (var merge in await db.NameMerges.IgnoreQueryFilters().AsNoTracking().Select(m => new { m.SurvivorNameId, m.RetiredNameId }).ToListAsync(cancellationToken))
            if (groupOf.ContainsKey(merge.SurvivorNameId) && groupOf.ContainsKey(merge.RetiredNameId))
                groupOf[GroupOf(merge.RetiredNameId)] = GroupOf(merge.SurvivorNameId);

        var batches = new List<(Guid Jurisdiction, List<List<Guid>> Groups)>();
        foreach (var group in waiting.GroupBy(w => (w.JurisdictionId, Group: GroupOf(w.SubjectId))).OrderBy(g => g.Key.JurisdictionId).ThenBy(g => g.Key.Group))
        {
            if (batches.Count == 0 || batches[^1].Jurisdiction != group.Key.JurisdictionId || batches[^1].Groups.Sum(g => g.Count) + group.Count() > NamesInASave)
                batches.Add((group.Key.JurisdictionId, []));
            batches[^1].Groups.Add([.. group.Select(w => w.SubjectId).Order()]);
        }
        return batches;

        Guid GroupOf(Guid name)
        {
            while (groupOf[name] != name)
                name = groupOf[name] = groupOf[groupOf[name]];
            return name;
        }
    }

    private static async Task<int> CopyAsync(IServiceProvider services, Guid jurisdictionId, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(jurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.KeepsNoValues = true; // what is saved are the facts themselves
        var facts = await NameDescriptorReplay.ReadAsync(db, jurisdictionId, names, cancellationToken);
        if (facts.Count == 0)
            return 0;
        db.AddRange(facts);
        await db.SaveChangesAsync(cancellationToken);
        return facts.Count;
    }
}

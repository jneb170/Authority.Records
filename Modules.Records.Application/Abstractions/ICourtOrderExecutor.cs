using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Carries out the lines of a court order that take a record away (roadmap 1.20 PR 4b, D31): the only code that deletes a
/// record for good. It walks <c>CourtOrderStoreCatalog</c>, table by table, in one transaction on the handler's own context,
/// writes the tables directly, so that nothing it touches raises an event, and refuses whatever it cannot finish.
/// </summary>
public interface ICourtOrderExecutor
{
    /// <summary>
    /// Opens the transaction and holds the records the lines name against other writers. Disposed without
    /// <see cref="ICourtOrderRemoval.CommitAsync"/>, everything is undone.
    /// </summary>
    /// <param name="db">The handler's context: the re-sync of the records that stay and the order's own save run in the same transaction.</param>
    /// <param name="order">The order, tracked by <paramref name="db"/>.</param>
    Task<ICourtOrderRemoval> BeginAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken);
}

/// <summary>One order being carried out: planned, deleted, and committed, in that order.</summary>
public interface ICourtOrderRemoval : IAsyncDisposable
{
    /// <summary>Finds everything that would go, and everything that stands in the way. Changes nothing.</summary>
    /// <param name="personNames">For each line of an arrest or a citation, the name records of the person it is about, merged ones included.</param>
    Task<CourtOrderRemovalPlan> PlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken);

    /// <summary>Deletes what the plan found. Refused when the plan had an obstacle.</summary>
    Task<CourtOrderRemovalResult> DeleteAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Checks that nothing of the removed records is left, writes the journal's intents outside the records database, commits,
    /// and marks them complete. Call it last, once the order itself is saved.
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken);
}

/// <summary>Why a line cannot be carried out, in words that name no person, number or kind of record (D25).</summary>
/// <param name="LineId">The scope line.</param>
public sealed record CourtOrderObstacle(Guid LineId, string Reason);

/// <param name="Obstacles">Empty when the order can be carried out whole.</param>
/// <param name="Survivors">The records that stay and had something to do with a removed one: their read models are written again.</param>
public sealed record CourtOrderRemovalPlan(IReadOnlyList<CourtOrderObstacle> Obstacles, CourtOrderSurvivors Survivors);

public sealed record CourtOrderSurvivors(
    IReadOnlyCollection<Guid> Incidents,
    IReadOnlyCollection<Guid> Arrests,
    IReadOnlyCollection<Guid> Citations,
    IReadOnlyCollection<Guid> Cases,
    IReadOnlyCollection<Guid> Names,
    IReadOnlyCollection<Guid> Vehicles,
    IReadOnlyCollection<Guid> FieldContacts)
{
    public static readonly CourtOrderSurvivors None = new([], [], [], [], [], [], []);
}

/// <param name="Counts">What each line found and cleared, table by table (D27).</param>
/// <param name="Files">The files to delete once the transaction is committed.</param>
/// <param name="Lines">For each line that took a record, the journal entry that will say so.</param>
public sealed record CourtOrderRemovalResult(
    IReadOnlyList<CourtOrderStoreCount> Counts,
    IReadOnlyList<CourtOrderPendingFile> Files,
    IReadOnlyDictionary<Guid, CourtOrderLineRemoval> Lines);

namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>
/// The interface engine's workers at work (roadmap 1G.0, D24): inside a <see cref="Begin"/> scope a save that adds, changes
/// or deletes an incident, an arrest, a citation or a case, or a part of an incident or arrest report, is refused by
/// <c>AppDbContext</c>. A worker's save has no user, so the lock and the review freeze would let it through and the change
/// would carry nobody's name: what an outside system sends becomes a suggestion a person accepts as themselves (D15), or an
/// outside reference beside the record (D24), never a change made by the engine. The two exceptions are the agency's own choice (D17): a
/// draft report from a call, for the officer dispatch lists (<see cref="AllowDraft"/>), and, on a connection that accepts by itself, dispatch's
/// correction of what a report took from its call (<see cref="AllowChange"/>).
/// </summary>
/// <remarks>
/// An <see cref="AsyncLocal{T}"/> scope, as <see cref="Abstractions.SystemAccess"/> is: it covers the call chain that began it
/// and nothing else. Every engine worker begins it around its whole pass, together with system mode.
/// </remarks>
public static class InterfaceEngineWork
{
    private static readonly AsyncLocal<int> Depth = new();
    private static readonly AsyncLocal<Allowance?> Allowed = new();

    /// <summary>True inside a <see cref="Begin"/> scope on this call chain.</summary>
    public static bool IsActive => Depth.Value > 0;

    /// <summary>Begins engine work for this call chain until the returned scope is disposed.</summary>
    public static IDisposable Begin()
    {
        Depth.Value++;
        return new Scope();
    }

    /// <summary>
    /// The report the save in progress may add as a draft (D17), or null: every other change to a record stays refused.
    /// </summary>
    public static Guid? DraftId => IsActive && Allowed.Value is { IsDraft: true } draft ? draft.IncidentId : null;

    /// <summary>The report the save in progress may correct from its call (D17), or null.</summary>
    public static Guid? ChangedId => IsActive && Allowed.Value is { IsDraft: false } change ? change.IncidentId : null;

    /// <summary>
    /// Lets the saves of this call chain add the draft report <paramref name="incidentId"/>, with its reporting officer, its link to the
    /// call and where it came from, and nothing else of any record, until the returned scope is disposed. Only
    /// <c>CallDraftMaker</c> begins it, around the one save that makes the draft.
    /// </summary>
    internal static IDisposable AllowDraft(Guid incidentId) => Allow(incidentId, isDraft: true);

    /// <summary>
    /// Lets the saves of this call chain correct the call number and the report time of the report <paramref name="incidentId"/>, not approved,
    /// and say where that came from, and nothing else of any record, until the returned scope is disposed. Only <c>CallChangeApplier</c>
    /// begins it, around the transaction that makes the change and what follows its commit: the read models' copies of the report are
    /// written then, by the handlers of what the save raised.
    /// </summary>
    internal static IDisposable AllowChange(Guid incidentId) => Allow(incidentId, isDraft: false);

    private static AllowanceScope Allow(Guid incidentId, bool isDraft)
    {
        if (!IsActive || Allowed.Value is not null)
            throw new InvalidOperationException("The engine makes or changes a report inside a worker's own work, one at a time.");
        if (incidentId == Guid.Empty)
            throw new ArgumentException("One report is allowed at a time.", nameof(incidentId));
        Allowed.Value = new Allowance(incidentId, isDraft);
        return new AllowanceScope();
    }

    private sealed record Allowance(Guid IncidentId, bool IsDraft);

    private sealed class AllowanceScope : IDisposable
    {
        public void Dispose() => Allowed.Value = null;
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Depth.Value--;
        }
    }
}

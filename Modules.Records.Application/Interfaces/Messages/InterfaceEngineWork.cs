namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>
/// The interface engine's workers at work (roadmap 1G.0, D24): inside a <see cref="Begin"/> scope a save that adds, changes
/// or deletes an incident, an arrest, a citation or a case, or a part of an incident or arrest report, is refused by
/// <c>AppDbContext</c>. A worker's save has no user, so the lock and the review freeze would let it through and the change
/// would carry nobody's name: what an outside system sends becomes a suggestion a person accepts as themselves (D15), or an
/// outside reference beside the record (D24), never a change made by the engine. The one record the engine starts is a draft report
/// from a call, for the officer dispatch lists, where the agency has chosen that (D17): <see cref="AllowDraft"/>.
/// </summary>
/// <remarks>
/// An <see cref="AsyncLocal{T}"/> scope, as <see cref="Abstractions.SystemAccess"/> is: it covers the call chain that began it
/// and nothing else. Every engine worker begins it around its whole pass, together with system mode.
/// </remarks>
public static class InterfaceEngineWork
{
    private static readonly AsyncLocal<int> Depth = new();
    private static readonly AsyncLocal<Guid?> Draft = new();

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
    public static Guid? DraftId => IsActive ? Draft.Value : null;

    /// <summary>
    /// Lets the saves of this call chain add the draft report <paramref name="incidentId"/>, with its reporting officer, its link to the
    /// call and where it came from, and nothing else of any record, until the returned scope is disposed. Only
    /// <c>CallDraftMaker</c> begins it, around the one save that makes the draft.
    /// </summary>
    internal static IDisposable AllowDraft(Guid incidentId)
    {
        if (!IsActive || Draft.Value is not null)
            throw new InvalidOperationException("A draft is made inside an engine worker's own work, one at a time.");
        if (incidentId == Guid.Empty)
            throw new ArgumentException("A draft is one report.", nameof(incidentId));
        Draft.Value = incidentId;
        return new DraftScope();
    }

    private sealed class DraftScope : IDisposable
    {
        public void Dispose() => Draft.Value = null;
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

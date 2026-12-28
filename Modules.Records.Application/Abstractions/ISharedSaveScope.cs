namespace Modules.Records.Application.Abstractions;

/// <summary>
/// One database context and one transaction for the commands a single request sends (roadmap 4.13, entry by type, E20):
/// a whole new report saved at once, all of it or none. While a shared save is open in a request's scope, every
/// <see cref="IApplicationDbContext"/> and every lease of <see cref="IApplicationDbContextFactory"/> handed out in that
/// scope is the shared context, so each command's save joins the transaction and each check reads what the commands
/// before it wrote. A save on it writes its outbox rows and keeps its events, and dispatches none: they are delivered
/// once, on ordinary contexts, after the commit (<see cref="ISharedSave.CommitAsync"/>).
/// </summary>
/// <remarks>
/// Held per request scope, never per circuit: the host allows it only on a person's <c>/api</c> request. A scope of its
/// own (the audit writer's, a background worker's) has a scope of its own and never sees another's shared context.
/// <see cref="IApplicationDbContext"/> stays transient everywhere else. Only the handler that starts a report opens one
/// (an architecture test keeps the list).
/// </remarks>
public interface ISharedSaveScope
{
    /// <summary>The shared context while a shared save is open in this scope; otherwise null.</summary>
    IApplicationDbContext? Current { get; }

    /// <summary>
    /// Opens the shared save: a new context with a transaction begun on it. Refused where the host does not allow one, and
    /// while another is open in this scope (it cannot nest).
    /// </summary>
    Task<ISharedSave> OpenAsync(CancellationToken cancellationToken);
}

/// <summary>
/// An open shared save. Disposing it without <see cref="CommitAsync"/> rolls everything back and discards the events it
/// kept; either way the shared context is gone before the caller's answer is written.
/// </summary>
public interface ISharedSave : IAsyncDisposable
{
    /// <summary>The shared context.</summary>
    IApplicationDbContext Context { get; }

    /// <summary>
    /// Forgets what the context tracks, between two commands: each command reads the records as they are in the database,
    /// as it would on a context of its own.
    /// </summary>
    void BetweenCommands();

    /// <summary>
    /// Commits, closes the shared context, then delivers the kept events once on an ordinary context, marks their outbox
    /// rows delivered and marks the request's change rows written (the audit). A failed delivery is left to the outbox
    /// processor, as after any save. Refused as a lost race (<see cref="Domain.Common.Exceptions.RecordVersionConflictException"/>), with
    /// nothing saved, where a save on the shared context failed, though the command that made it caught the failure and went on.
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken);
}

/// <summary>Says whether the request being served may open a shared save. Absent, any scope may (tests, tools).</summary>
public interface ISharedSaveGate
{
    bool MayOpen { get; }
}

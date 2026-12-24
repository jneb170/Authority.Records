namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The lock that has the changes of who holds what in an agency take turns across every instance of the application (roadmap 1.3R,
/// R14): held in the accounts database from before a change is checked until it is saved, by the changes of a role as well, whose rows
/// are in the other database. Taken by <c>LastAdministratorRule</c> alone, which has them take turns within the process first, so
/// each instance waits here with one connection at most.
/// </summary>
public interface IAccessChangeLock
{
    /// <summary>
    /// Waits for, and holds until the result is disposed, the turn of each of <paramref name="agencies"/> (<see cref="Guid.Empty"/>: the
    /// one the people of no agency share), taken together and always in the same order, so two changes that share agencies never wait on each other. Null, with nothing held, for a store one process has
    /// to itself (the tests' SQLite).
    /// </summary>
    /// <exception cref="TimeoutException">Another instance keeps one too long; nothing is held. <c>LastAdministratorRule</c> refuses the
    /// change for it (<see cref="AccessChangeBusyException"/>).</exception>
    Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default);
}

/// <summary>
/// A change of who holds what whose turn was not had in time, in this process or in the database; nothing was changed. A rule of the
/// store's state, so it is refused with its message (422 <c>refused</c> on <c>/api/v1</c>), and thrown by the Application, whose
/// messages are the ones shown.
/// </summary>
public sealed class AccessChangeBusyException(Exception? innerException = null) : InvalidOperationException(
    "Someone else is changing roles or people in this agency, and it is taking too long. Nothing was changed. Try again in a moment.",
    innerException);

/// <summary>For a host with no accounts, where nobody holds anything.</summary>
internal sealed class NoAccessChangeLock : IAccessChangeLock
{
    public Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default) =>
        Task.FromResult<IAsyncDisposable?>(null);
}

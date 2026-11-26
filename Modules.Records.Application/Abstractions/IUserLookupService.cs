namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Resolves display names for users by ID.
/// Implemented in infrastructure to keep Application layer free of Identity dependencies.
/// </summary>
public interface IUserLookupService
{
    /// <summary>
    /// Returns the full name ("First Last") for <paramref name="userId"/>,
    /// falling back to email/username if the name is not set. Returns <c>null</c> if not found.
    /// </summary>
    Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk lookup — returns a dictionary of userId → display name for the given IDs.
    /// Missing or unknown users are omitted from the result.
    /// </summary>
    Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// The agency the user belongs to, or <c>null</c> when the user is not found. Used to keep a lock
    /// takeover on a shared master-index record within the holder's agency (issue #127).
    /// </summary>
    Task<Guid?> GetAgencyIdAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<Guid?>(null);

    /// <summary>
    /// The names of those of <paramref name="userIds"/> who belong to <paramref name="jurisdictionId"/>, as a client may
    /// show them beside a record (who created, changed or locks it). Name only: a user with no name set is left out
    /// rather than shown by e-mail address, and so is anyone outside the jurisdiction.
    /// </summary>
    Task<Dictionary<Guid, string>> GetNamesInJurisdictionAsync(
        IEnumerable<Guid> userIds, Guid jurisdictionId, CancellationToken cancellationToken = default)
        => Task.FromResult(new Dictionary<Guid, string>());
}

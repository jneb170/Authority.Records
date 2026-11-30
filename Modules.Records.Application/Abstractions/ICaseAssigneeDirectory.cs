namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Who can hold a case: active users of an agency in one of <see cref="RoleNames.CaseHolders"/> that holds
/// <see cref="Permissions.CaseWork"/> in the agency.
/// Implemented in infrastructure over Identity, so the application layer stays free of it.
/// </summary>
public interface ICaseAssigneeDirectory
{
    /// <summary>
    /// Active users of <paramref name="agencyId"/> who can be primary investigator, ordered by role then name.
    /// Temporary public-demo visitor accounts and the shared demo sign-in account are left out of the list (they can still hold cases).
    /// </summary>
    Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>True when the user is active, belongs to the agency and holds a case-holding role.</summary>
    Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>The agency's name, for documents such as the filing packet's cover sheet; null when unknown.</summary>
    Task<string?> GetAgencyNameAsync(Guid agencyId, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);
}

/// <param name="Role">The most specific case-holding role the user has: Investigator, Officer or Supervisor.</param>
public sealed record CaseAssigneeDto(Guid UserId, string DisplayName, string Role);

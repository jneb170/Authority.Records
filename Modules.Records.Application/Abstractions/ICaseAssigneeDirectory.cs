namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Who can hold a case (roadmap 1.3R, R16): active users of an agency who hold <see cref="Permissions.CaseWork"/> there, whichever
/// of its roles gives it, administrators and the agency's own roles included.
/// Implemented in infrastructure over Identity, so the application layer stays free of it.
/// </summary>
public interface ICaseAssigneeDirectory
{
    /// <summary>
    /// Active users of <paramref name="agencyId"/> who can be primary investigator, ordered by name.
    /// Temporary public-demo visitor accounts and the shared demo sign-in account are left out of the list (they can still hold cases).
    /// </summary>
    Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>True when the user is active, belongs to the agency and holds <see cref="Permissions.CaseWork"/> there.</summary>
    Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>The agency's name, for documents such as the filing packet's cover sheet; null when unknown.</summary>
    Task<string?> GetAgencyNameAsync(Guid agencyId, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);
}

/// <param name="Role">
/// The names of the user's roles that hold <see cref="Permissions.CaseWork"/>, as the agency calls them and in the order it lists them,
/// separated by commas. Their other roles are not named.
/// </param>
public sealed record CaseAssigneeDto(Guid UserId, string DisplayName, string Role);

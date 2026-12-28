namespace Modules.Records.Application.Abstractions;

/// <summary>An agency as the identity store holds it.</summary>
public sealed record AgencyListing(Guid Id, Guid JurisdictionId, string Name, string Code, bool IsActive);

/// <summary>
/// The agencies, which live with the users in the identity store (roadmap 1.26): what agency setup reads and writes there.
/// Implemented in <c>Shared.Infrastructure</c> over <c>AuthDbContext</c>.
/// </summary>
public interface IAgencyDirectory
{
    /// <summary>The agency, or null when there is none with that id.</summary>
    Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>The jurisdiction's active agencies, by name (roadmap 3.11: who a region's setting reaches).</summary>
    Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default);

    /// <summary>The jurisdiction's state as its record holds it (a code or a name; empty when unset).</summary>
    Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default);

    /// <summary>Whether an agency of the jurisdiction already uses <paramref name="code"/>, ignoring case and spaces around it.</summary>
    Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the agency, active, under <paramref name="agencyId"/>, and makes <paramref name="memberUserId"/> (when given)
    /// a member of it, in one save.
    /// </summary>
    Task CreateAsync(Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default);
}

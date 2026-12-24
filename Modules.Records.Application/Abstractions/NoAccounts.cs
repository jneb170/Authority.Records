namespace Modules.Records.Application.Abstractions;

/// <summary>
/// The accounts of a host that has none, as most of the tests' (<see cref="NoUserAgencyRoles"/> is who holds a role there): nobody to find,
/// no agency listed, and nothing to write to. <c>Shared.Infrastructure</c> replaces it with the accounts database's.
/// </summary>
internal sealed class NoAccounts : IUserRoleStore, IAgencyDirectory, IUserAffiliations
{
    public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult<UserRoleAccount?>(null);

    public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UserRoleAccount>>([]);

    public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);

    public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
        Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) => throw None();

    Task<AgencyListing?> IAgencyDirectory.FindAsync(Guid agencyId, CancellationToken cancellationToken) => Task.FromResult<AgencyListing?>(null);

    public Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AgencyListing>>([]);

    public Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    public Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task CreateAsync(
        Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default) => throw None();

    public Task<UserAffiliation?> GetAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<UserAffiliation?>(null);

    public Task SetAsync(Guid agencyId, Guid userId, UserAffiliation? affiliation, CancellationToken cancellationToken = default) => throw None();

    private static InvalidOperationException None() => new("This host has no accounts database.");
}

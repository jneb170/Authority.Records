using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Roles;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// The accounts store of a harness that has no accounts database (roadmap 1.3 PR 7c): the role commands read it through
/// <c>ISeparationOfDuties</c> for the holders of a role whose change an agency's separation rule would refuse, and it holds
/// none. A harness that tests user roles registers the real <c>UserRoleStore</c>; nothing here writes a role.
/// </summary>
public sealed class NoAccountsRoleStore : IUserRoleStore
{
    /// <summary>The last-administrator rule (1.3R, R14) where there are no accounts: it finds no administrator, so refuses nothing.</summary>
    public static LastAdministratorRule LastAdministrator(IAgencyRolePermissions roles) =>
        new(new NoAccountsRoleStore(), roles, new AgencyDays(), new NoAgencies(), new OneInstance());

    public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<UserRoleAccount?>(null);

    public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UserRoleAccount>>([]);

    public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);

    public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
        Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This harness has no accounts database to give roles in.");

    private sealed class NoAgencies : IAgencyDirectory
    {
        public Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<AgencyListing?>(null);
        public Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyListing>>([]);
        public Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task CreateAsync(Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This harness has no accounts database to make an agency in.");
    }

    /// <summary>One instance of the application, with nobody to take turns with.</summary>
    private sealed class OneInstance : IAccessChangeLock
    {
        public Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable?>(null);
    }
}

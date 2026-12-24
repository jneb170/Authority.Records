using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// The accounts store of a harness that has no accounts database (roadmap 1.3 PR 7c): the role commands read it through
/// <c>ISeparationOfDuties</c> for the holders of a role whose change an agency's separation rule would refuse, and it holds
/// none. A harness that tests user roles registers the real <c>UserRoleStore</c>; nothing here writes a role.
/// </summary>
public sealed class NoAccountsRoleStore : IUserRoleStore
{
    public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<UserRoleAccount?>(null);

    public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UserRoleAccount>>([]);

    public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);

    public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
        Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This harness has no accounts database to give roles in.");
}

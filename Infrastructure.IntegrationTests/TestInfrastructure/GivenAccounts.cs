using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// <see cref="IUserRoleStore"/> for a test without the accounts database that asks who an agency's accounts are (who is told of a
/// connection's stop, roadmap 1G.0 PR 23): the accounts the test gave it, read only. Their roles on a day are
/// <see cref="GivenUserAgencyRoles"/>' to say.
/// </summary>
public sealed class GivenAccounts(params UserRoleAccount[] accounts) : IUserRoleStore
{
    /// <summary>An active account whose home agency is <paramref name="agencyId"/>, with one standing role.</summary>
    public static UserRoleAccount Of(Guid userId, Guid jurisdictionId, Guid agencyId, string role) =>
        new(userId, jurisdictionId, agencyId, true, [role], [agencyId]);

    public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(accounts.FirstOrDefault(a => a.UserId == userId));

    public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UserRoleAccount>>([.. accounts.Where(a => a.Agencies.Contains(agencyId))]);

    public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);

    public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
        Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("This harness has no accounts database to give roles in.");
}

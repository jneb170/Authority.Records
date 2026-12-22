using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// An agency with no accounts, for a test of the interface engine that has no officer to answer a crosswalk with; a test about
/// officers registers its own directory.
/// </summary>
public sealed class EmptyUserDirectory : IUserDirectory
{
    public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AgencyUserDto>>([]);

    public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(false);
}

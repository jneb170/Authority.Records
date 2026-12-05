using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>A user lookup that knows the display names a test gives it, and nobody else.</summary>
/// <param name="agencies">Each user's agency, for the checks that a user belongs to the caller's agency; none known when null.</param>
public sealed class TestUserNames(IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, Guid>? agencies = null) : IUserLookupService
{
    public Task<Guid?> GetAgencyIdAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(agencies is not null && agencies.TryGetValue(userId, out var agency) ? agency : (Guid?)null);

    public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(names.TryGetValue(userId, out var name) ? name : null);

    public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default)
        => Task.FromResult(userIds.Distinct().Where(names.ContainsKey).ToDictionary(id => id, id => names[id]));

    public Task<Dictionary<Guid, string>> GetNamesInJurisdictionAsync(
        IEnumerable<Guid> userIds, Guid jurisdictionId, CancellationToken cancellationToken = default)
        => GetDisplayNamesAsync(userIds, cancellationToken);
}

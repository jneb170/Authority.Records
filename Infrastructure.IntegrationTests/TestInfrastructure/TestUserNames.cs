using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>A user lookup that knows the display names a test gives it, and nobody else.</summary>
public sealed class TestUserNames(IReadOnlyDictionary<Guid, string> names) : IUserLookupService
{
    public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(names.TryGetValue(userId, out var name) ? name : null);

    public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default)
        => Task.FromResult(userIds.Distinct().Where(names.ContainsKey).ToDictionary(id => id, id => names[id]));

    public Task<Dictionary<Guid, string>> GetNamesInJurisdictionAsync(
        IEnumerable<Guid> userIds, Guid jurisdictionId, CancellationToken cancellationToken = default)
        => GetDisplayNamesAsync(userIds, cancellationToken);
}

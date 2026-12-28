using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>An agency with as many custodians of records as the test says: none until it does.</summary>
public sealed class TestRecordsCustodians : IRecordsCustodians
{
    public int Count { get; set; }

    public Task<int> CountAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(Count);

    /// <summary>Who they are, where a test says: a seal leaves their locks on the record.</summary>
    public List<Guid> Ids { get; } = [];

    public Task<IReadOnlyCollection<Guid>> IdsAsync(Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyCollection<Guid>>(Ids);
}

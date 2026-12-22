using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>The agencies of one jurisdiction, for tests with no accounts database.</summary>
internal sealed class FixedAgencies(Guid jurisdictionId, params (Guid Id, string Name)[] agencies) : IAgencyDirectory
{
    public List<AgencyListing> Agencies { get; } = [.. agencies.Select(a => new AgencyListing(a.Id, jurisdictionId, a.Name, a.Name[..1], IsActive: true))];

    public Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Agencies.FirstOrDefault(a => a.Id == agencyId));

    public Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AgencyListing>>([.. Agencies.Where(a => a.JurisdictionId == jurisdictionId && a.IsActive).OrderBy(a => a.Name)]);

    public Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task CreateAsync(Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

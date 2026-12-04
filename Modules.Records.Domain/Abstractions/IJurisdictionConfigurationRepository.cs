using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Abstractions;

/// <summary>
/// Reads a jurisdiction's configuration. Its settings are changed only through their MediatR commands, which write each
/// change's audit row in the same save (roadmap 1.4 PR 4c).
/// </summary>
public interface IJurisdictionConfigurationRepository
{
    Task<JurisdictionConfiguration?> GetByJurisdictionIdAsync(
        Guid jurisdictionId,
        CancellationToken cancellationToken);
}

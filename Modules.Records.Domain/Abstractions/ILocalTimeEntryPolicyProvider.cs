using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Abstractions;

/// <summary>
/// Resolves an agency's <see cref="ConfigurationKeys.AmbiguousLocalTime"/> and
/// <see cref="ConfigurationKeys.NonexistentLocalTime"/> settings (#134), with the defaults when unset.
/// </summary>
public interface ILocalTimeEntryPolicyProvider
{
    /// <summary>The agency's policy, or <see cref="LocalTimeEntryPolicy.Default"/> when it has none set (or is <see cref="Guid.Empty"/>).</summary>
    LocalTimeEntryPolicy GetPolicy(Guid agencyId);
}

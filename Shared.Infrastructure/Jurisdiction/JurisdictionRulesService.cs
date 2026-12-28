using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Infrastructure.Services;

/// <summary>
/// The close rules through the settings' layers (roadmap 3.11, D12): the agency's value where it may hold one, else its
/// region's, else off. Read for the record's own jurisdiction and agency, whoever is signed in.
/// </summary>
/// <remarks>
/// Scoped, so in the Blazor host it lives as long as the circuit; each call uses its own short-lived context from
/// <see cref="IApplicationDbContextFactory"/> rather than one context for the circuit, which two calls at once would
/// share (PostgreSQL refuses that; SQLite's synchronous I/O hid it). Read-only, and so never a value cached for the circuit.
/// </remarks>
public sealed class JurisdictionRulesService : IJurisdictionRulesService
{
    private readonly IApplicationDbContextFactory _contexts;

    public JurisdictionRulesService(IApplicationDbContextFactory contexts)
    {
        _contexts = contexts;
    }

    public bool MustCloseAllArrests(Guid jurisdictionId, Guid agencyId) =>
        IsOn(jurisdictionId, agencyId, ConfigurationKeys.MustCloseAllArrests);

    public bool MustCloseAllCitations(Guid jurisdictionId, Guid agencyId) =>
        IsOn(jurisdictionId, agencyId, ConfigurationKeys.MustCloseAllCitations);

    private bool IsOn(Guid jurisdictionId, Guid agencyId, string key)
    {
        using var lease = _contexts.Create();
        return AgencySettings.ReadOf(lease.Context, jurisdictionId, agencyId).Effective(key) == AttachmentSettingValues.On;
    }
}

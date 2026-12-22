using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands.UpdateJurisdictionGoogleMapsApiKey;

/// <summary>
/// Saves the jurisdiction's Google Maps key, and a change row saying it was set, replaced or removed, in the same save
/// (roadmap 1.4 PR 4c). The key is a secret: the row never holds it, nor any part of it.
/// </summary>
public sealed class UpdateJurisdictionGoogleMapsApiKeyHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider) : IRequestHandler<UpdateJurisdictionGoogleMapsApiKeyCommand>
{
    public async Task Handle(UpdateJurisdictionGoogleMapsApiKeyCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var config = await dbContext.JurisdictionConfigurations
            .FirstOrDefaultAsync(x => x.JurisdictionId == jurisdictionId, cancellationToken);

        if (config is null)
        {
            config = new JurisdictionConfiguration(jurisdictionId, false, false);
            dbContext.JurisdictionConfigurations.Add(config);
        }

        var before = config.GoogleMapsApiKey;
        config.UpdateGoogleMapsApiKey(request.ApiKey);
        var after = config.GoogleMapsApiKey;

        var change = (before, after) switch
        {
            (null, null) => null,
            (null, _) => "set",
            (_, null) => "removed",
            _ when string.Equals(before, after, StringComparison.Ordinal) => null,
            _ => "replaced",
        };

        if (change is not null)
        {
            dbContext.AuditLogReadModels.Add(JurisdictionSettingChangeRows.Create(
                jurisdictionId, config.Id, tenantProvider,
                eventType: "JurisdictionGoogleMapsKeyChanged",
                // A credential the whole jurisdiction's maps use.
                severity: "Warning",
                message: $"Google Maps key {change}.",
                payload: new { GoogleMapsApiKey = change }));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}

using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Vehicles;

/// <summary>The agency's vehicle index settings (roadmap 1.9), read through the settings catalog.</summary>
internal sealed record VehicleSettings(IReadOnlyList<string> RequiredFields)
{
    public static async Task<VehicleSettings> GetAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new VehicleSettings(
            VehicleRequiredFields.FromSetting(settings.Effective(ConfigurationKeys.VehicleRequiredFields)));
    }
}

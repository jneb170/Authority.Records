using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Vehicles;

/// <summary>The agency's vehicle index settings (roadmap 1.9), read through the settings catalog.</summary>
internal sealed record VehicleSettings(
    IReadOnlyList<string> RequiredFields,
    string DuplicateMatch,
    string DuplicateVinMatch,
    IReadOnlyList<string> StatusSupervised,
    IReadOnlyList<string> StatusNotice,
    string IndexFromCitations)
{
    public static async Task<VehicleSettings> GetAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new VehicleSettings(
            VehicleRequiredFields.FromSetting(settings.Effective(ConfigurationKeys.VehicleRequiredFields)),
            VehicleDuplicateMatchModes.Resolve(settings.Effective(ConfigurationKeys.VehicleDuplicateMatch)),
            VehicleDuplicateVinMatchModes.Resolve(settings.Effective(ConfigurationKeys.VehicleDuplicateVinMatch)),
            VehicleStatusValues.FromSetting(settings.Effective(ConfigurationKeys.VehicleStatusSupervised), VehicleStatusValues.SupervisedDefault),
            VehicleStatusValues.FromSetting(settings.Effective(ConfigurationKeys.VehicleStatusNotice), VehicleStatusValues.NoticeDefault),
            VehicleIndexFromCitationsModes.Resolve(settings.Effective(ConfigurationKeys.VehicleIndexFromCitations)));
    }
}

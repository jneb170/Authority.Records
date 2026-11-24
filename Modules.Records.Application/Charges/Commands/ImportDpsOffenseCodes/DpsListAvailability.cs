using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

/// <summary>
/// The DPS offense code list and the UCR Offense Code Table are published by the Texas Department of
/// Public Safety and describe Texas statutes, so only an agency whose <see cref="ConfigurationKeys.AgencyState"/>
/// is Texas may import them.
/// </summary>
internal static class DpsListAvailability
{
    public static async Task EnsureAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken);
        if (!settings.State.HasDpsOffenseCodeList)
            throw new InvalidOperationException(
                $"The DPS offense code files are published by the Texas Department of Public Safety and apply only to Texas agencies. " +
                $"This agency's state is {settings.State.Name} (setting {ConfigurationKeys.AgencyState}).");
    }
}

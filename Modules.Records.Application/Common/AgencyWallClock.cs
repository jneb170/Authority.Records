using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// <see cref="IAgencyWallClock"/> for the tenant's active agency. The zone is looked up on each
/// read, so a validator held for a whole Blazor circuit sees a changed <c>TimeZoneId</c>.
/// </summary>
public sealed class AgencyWallClock(
    IAgencyTimeZoneProvider agencyTimeZones,
    ITenantProvider tenantProvider,
    TimeProvider? timeProvider = null) : IAgencyWallClock
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public DateTime Now => AgencyTimeZone.ToAgencyTime(
        _timeProvider.GetUtcNow().UtcDateTime,
        agencyTimeZones.GetTimeZone(tenantProvider.GetAgencyId()));
}

/// <summary>
/// Reads an agency's <see cref="ConfigurationKeys.TimeZoneId"/> from
/// <see cref="IApplicationDbContext.AgencyConfigurations"/>, with the default zone when unset.
/// </summary>
/// <remarks>
/// It is synchronous because FluentValidation validators and domain close policies run
/// synchronously. Each lookup resolves its own <see cref="IApplicationDbContext"/> (which is
/// transient), so a scoped validator never shares one context across a Blazor circuit.
/// </remarks>
public sealed class AgencyTimeZoneProvider(IServiceProvider services) : IAgencyTimeZoneProvider
{
    public TimeZoneInfo GetTimeZone(Guid agencyId)
    {
        if (agencyId == Guid.Empty)
            return AgencyTimeZone.FromConfigValue(null);

        var db = services.GetRequiredService<IApplicationDbContext>();
        var value = db.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.TimeZoneId)
            .Select(c => c.Value)
            .FirstOrDefault();

        return AgencyTimeZone.FromConfigValue(value);
    }
}

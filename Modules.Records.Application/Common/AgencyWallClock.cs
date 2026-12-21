using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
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
    TimeProvider? timeProvider = null,
    ILocalTimeEntryPolicyProvider? entryPolicies = null) : IAgencyWallClock
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public DateTime UtcNow => DateTime.SpecifyKind(_timeProvider.GetUtcNow().UtcDateTime, DateTimeKind.Utc);

    public DateTime Now => AgencyTimeZone.ToAgencyTime(UtcNow, AgencyZone());

    public TimeZoneInfo EntryZone(string? entryTimeZoneId)
        => EntryTimeZone.Resolve(entryTimeZoneId, AgencyZone) ?? AgencyZone();

    public LocalTimeEntryPolicy EntryPolicy
        => entryPolicies?.GetPolicy(tenantProvider.GetAgencyId()) ?? LocalTimeEntryPolicy.Default;

    public LocalTimeEntryResult ReadEntry(DateTime local, string? entryTimeZoneId, AmbiguousTimeChoice? choice)
        => LocalTimeEntry.Resolve(local, EntryZone(entryTimeZoneId), choice, EntryPolicy);

    private TimeZoneInfo AgencyZone() => agencyTimeZones.GetTimeZone(tenantProvider.GetAgencyId());
}

/// <summary>
/// Reads an agency's <see cref="ConfigurationKeys.AmbiguousLocalTime"/> and
/// <see cref="ConfigurationKeys.NonexistentLocalTime"/> settings, with <see cref="ConfigurationKeys.TimeDisplayFormat"/>,
/// through <see cref="AgencySettings"/>. Synchronous, with its own short-lived context, for the same reasons as
/// <see cref="AgencyTimeZoneProvider"/>.
/// </summary>
public sealed class LocalTimeEntryPolicyProvider(IApplicationDbContextFactory dbFactory) : ILocalTimeEntryPolicyProvider
{
    public LocalTimeEntryPolicy GetPolicy(Guid agencyId)
    {
        if (agencyId == Guid.Empty)
            return LocalTimeEntryPolicy.Default;

        using var lease = dbFactory.Create();
        var settings = AgencySettings.Read(lease.Context, agencyId);
        return LocalTimeEntryPolicy.FromConfigValues(
            settings.Effective(ConfigurationKeys.AmbiguousLocalTime), settings.Effective(ConfigurationKeys.NonexistentLocalTime),
            settings.Effective(ConfigurationKeys.TimeDisplayFormat));
    }
}

/// <summary>
/// Reads an agency's <see cref="ConfigurationKeys.TimeZoneId"/> through <see cref="AgencySettings"/>, which gives the
/// default zone when it is unset.
/// </summary>
/// <remarks>
/// It is synchronous because FluentValidation validators and domain close policies run
/// synchronously. Each lookup creates its own context through
/// <see cref="IApplicationDbContextFactory"/> and disposes it straight away, so a scoped
/// validator never shares one context across a Blazor circuit, and the lookups do not leave a
/// context behind for the container to hold until the circuit ends.
/// </remarks>
public sealed class AgencyTimeZoneProvider(IApplicationDbContextFactory dbFactory) : IAgencyTimeZoneProvider
{
    public TimeZoneInfo GetTimeZone(Guid agencyId)
    {
        if (agencyId == Guid.Empty)
            return AgencyTimeZone.FromConfigValue(null);

        using var lease = dbFactory.Create();
        return AgencyTimeZone.FromConfigValue(AgencySettings.Read(lease.Context, agencyId).Effective(ConfigurationKeys.TimeZoneId));
    }
}

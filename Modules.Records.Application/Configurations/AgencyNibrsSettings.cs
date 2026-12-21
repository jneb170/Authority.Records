using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Configurations;

/// <summary>
/// The agency settings NIBRS reporting reads, resolved with their defaults: the state, the ORI
/// (null when unset or invalid), whether the agency reports cargo theft, its time zone, for
/// agency-local dates, how its arrest types report as DE 43, and the order it ranks drug types in.
/// </summary>
public sealed record AgencyNibrsSettings(StateProfile State, string? Ori, bool ReportsCargoTheft, TimeZoneInfo TimeZone)
{
    public NibrsArrestTypeMap ArrestTypeMap { get; init; } = NibrsArrestTypeMap.DefaultMap;

    /// <summary>
    /// The order the agency ranks drug types in (<see cref="ConfigurationKeys.NibrsDrugPriority"/>, roadmap 1.10N D7), or
    /// the state's default when unset or invalid.
    /// </summary>
    public IReadOnlyList<string> DrugPriority
    {
        get => _drugPriority ?? State.DefaultNibrsDrugPriority;
        init => _drugPriority = value;
    }

    private readonly IReadOnlyList<string>? _drugPriority;

    /// <summary>
    /// The agency these settings are of. NIBRS reads that build an agency's report (<c>NibrsArresteeLoader</c>) are pinned
    /// to it, so background work with no signed-in user, whose query filters are jurisdiction-wide (the outbox
    /// processor), never mixes in another agency's records.
    /// </summary>
    public Guid AgencyId { get; init; }

    /// <summary>The agency's date now.</summary>
    public DateOnly Today(DateTime utcNow) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), TimeZone));

    /// <summary>Reads the agency's NIBRS settings in one query.</summary>
    public static async Task<AgencyNibrsSettings> GetAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new AgencyNibrsSettings(
            settings.State,
            NibrsSettings.Ori(settings.Effective(ConfigurationKeys.AgencyOri)),
            NibrsSettings.ReportsCargoTheft(settings.Effective(ConfigurationKeys.NibrsReportsCargoTheft)),
            AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)))
        {
            ArrestTypeMap = NibrsArrestTypeMap.FromConfigValue(settings.Effective(ConfigurationKeys.NibrsArrestTypeMap)),
            DrugPriority = NibrsDrugPriorities.FromConfigValue(settings.Effective(ConfigurationKeys.NibrsDrugPriority), settings.State),
            AgencyId = agencyId,
        };
    }
}

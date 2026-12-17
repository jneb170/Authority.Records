using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// What setting up an agency asks for, with each value's default and allowed values from the settings catalog (roadmap
/// 1.26), and what setup applies and leaves to the agency. The state defaults to the jurisdiction's.
/// </summary>
[RequiresPermission(Permissions.AgencySetUp)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencySetupDefaultsQuery : IRequest<AgencySetupDefaults>;

/// <param name="Field">The request field that carries it (<c>state</c>, <c>timeZoneId</c>, ...).</param>
/// <param name="Suggestions">Common values, where the allowed values are too many to list (time zones).</param>
public sealed record AgencySetupField(
    string Field,
    string Key,
    string Title,
    string Description,
    SettingKind Kind,
    bool Required,
    string? DefaultValue,
    IReadOnlyList<SettingChoice> AllowedValues,
    IReadOnlyList<string> Suggestions);

/// <param name="Applies">What setup writes, in plain words.</param>
/// <param name="StillToAdd">What has no sensible default, which the new agency adds itself.</param>
public sealed record AgencySetupDefaults(
    IReadOnlyList<AgencySetupField> Fields,
    IReadOnlyList<string> Applies,
    IReadOnlyList<string> StillToAdd);

public sealed class GetAgencySetupDefaultsHandler(ITenantProvider tenantProvider, IAgencyDirectory agencies)
    : IRequestHandler<GetAgencySetupDefaultsQuery, AgencySetupDefaults>
{
    /// <summary>The zones of the states and territories, offered first; any IANA zone is accepted.</summary>
    internal static readonly IReadOnlyList<string> UsTimeZones =
    [
        "America/New_York", "America/Chicago", "America/Denver", "America/Phoenix", "America/Los_Angeles",
        "America/Anchorage", "Pacific/Honolulu", "America/Puerto_Rico", "Pacific/Guam", "Pacific/Pago_Pago",
    ];

    public async Task<AgencySetupDefaults> Handle(GetAgencySetupDefaultsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionState = UsStates.Normalize(await agencies.GetJurisdictionStateAsync(tenantProvider.GetJurisdictionId(), cancellationToken));
        var state = StateProfile.FromConfigValue(jurisdictionState ?? ConfigurationKeys.DefaultAgencyState);

        var fields = AgencySetupChoices.Keys.Select(key =>
        {
            var d = SettingsCatalog.Get(key);
            var allowed = key == ConfigurationKeys.AgencyState
                ? UsStates.All.Select(s => new SettingChoice(s.Code, s.Name)).ToList()
                : d.AllowedValues;
            return new AgencySetupField(
                Field(key), key, d.Title, d.Description, d.Kind,
                Required: d.Required,
                DefaultValue: key == ConfigurationKeys.AgencyState ? state.Code : d.Default(state),
                allowed,
                key == ConfigurationKeys.TimeZoneId ? UsTimeZones : []);
        }).ToList();

        return new AgencySetupDefaults(
            fields,
            [
                "The state and time zone, and any clock or number format you chose that is not the default. Every other setting follows its recommended default, and the settings page shows it as Default.",
                "The default items of every picklist that is not an official code table.",
                "The default roles and their permissions. Change them on the Roles page.",
            ],
            [
                "The agency's first administrator: add them on the Users page.",
                "Courts (the Court picklist), needed before a citation can be issued.",
                "The licence-state choices (State) and name suffixes (Suffix) picklists.",
                "The official code tables (NCIC and NIBRS), loaded from the Picklists page.",
                "For an agency in Texas, the DPS offense code list, loaded from the Charges screen.",
                "The agency's ORI and report heading, on the settings page.",
                "Its units, shifts and assignments, if it organises access by unit (the OrganizationScope setting; agency-wide by default).",
            ]);
    }

    /// <summary>The request field name, camel-cased as the API writes it.</summary>
    private static string Field(string key)
    {
        var field = AgencyDefaults.FieldOf(key);
        return char.ToLowerInvariant(field[0]) + field[1..];
    }
}

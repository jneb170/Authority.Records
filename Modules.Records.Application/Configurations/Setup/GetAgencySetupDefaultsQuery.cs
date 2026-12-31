using MediatR;
using Modules.Records.Application.Picklists;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// What setting up an agency asks for, with each value's default and allowed values from the settings catalog (roadmap
/// 1.26), what the new agency has from its region from the first day (roadmap 3.11, D17), and what setup applies and leaves to
/// the agency. The state defaults to the jurisdiction's.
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

/// <summary>A value the new agency has from its region, without setup storing anything.</summary>
/// <param name="Value">As a person reads it: a choice by its label.</param>
/// <param name="Lock">Whether the region locked it, and what that leaves the agency: nothing to choose, or a stricter value.</param>
/// <param name="RegionOnly">The whole region has one value, which no agency may hold its own of.</param>
public sealed record AgencySetupRegionValue(string Key, string Title, string Value, RegionLock Lock, bool RegionOnly);

/// <summary>A default role as setup offers it (roadmap 1.3R PR 9), to rename or to start without.</summary>
/// <param name="Role">Its key.</param>
/// <param name="Name">The code's name for it, which it keeps unless the agency gives it another.</param>
/// <param name="Description">What it is for, in plain words.</param>
/// <param name="NotRetired">Why the new agency cannot start with it retired, for the state setup starts on and the person asking; null when it can.</param>
public sealed record AgencySetupRole(string Role, string Name, string Description, string? NotRetired);

/// <param name="FromRegion">
/// The region's values a new agency starts with, judged for the state setup starts on; empty where the region sets none.
/// </param>
/// <param name="Applies">What setup writes, in plain words.</param>
/// <param name="StillToAdd">What has no sensible default, which the new agency adds itself.</param>
/// <param name="AdministratorStillToAdd">
/// The line of <paramref name="StillToAdd"/> about the first administrator, which no longer holds once setup made their account
/// (roadmap 1.5 PR 9).
/// </param>
/// <param name="AdministratorRoles">The roles the first administrator can be given; <see cref="Abstractions.RoleNames.Admin"/>, the first, always is.
/// One the setup retires is not.</param>
/// <param name="Roles">The default roles, in the order the Roles page lists them (roadmap 1.3R PR 9).</param>
/// <param name="DefaultUnits">The units a new agency can start from: those the Units page adds to an agency that has none.</param>
/// <param name="UnitsStillToAdd">The line of <paramref name="StillToAdd"/> about units, which no longer holds once setup created some.</param>
public sealed record AgencySetupDefaults(
    IReadOnlyList<AgencySetupField> Fields,
    IReadOnlyList<AgencySetupRegionValue> FromRegion,
    IReadOnlyList<string> Applies,
    IReadOnlyList<string> StillToAdd,
    string AdministratorStillToAdd,
    IReadOnlyList<UserRoleOptionDto> AdministratorRoles,
    IReadOnlyList<AgencySetupRole> Roles,
    IReadOnlyList<SetupUnit> DefaultUnits,
    string UnitsStillToAdd);

public sealed class GetAgencySetupDefaultsHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IAgencyDirectory agencies, IUserAgencyRoles userRoles)
    : IRequestHandler<GetAgencySetupDefaultsQuery, AgencySetupDefaults>
{
    private const string FirstAdministrator = "The agency's first administrator: add them on the Users page.";

    private const string Units =
        "Its units, on the Units page, if it organises access by unit (the OrganizationScope setting; agency-wide by default).";

    /// <summary>The zones of the states and territories, offered first; any IANA zone is accepted.</summary>
    internal static readonly IReadOnlyList<string> UsTimeZones =
    [
        "America/New_York", "America/Chicago", "America/Denver", "America/Phoenix", "America/Los_Angeles",
        "America/Anchorage", "Pacific/Honolulu", "America/Puerto_Rico", "Pacific/Guam", "Pacific/Pago_Pago",
    ];

    public async Task<AgencySetupDefaults> Handle(GetAgencySetupDefaultsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var jurisdictionState = UsStates.Normalize(await agencies.GetJurisdictionStateAsync(jurisdictionId, cancellationToken));
        var state = StateProfile.FromConfigValue(jurisdictionState ?? ConfigurationKeys.DefaultAgencyState);
        // The picklists the region publishes, whose items a new agency starts with (D31).
        var published = await db.JurisdictionPicklists.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId)
            .Select(l => l.PicklistType)
            .OrderBy(type => type)
            .ToListAsync(cancellationToken);

        var settings = await AgencySettings.ReadForNewAsync(db, jurisdictionId, state, cancellationToken);
        var start = settings.LayersByState();
        var mine = userRoles.RolesOf(Guid.Empty, tenantProvider.GetUserId());

        var fields = AgencySetupChoices.Keys.Select(key =>
        {
            var d = SettingsCatalog.Get(key);
            var allowed = key == ConfigurationKeys.AgencyState
                ? UsStates.All.Select(s => new SettingChoice(s.Code, s.Name)).ToList()
                : d.AllowedValues;
            return new AgencySetupField(
                Field(key), key, d.Title, d.Description, d.Kind,
                Required: d.Required,
                DefaultValue: key == ConfigurationKeys.AgencyState ? state.Code : start.Inherited(d).Value,
                allowed,
                key == ConfigurationKeys.TimeZoneId ? UsTimeZones : []);
        }).ToList();

        var fromRegion = SettingsCatalog.All.Where(SettingLayerRules.HeldByRegion)
            .Select(d => (Setting: d, InUse: start.InUse(d)))
            .Where(x => x.InUse is { Source: SettingSource.Region, Value: not null })
            .Select(x => new AgencySetupRegionValue(
                x.Setting.Key, x.Setting.Title,
                x.Setting.AllowedValues.FirstOrDefault(c => c.Code == x.InUse.Value)?.Label ?? x.InUse.Value!,
                start.LockOn(x.Setting), RegionOnly: !SettingLayerRules.HeldByAgency(x.Setting)))
            .ToList();

        return new AgencySetupDefaults(
            fields,
            fromRegion,
            [
                "The state and time zone, and any clock or number format you chose that the agency would not have anyway. Every other setting follows the region's value, or its recommended default where the region has none, and the settings page says which.",
                published.Count == 0
                    ? "The default items of every picklist that is not an official code table."
                    : $"The region's own items for {string.Join(", ", published.Select(PicklistAdminMetadata.GetDisplayName))}, and the default items of every other picklist that is not an official code table.",
                "The default roles and their permissions, with any name you gave one and without those you retired. Change them on the Roles page.",
            ],
            [
                FirstAdministrator,
                .. published.Contains(PicklistTypes.Court) ? (string[])[] : ["Courts (the Court picklist), needed before a citation can be issued."],
                "The licence-state choices (State) and name suffixes (Suffix) picklists.",
                "The official code tables (NCIC and NIBRS), loaded from the Picklists page.",
                "For an agency in Texas, the DPS offense code list, loaded from the Charges screen.",
                "Its own shorthand for charges and the charges to list first, on the Charges screen, if it wants any: the charge pickers put the charges it uses most first by themselves.",
                "The agency's ORI and report heading, on the settings page.",
                Units,
                "Its shifts, and who works in which unit and on which shift, on the Shifts and Personnel pages.",
                "Another agency's settings, if it starts from those: import that agency's file on the settings page. The preview points out a value that is another state's default, and one the region has locked.",
            ],
            FirstAdministrator,
            RoleNames.Agency.OrderBy(role => role != RoleNames.Admin).Select(role => new UserRoleOptionDto(role, RoleNames.DisplayName(role))).ToList(),
            RoleNames.Agency.Select(role => new AgencySetupRole(
                role, RoleNames.DisplayName(role), PermissionCatalog.DescribeRole(role), AgencySetupStructure.NotRetired(role, settings, mine))).ToList(),
            AgencySetupStructure.DefaultUnits,
            Units);
    }

    /// <summary>The request field name, camel-cased as the API writes it.</summary>
    private static string Field(string key)
    {
        var field = AgencyDefaults.FieldOf(key);
        return char.ToLowerInvariant(field[0]) + field[1..];
    }
}

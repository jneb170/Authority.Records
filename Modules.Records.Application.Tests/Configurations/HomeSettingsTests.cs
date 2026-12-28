using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The home page's settings (Documents/specs/web-home.md, "The page by the person's job"). The server only stores them: the
/// web app reads a person's values and arranges the page (<c>web/src/features/home/layout.ts</c>), so these hold what that
/// file relies on, and that a role's value reaches the person as any other role setting does.
/// </summary>
public class HomeSettingsTests
{
    private static readonly string[] WorkKeys =
    [
        ConfigurationKeys.HomeReviewWork, ConfigurationKeys.HomeCaseQueues, ConfigurationKeys.HomeRecordsWork,
    ];

    public static TheoryData<string, string[]> Settings() => new()
    {
        { ConfigurationKeys.HomeReviewWork, [.. HomeWork.All] },
        { ConfigurationKeys.HomeCaseQueues, [.. HomeWork.All] },
        { ConfigurationKeys.HomeRecordsWork, [.. HomeWork.All] },
        { ConfigurationKeys.HomeNewButtons, [.. HomeNewButtonPlaces.All] },
        { ConfigurationKeys.HomeNumbers, [.. HomeNumberSizes.All] },
    };

    [Theory]
    [MemberData(nameof(Settings))]
    public void Each_is_a_choice_that_starts_on_automatic_and_arranges_the_page_only(string key, string[] values)
    {
        var setting = SettingsCatalog.Get(key);

        Assert.Equal(SettingKind.Choice, setting.Kind);
        Assert.Equal(SettingPurpose.Experience, setting.Purpose);
        Assert.Equal(values, setting.AllowedValues.Select(v => v.Code));
        Assert.Equal("Automatic", setting.Default(StateProfile.Texas));
        // No value names a screen, so none is passed over for somebody by what they may open: the page asks each card's own
        // permission, and a setting here never stands in for one.
        Assert.Empty(setting.OpenedBy);
        Assert.Null(setting.Validate("Hidden"));
        Assert.NotNull(setting.Validate("Everything"));
    }

    /// <summary>
    /// Beside a role the agency made, a standard role accounts for the kinds of work its default permissions act in
    /// (<c>layout.ts</c>: <c>standardRoles</c>, and <c>actsButLeavesOut</c> for what its page leaves out). A default role
    /// given or refused one of these permissions changes one of those two tables with this one.
    /// </summary>
    [Fact]
    public void The_standard_roles_act_in_the_kinds_of_work_the_page_accounts_for()
    {
        var acts = RoleNames.All.Select(role => (role, areas: string.Join(",", Areas(RolePermissions.For(role)))))
            .Where(r => r.areas.Length > 0)
            .OrderBy(r => r.role, StringComparer.Ordinal);

        Assert.Equal(
            [
                (RoleNames.Admin, "review,cases"), (RoleNames.InvestigationsSupervisor, "cases"), (RoleNames.Records, "records"),
                (RoleNames.RecordsSupervisor, "records"), (RoleNames.Supervisor, "review"),
            ],
            acts);

        // `actsIn` in layout.ts.
        static IEnumerable<string> Areas(IReadOnlySet<string> held)
        {
            if (held.Overlaps([Permissions.IncidentApprove, Permissions.ArrestApprove, Permissions.FieldContactReview]))
                yield return "review";
            if (held.Contains(Permissions.CaseSupervise))
                yield return "cases";
            if (held.Overlaps([Permissions.NibrsSubmit, Permissions.ReleasePrepare, Permissions.IncidentRecordsCheck]))
                yield return "records";
        }
    }

    [Fact]
    public void The_three_kinds_of_work_take_the_same_values()
    {
        foreach (var key in WorkKeys)
            Assert.Equal(HomeWork.All, SettingsCatalog.Get(key).AllowedValues.Select(v => v.Code));
    }

    [Fact]
    public void A_persons_own_value_comes_before_their_roles_and_the_roles_before_the_agencys()
    {
        const string key = ConfigurationKeys.HomeRecordsWork;
        var agency = AgencySettings.From([new StoredSetting(key, HomeWork.Hidden, null)]);
        RoleSetting[] role = [new(key, HomeWork.Shown, Locked: false)];

        Assert.Equal((HomeWork.Automatic, SettingSource.Default), InUse(MySettings.Over(AgencySettings.From([]))));
        Assert.Equal((HomeWork.Hidden, SettingSource.Agency), InUse(MySettings.Over(agency)));
        Assert.Equal((HomeWork.Shown, SettingSource.Role), InUse(MySettings.Over(agency, new Dictionary<string, string>(), role)));
        Assert.Equal(
            (HomeWork.Automatic, SettingSource.User),
            InUse(MySettings.Over(agency, new Dictionary<string, string> { [key] = HomeWork.Automatic }, role)));

        static (string?, SettingSource) InUse(MySettings settings) => (settings.InUse(key).Value, settings.InUse(key).Source);
    }
}

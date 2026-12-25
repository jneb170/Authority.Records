using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Reports;

/// <summary>
/// The report settings (roadmap 1.21, "Configuration and defaults"): the defaults, the state's fiscal year, the
/// additions-only sensitive offenses, and the two-person rule over public outputs that the administrator alone cannot lift.
/// Each key's reader against stored values is in <c>SettingsCatalogTests</c>.
/// </summary>
public sealed class ReportSettingsTests
{
    private static readonly string[] Keys =
    [
        ConfigurationKeys.ReportWeekStartsOn, ConfigurationKeys.ReportFiscalYearStartMonth, ConfigurationKeys.ReportPeriodAnchorDate,
        ConfigurationKeys.PublicMinimumCellCount, ConfigurationKeys.PublicLocationPrecision, ConfigurationKeys.PublicSensitiveOffensesExtra,
        ConfigurationKeys.BlotterTimePrecision, ConfigurationKeys.PublicOutputIssueSeparation, ConfigurationKeys.BlotterMarking,
        ConfigurationKeys.PublicOutputPreparerRoles, ConfigurationKeys.PublicStatisticsRestrictedRecords, ConfigurationKeys.BlotterNeutralChargeLabel,
        ConfigurationKeys.BlotterChargeWording, ConfigurationKeys.PublicAreaLayer,
    ];

    /// <summary>The settings that decide what leaves the agency or who prepares and issues it: changed only with reports.public too.</summary>
    private static readonly string[] PublicOutputRules =
        [ConfigurationKeys.PublicOutputIssueSeparation, ConfigurationKeys.PublicOutputPreparerRoles, ConfigurationKeys.PublicStatisticsRestrictedRecords];

    [Fact]
    public void The_fourteen_settings_make_up_the_Reports_area()
        => Assert.Equal(Keys.Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(d => d.Area == SettingAreas.Reports).Select(d => d.Key).Order(StringComparer.Ordinal));

    [Fact]
    public async Task An_agency_that_set_nothing_gets_the_recommended_defaults()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();

        var settings = await ReportSettings.ReadAsync(db, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(DayOfWeek.Sunday, settings.WeekStartsOn);
        Assert.Equal(10, settings.FiscalYearStartMonth);
        Assert.Equal(new DateOnly(2026, 1, 4), settings.PeriodAnchorDate);
        Assert.Equal(DayOfWeek.Sunday, settings.PeriodAnchorDate.DayOfWeek);
        Assert.Equal(5, settings.PublicMinimumCellCount);
        Assert.Equal(ReportSettingValues.HundredBlock, settings.PublicLocationPrecision);
        Assert.Equal(ReportSettingValues.ZipArea, settings.PublicAreaLayer);
        // The owner's ruling of 6 December: pornography (370) is sensitive by default, so its rows print no place.
        Assert.Equal(["370"], settings.PublicSensitiveOffensesExtra);
        Assert.Contains("370", settings.SensitiveOffenses);
        Assert.Equal(ReportSettingValues.ToTheHour, settings.BlotterTimePrecision);
        Assert.True(settings.RequiresAnotherIssuer);
        Assert.Equal("Preliminary information from reports received. It may change as cases are investigated.", settings.BlotterMarking);
        // The owner's rulings on questions 2 and 6: Command prepares, and public statistics count what NIBRS counts.
        Assert.Equal([RoleNames.Command], settings.PreparerRoles);
        Assert.True(settings.PublicStatisticsCountRestricted);
        // The owner's ruling of 4 December: the blotter's neutral charge label.
        Assert.Equal("Charge not described", settings.BlotterNeutralChargeLabel);
        // The owner's ruling of 6 December: other charges are named by their NIBRS offense.
        Assert.Equal(ReportSettingValues.NibrsOffenseName, settings.BlotterChargeWording);
    }

    // --- Who prepares outputs for the public (the owner's ruling on question 2) -------------------------------------

    [Fact]
    public async Task An_agency_can_name_other_preparer_roles_or_none()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.PublicOutputPreparerRoles,
            SettingsCatalog.Get(ConfigurationKeys.PublicOutputPreparerRoles).Canonical("records, command")));
        var noneAgency = Guid.NewGuid();
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), noneAgency, ConfigurationKeys.PublicOutputPreparerRoles, "None"));
        await db.SaveChangesAsync();

        Assert.Equal([RoleNames.Command, RoleNames.Records], (await ReportSettings.ReadAsync(db, agencyId, CancellationToken.None)).PreparerRoles);
        Assert.Empty((await ReportSettings.ReadAsync(db, noneAgency, CancellationToken.None)).PreparerRoles);
    }

    [Fact]
    public void A_named_role_must_hold_the_restricted_permissions_and_reports_public()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.PublicOutputPreparerRoles);
        var context = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new DefaultAgencyRoles());

        Assert.Null(definition.Validate("Command", context));
        // Records holds neither restricted.sensitive nor reports.public by default, so naming it is refused until it does.
        var refusal = definition.Validate("Command,Records", context);
        Assert.NotNull(refusal);
        Assert.Contains("Records clerk does not hold", refusal);
        Assert.Contains(Permissions.RestrictedSensitive, refusal);
        Assert.DoesNotContain("Command staff does not hold", refusal);
        Assert.Null(definition.Validate("None", context));
        Assert.NotNull(definition.Validate("Command,Janitor"));
    }

    [Fact]
    public void A_named_role_must_hold_the_restricted_permissions_agency_wide()
    {
        // Roadmap 1.3, PR 5 (second part): preparing needs restricted.juvenile and restricted.sensitive at agency scope, so a
        // role holding one for some units only is refused as a preparer, saying so.
        var definition = SettingsCatalog.Get(ConfigurationKeys.PublicOutputPreparerRoles);
        var context = new SettingContext(StateProfile.Texas, Guid.NewGuid(), new CommandSensitiveAtUnit());

        var refusal = definition.Validate("Command", context);

        Assert.NotNull(refusal);
        Assert.Contains($"Command staff does not hold {Permissions.RestrictedSensitive} at agency scope", refusal);
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, refusal);
    }

    /// <summary>The default roles, but Command holds <c>restricted.sensitive</c> at unit scope.</summary>
    private sealed class CommandSensitiveAtUnit : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role)
            => RolePermissions.For(role).ToDictionary(p => p,
                p => role == RoleNames.Command && p == Permissions.RestrictedSensitive ? PermissionScope.Unit : PermissionScope.Agency);

        public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
            => RolePermissions.IsGranted(permission, isInRole);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
            => RolePermissions.IsGranted(permission, isInRole);

        public void Invalidate(Guid agencyId) { }
    }

    // --- Sealed and restricted records in public statistics (the owner's ruling on question 6) ------------------------

    [Theory]
    [InlineData(null, true)]
    [InlineData("Count", true)]
    [InlineData("LeaveOut", false)]
    public async Task Public_statistics_count_restricted_records_unless_the_agency_leaves_them_out(string? stored, bool counts)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        if (stored is not null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.PublicStatisticsRestrictedRecords, stored));
        await db.SaveChangesAsync();

        Assert.Equal(counts, (await ReportSettings.ReadAsync(db, agencyId, CancellationToken.None)).PublicStatisticsCountRestricted);
    }

    [Theory]
    [InlineData("TX", 10)]
    [InlineData("CO", 1)]
    [InlineData("NY", 1)]
    public async Task The_fiscal_year_starts_in_October_in_Texas_and_January_elsewhere_by_default(string state, int month)
    {
        Assert.Equal(month.ToString(), SettingsCatalog.Get(ConfigurationKeys.ReportFiscalYearStartMonth).Default(new StateProfile(state)));

        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AgencyState, state));
        await db.SaveChangesAsync();

        Assert.Equal(month, (await ReportSettings.ReadAsync(db, agencyId, CancellationToken.None)).FiscalYearStartMonth);
    }

    [Fact]
    public void The_fiscal_year_is_offered_by_month_name()
    {
        var choices = SettingsCatalog.Get(ConfigurationKeys.ReportFiscalYearStartMonth).AllowedValues;
        Assert.Equal(("1", "January"), (choices[0].Code, choices[0].Label));
        Assert.Equal(("10", "October"), (choices[9].Code, choices[9].Label));
    }

    // --- Sensitive offenses: additions only (D39(b)) ---------------------------------------------------------------

    [Fact]
    public void Only_codes_not_already_sensitive_are_offered_and_each_is_a_local_Group_A_offense()
    {
        var offered = SettingsCatalog.Get(ConfigurationKeys.PublicSensitiveOffensesExtra).AllowedValues.Select(c => c.Code).ToList();

        Assert.DoesNotContain(offered, ReportSettingValues.FixedSensitiveOffenses.Contains);
        Assert.Equal(NibrsOffenseFields.IncidentOffenses.Select(o => o.Code).Except(ReportSettingValues.FixedSensitiveOffenses), offered);
        Assert.All(ReportSettingValues.FixedSensitiveOffenses, code => Assert.Contains(NibrsOffenseFields.IncidentOffenses, o => o.Code == code));
    }

    [Theory]
    [InlineData("11A")]
    [InlineData("13B,64A")]
    [InlineData("90Z")]
    [InlineData("13B, Rape")]
    public void A_fixed_or_unknown_code_is_refused(string value)
    {
        var refusal = SettingsCatalog.Get(ConfigurationKeys.PublicSensitiveOffensesExtra).Validate(value);
        Assert.NotNull(refusal);
        Assert.Contains("always treated as sensitive", refusal);
    }

    [Fact]
    public void The_agencys_additions_join_the_fixed_codes_and_never_replace_them()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.PublicSensitiveOffensesExtra);
        Assert.Equal("09A,13B", definition.Canonical(" 13b,09A, 13B "));

        var settings = new ReportSettings(StateProfile.Texas, DayOfWeek.Sunday, 10, new DateOnly(2026, 1, 4), 5,
            ReportSettingValues.HundredBlock, ReportSettingValues.ExtraSensitiveOffenses("13B"), ReportSettingValues.ToTheHour,
            ReportSettingValues.AnotherUser, "");
        Assert.Equal(ReportSettingValues.FixedSensitiveOffenses.Append("13B").Order(StringComparer.Ordinal),
            settings.SensitiveOffenses.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_stored_code_no_longer_accepted_is_left_out_and_the_others_kept()
    {
        // The setting may only make public outputs stricter: one stale code (made always sensitive by a later version,
        // or no longer listed) must not drop the others the agency added.
        var definition = SettingsCatalog.Get(ConfigurationKeys.PublicSensitiveOffensesExtra);
        Assert.NotNull(definition.Validate("13B,11A,90Z"));
        Assert.Equal("13B", definition.Resolve("13B,11A,90Z", StateProfile.Texas));
        Assert.Equal(["13B"], ReportSettingValues.ExtraSensitiveOffenses("13B,11A,90Z"));
        Assert.Equal(ReportSettingValues.None, definition.Resolve("90Z", StateProfile.Texas));
    }

    [Theory]
    [InlineData("4", false)]
    [InlineData("5", true)]
    [InlineData("20", true)]
    [InlineData("21", false)]
    public void Public_statistics_never_print_a_count_below_five(string value, bool accepted)
        => Assert.Equal(accepted, SettingsCatalog.Get(ConfigurationKeys.PublicMinimumCellCount).Validate(value) is null);

    [Theory]
    [InlineData("2026-01-04", true)]
    [InlineData("2025-12-28", true)]
    [InlineData("04/01/2026", false)]
    [InlineData("2026-02-30", false)]
    [InlineData("1999-12-26", false)]
    public void The_28_day_anchor_is_a_date(string value, bool accepted)
        => Assert.Equal(accepted, SettingsCatalog.Get(ConfigurationKeys.ReportPeriodAnchorDate).Validate(value) is null);

    // --- Who may lift the two-person rule (D40) ---------------------------------------------------------------------

    [Fact]
    public void Only_the_public_output_rules_need_more_than_admin_config()
    {
        Assert.All(PublicOutputRules, k => Assert.Equal(Permissions.ReportsPublic, SettingsCatalog.Get(k).Permission));
        Assert.All(Keys.Except(PublicOutputRules), k => Assert.Equal(Permissions.AdminConfig, SettingsCatalog.Get(k).Permission));
    }

    [Theory]
    [InlineData(ConfigurationKeys.PublicOutputPreparerRoles, "None")]
    [InlineData(ConfigurationKeys.PublicStatisticsRestrictedRecords, "LeaveOut")]
    public async Task The_administrator_alone_cannot_change_who_prepares_or_what_public_statistics_count(string key, string value)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var tenant = new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var command = new SetAgencyConfigurationCommand(key, value);

        var admin = new Holding([.. RolePermissions.For(RoleNames.Admin)]);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles(), admin).Handle(command, CancellationToken.None));
        Assert.Contains(Permissions.ReportsPublic, refused.Message);

        await new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles(), new Holding(Permissions.AdminConfig, Permissions.ReportsPublic))
            .Handle(command, CancellationToken.None);
        Assert.Equal(value, await db.AgencyConfigurations.Where(c => c.Key == key).Select(c => c.Value).SingleAsync());
    }

    [Fact]
    public async Task The_administrator_alone_cannot_let_a_preparer_issue_and_neither_can_a_preparer_alone()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var tenant = new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid());
        var command = new SetAgencyConfigurationCommand(ConfigurationKeys.PublicOutputIssueSeparation, ReportSettingValues.PreparerMayIssue);

        // The Admin role does not hold reports.public (restricted access), so it cannot lift the rule.
        var admin = new Holding([.. RolePermissions.For(RoleNames.Admin)]);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles(), admin).Handle(command, CancellationToken.None));
        Assert.Contains(Permissions.ReportsPublic, refused.Message);

        // Command prepares and issues, but does not hold admin.config: the set command's own guard keeps it out.
        Assert.DoesNotContain(Permissions.AdminConfig, RolePermissions.For(RoleNames.Command));
        Assert.Equal(Permissions.AdminConfig, SetCommandPermission());

        Assert.True((await ReportSettings.ReadAsync(db, agencyId, CancellationToken.None)).RequiresAnotherIssuer);

        // Someone who holds both lifts it.
        await new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles(), new Holding(Permissions.AdminConfig, Permissions.ReportsPublic))
            .Handle(command, CancellationToken.None);
        Assert.False((await ReportSettings.ReadAsync(db, agencyId, CancellationToken.None)).RequiresAnotherIssuer);
    }

    [Fact]
    public async Task The_settings_page_offers_the_rule_only_to_someone_who_holds_both()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var tenant = new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        async Task<AgencySettingDto> Seen(ICurrentUserContext user) =>
            (await new GetAgencySettingsHandler(db, tenant, new DefaultAgencyRoles(), user).Handle(new GetAgencySettingsQuery(), CancellationToken.None))
                .Areas.Single(a => a.Name == SettingAreas.Reports).Settings.Single(s => s.Key == ConfigurationKeys.PublicOutputIssueSeparation);

        Assert.False((await Seen(new Holding([.. RolePermissions.For(RoleNames.Admin)]))).CanChange);
        Assert.False((await Seen(new Holding([.. RolePermissions.For(RoleNames.Command)]))).CanChange);
        Assert.True((await Seen(new Holding(Permissions.AdminConfig, Permissions.ReportsPublic))).CanChange);
    }

    /// <summary>The permission the set command itself requires, read from its attribute.</summary>
    private static string? SetCommandPermission() =>
        Modules.Records.Application.Tests.Authorization.CommandAuthorizationCoverageTests.PermissionOf(typeof(SetAgencyConfigurationCommand));

    private sealed class Holding(params string[] permissions) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => permissions.Contains(permission);
        public bool IsDemoUser => false;
    }
}

using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// The NIBRS submission's permission and settings (roadmap 1.15, PR 3; <c>Documents/specs/1.15-nibrs-submission.md</c>, D8,
/// D23 and "Settings"): <c>nibrs.submit</c> is restricted access, held agency-wide only, by the records roles alone; the three
/// settings are declared in the catalog's "NIBRS submission" area with their defaults and ranges; and cargo theft can no
/// longer be switched off once a sent file reported it.
/// </summary>
public sealed class NibrsSubmissionSettingsAndPermissionTests
{
    [Fact]
    public void Nibrs_submit_is_restricted_access_and_held_by_the_records_roles_only()
    {
        Assert.Contains(Permissions.NibrsSubmit, Permissions.Agency);
        Assert.Contains(Permissions.NibrsSubmit, RolePermissions.RestrictedAccess);
        // The owner's decision 1 of 6 December 2026: the Records role; the records supervisor holds the clerk's whole work
        // (1.3 PR 6), so it holds it too. Not the administrator, who holds no restricted access by default.
        Assert.Equal([RoleNames.Records, RoleNames.RecordsSupervisor], RolePermissions.RolesWith(Permissions.NibrsSubmit));
        Assert.DoesNotContain(Permissions.NibrsSubmit, RolePermissions.For(RoleNames.Admin));
        Assert.DoesNotContain(Permissions.NibrsSubmit, RolePermissions.For(RoleNames.Supervisor));
        Assert.Equal(PermissionScope.Agency, RolePermissions.ScopeFor(RoleNames.Records, Permissions.NibrsSubmit));
        // A legacy Records role gets it through its current default, as every later permission does (D26).
        Assert.DoesNotContain(Permissions.NibrsSubmit, RolePermissions.Legacy(RoleNames.Records));
        Assert.Equal("records", ModuleCatalog.ForPermission(Permissions.NibrsSubmit)?.Key);
    }

    [Fact]
    public void Nibrs_submit_is_held_agency_wide_only_because_it_acts_on_the_whole_submission()
    {
        Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(Permissions.NibrsSubmit));
        foreach (var narrower in new[] { PermissionScope.Own, PermissionScope.Assigned, PermissionScope.Unit, PermissionScope.Division })
        {
            var refusal = PermissionScopes.Refusal(Permissions.NibrsSubmit, narrower);
            Assert.NotNull(refusal);
            Assert.Contains("whole monthly submission", refusal);
        }
        Assert.Null(PermissionScopes.Refusal(Permissions.NibrsSubmit, PermissionScope.Agency));
    }

    [Fact]
    public void The_three_settings_are_in_the_nibrs_submission_area_with_their_defaults()
    {
        Assert.Contains(SettingAreas.NibrsSubmission, SettingAreas.All);
        var keys = SettingsCatalog.All.Where(d => d.Area == SettingAreas.NibrsSubmission).Select(d => d.Key).ToList();
        Assert.Equal([ConfigurationKeys.NibrsSubmissionStartMonth, ConfigurationKeys.NibrsHoldReportsWithErrors, ConfigurationKeys.NibrsSubmissionDueDay], keys);

        Assert.Null(SettingsCatalog.Get(ConfigurationKeys.NibrsSubmissionStartMonth).Default(StateProfile.Texas));
        Assert.Equal(NibrsSettings.Yes, SettingsCatalog.Get(ConfigurationKeys.NibrsHoldReportsWithErrors).Default(StateProfile.Texas));
        Assert.Equal("15", SettingsCatalog.Get(ConfigurationKeys.NibrsSubmissionDueDay).Default(new StateProfile("OK")));
        Assert.All(keys, k => Assert.Equal(Permissions.AdminConfig, SettingsCatalog.Get(k).Permission));
        // The start month is the agency's own history: never exported, never imported.
        Assert.True(SettingsCatalog.Get(ConfigurationKeys.NibrsSubmissionStartMonth).IdentifiesAgency);
    }

    [Theory]
    [InlineData("2026-01", true)]
    [InlineData(" 1991-01 ", true)]
    [InlineData("1990-12", false)]
    [InlineData("2026-1", false)]
    [InlineData("2026-00", false)]
    [InlineData("26-01", false)]
    [InlineData("2999-01", false)]
    [InlineData("", false)]
    public void The_start_month_is_a_month_from_1991_up_to_the_current_month(string value, bool accepted)
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.NibrsSubmissionStartMonth);
        Assert.Equal(accepted, definition.Validate(value) is null);
    }

    [Fact]
    public void The_current_month_is_accepted_as_the_start_month()
    {
        var thisMonth = NibrsSettings.StartMonth(DateOnly.FromDateTime(DateTime.UtcNow));
        Assert.Null(SettingsCatalog.Get(ConfigurationKeys.NibrsSubmissionStartMonth).Validate(thisMonth));
    }

    [Theory]
    [InlineData(ConfigurationKeys.NibrsHoldReportsWithErrors, "No", true)]
    [InlineData(ConfigurationKeys.NibrsHoldReportsWithErrors, "yes", true)]
    [InlineData(ConfigurationKeys.NibrsHoldReportsWithErrors, "Sometimes", false)]
    [InlineData(ConfigurationKeys.NibrsSubmissionDueDay, "1", true)]
    [InlineData(ConfigurationKeys.NibrsSubmissionDueDay, "28", true)]
    [InlineData(ConfigurationKeys.NibrsSubmissionDueDay, "0", false)]
    [InlineData(ConfigurationKeys.NibrsSubmissionDueDay, "29", false)]
    public void The_hold_and_the_due_day_take_their_allowed_values(string key, string value, bool accepted) =>
        Assert.Equal(accepted, SettingsCatalog.Get(key).Validate(value) is null);

    [Fact]
    public void Cargo_theft_can_no_longer_be_switched_off_once_a_sent_file_reported_it()
    {
        var definition = SettingsCatalog.Get(ConfigurationKeys.NibrsReportsCargoTheft);
        var roles = new DefaultAgencyRoles();
        var sent = new SettingContext(StateProfile.Texas, Guid.NewGuid(), roles, SentNibrsWithCargoTheft: true);
        var notSent = new SettingContext(StateProfile.Texas, Guid.NewGuid(), roles);

        Assert.Contains("error 178", definition.Validate("no", sent));
        Assert.Null(definition.Validate("No", notSent));
        Assert.Null(definition.Validate("Yes", sent));
    }
}

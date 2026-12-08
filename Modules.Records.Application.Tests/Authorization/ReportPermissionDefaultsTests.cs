using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.21 and 1.28, decision D27 (<c>Documents/specs/1.21-reports.md</c>): the four report permissions, which default
/// roles hold each, which are restricted access, and the switchable module they belong to.
/// </summary>
public sealed class ReportPermissionDefaultsTests
{
    private static readonly string[] ReportPermissions =
        [Permissions.ReportsRun, Permissions.ReportsBuild, Permissions.ReportsOfficer, Permissions.ReportsPublic];

    public static TheoryData<string, string[]> Defaults() => new()
    {
        {
            Permissions.ReportsRun,
            // Every role that reads records (1.3 PR 6 adds four), not Dispatcher or Auditor, which read none.
            [RoleNames.Admin, RoleNames.Command, RoleNames.Supervisor, RoleNames.Officer, RoleNames.Investigator, RoleNames.Records, RoleNames.Analyst,
             RoleNames.InvestigationsSupervisor, RoleNames.RecordsSupervisor, RoleNames.EvidenceTechnician, RoleNames.InternalAffairs]
        },
        {
            Permissions.ReportsBuild,
            [RoleNames.Admin, RoleNames.Command, RoleNames.Supervisor, RoleNames.Records, RoleNames.Analyst, RoleNames.RecordsSupervisor]
        },
        { Permissions.ReportsOfficer, [RoleNames.Command, RoleNames.Supervisor] },
        { Permissions.ReportsPublic, [RoleNames.Command] },
    };

    [Theory]
    [MemberData(nameof(Defaults))]
    public void Each_report_permission_goes_to_the_roles_D27_names(string permission, string[] roles)
        => Assert.Equal(roles.Order(StringComparer.Ordinal), RolePermissions.RolesWith(permission).Order(StringComparer.Ordinal));

    [Fact]
    public void Dispatchers_hold_none_of_them_by_default()
        => Assert.Empty(RolePermissions.For(RoleNames.Dispatcher).Where(p => ReportPermissions.Contains(p)));

    [Fact]
    public void Officer_measures_and_public_outputs_are_restricted_access_and_running_and_building_are_not()
    {
        Assert.Contains(Permissions.ReportsOfficer, RolePermissions.RestrictedAccess);
        Assert.Contains(Permissions.ReportsPublic, RolePermissions.RestrictedAccess);
        Assert.DoesNotContain(Permissions.ReportsRun, RolePermissions.RestrictedAccess);
        Assert.DoesNotContain(Permissions.ReportsBuild, RolePermissions.RestrictedAccess);
    }

    [Fact]
    public void Every_default_holder_of_another_report_permission_also_runs_reports()
    {
        // reports.build, reports.officer and reports.public are checked with reports.run in their handlers (D27), so a
        // default role holding one without reports.run would be given something it can never use.
        foreach (var role in RoleNames.Agency)
        {
            var held = RolePermissions.For(role);
            if (held.Any(p => p is Permissions.ReportsBuild or Permissions.ReportsOfficer or Permissions.ReportsPublic))
                Assert.Contains(Permissions.ReportsRun, held);
        }
    }

    [Fact]
    public void Default_holders_of_public_outputs_hold_both_restricted_record_permissions()
    {
        // The public output handlers require restricted.juvenile and restricted.sensitive as well (D27, D37), and the
        // owner's ruling on open question 2 lets a role prepare them only if it holds both.
        foreach (var role in RolePermissions.RolesWith(Permissions.ReportsPublic))
        {
            Assert.Contains(Permissions.RestrictedJuvenile, RolePermissions.For(role));
            Assert.Contains(Permissions.RestrictedSensitive, RolePermissions.For(role));
        }
    }

    [Fact]
    public void All_four_are_in_the_switchable_reports_module_which_needs_no_other()
    {
        var module = ModuleCatalog.Find(ModuleCatalog.Reports);
        Assert.NotNull(module);
        Assert.True(module.Switchable);
        Assert.Empty(module.DependsOn);
        Assert.All(ReportPermissions, p => Assert.Same(module, ModuleCatalog.ForPermission(p)));
        Assert.All(ReportPermissions, p => Assert.Contains(p, Permissions.Agency));
    }

    [Fact]
    public void Each_is_described_under_Reports_on_the_Roles_page()
        => Assert.All(ReportPermissions, p => Assert.Equal("Reports", Assert.Single(PermissionCatalog.AgencyPermissions, i => i.Permission == p).Area));
}

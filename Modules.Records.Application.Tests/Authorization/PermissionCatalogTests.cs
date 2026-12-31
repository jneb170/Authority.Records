using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>The Roles page describes every permission an agency can give and every role it can tailor (roadmap 1.3).</summary>
public sealed class PermissionCatalogTests
{
    [Fact]
    public void Every_agency_permission_is_described_once_in_catalogue_order()
    {
        Assert.Equal(Permissions.Agency, PermissionCatalog.AgencyPermissions.Select(p => p.Permission));
        Assert.All(PermissionCatalog.AgencyPermissions, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Area));
            Assert.False(string.IsNullOrWhiteSpace(p.Description));
        });
    }

    [Fact]
    public void Every_agency_role_is_described()
    {
        Assert.All(RoleNames.Agency, r => Assert.NotEqual(string.Empty, PermissionCatalog.DescribeRole(r)));
    }

    [Fact]
    public void Super_powers_are_outside_the_agency_and_Super_is_not_an_agency_role()
    {
        Assert.DoesNotContain(RoleNames.Super, RoleNames.Agency);
        Assert.All(Permissions.Agency, p => Assert.False(Permissions.IsJurisdictionLevel(p)));
        Assert.Equal([Permissions.SuperAuditRead, Permissions.SuperAuditManage, Permissions.SuperJurisdictions, Permissions.AgencySetUp, Permissions.JurisdictionSettings],
            Permissions.All.Except(Permissions.Agency));
    }

    [Fact]
    public void Locked_permissions_are_part_of_the_default()
    {
        foreach (var role in RoleNames.Agency)
            Assert.Subset(new HashSet<string>(RolePermissions.For(role)), new HashSet<string>(RolePermissions.LockedFor(role)));
        Assert.Equal(
            // config.read with them: admin.roles needs it, so taking it would take the Roles page away (1.3R).
            [Permissions.AdminRoles, Permissions.AdminUsers, Permissions.ConfigRead],
            RolePermissions.LockedFor(RoleNames.Admin).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_new_default_roles_only_read()
    {
        // Command staff and analysts view agency-wide and change nothing (roadmap 1.3's default roles). Printing and
        // exporting (1.7) change no record: they are reads, logged as outputs. Seeing restricted records (restricted.*)
        // widens what is read and changes nothing either. Reports (1.21) change no record: a run reads, a saved report is a
        // definition that holds no record (D25), and a public output is a disclosure logged as one (D40).
        // Reading what left the agency through its interfaces (roadmap 1G.0, D35) changes no record either, and neither does
        // reading what the agency asked the state and national files, or what they answered and is filed (1G.1, D18).
        static bool ChangesNothing(string p) => p.EndsWith(".read", StringComparison.Ordinal)
            || p.StartsWith("restricted.", StringComparison.Ordinal)
            || p is Permissions.ReportsRun or Permissions.ReportsBuild or Permissions.ReportsOfficer or Permissions.ReportsPublic
            || p is Permissions.RecordsPrint or Permissions.RecordsExport
            || p is Permissions.InterfaceAudit or Permissions.LookupAudit or Permissions.LookupAnswers;
        Assert.All(RolePermissions.For(RoleNames.Analyst), p => Assert.True(ChangesNothing(p), p));
        // Command oversees the property room (roadmap 1.11, D23): placing holds, approving a disposition and auditing a
        // location are its acts on evidence, and it changes no record of its own.
        static bool EvidenceOversight(string p) => p is Permissions.EvidenceHold or Permissions.EvidenceApproveDisposition or Permissions.EvidenceAudit;
        // And it may keep a record from being destroyed (roadmap 1.20R, D11): a hold changes nothing of the record.
        Assert.All(RolePermissions.For(RoleNames.Command), p => Assert.True(ChangesNothing(p) || EvidenceOversight(p) || p == Permissions.RetentionHold, p));
        Assert.DoesNotContain(Permissions.EvidenceCustody, RolePermissions.For(RoleNames.Command));
        Assert.Contains(Permissions.AuditRead, RolePermissions.For(RoleNames.Command));
        Assert.DoesNotContain(Permissions.AuditRead, RolePermissions.For(RoleNames.Analyst));
    }

    [Fact]
    public void Only_the_agency_administrator_manages_the_audit_log_by_default()
    {
        // Roadmap 1.4, D20 (CJIS AU-9(4)): Command reads the log but does not manage it, so a member of Command whose use of
        // the system is looked into cannot see who looks, nor change how long the trail is kept.
        Assert.Equal([RoleNames.Admin], RolePermissions.RolesWith(Permissions.AuditManage));
        Assert.Equal([RoleNames.Super], RolePermissions.RolesWith(Permissions.SuperAuditManage));
        Assert.True(Permissions.IsJurisdictionLevel(Permissions.SuperAuditManage));
        Assert.Contains(Permissions.AuditManage, Permissions.Agency);
        Assert.Equal(ModuleCatalog.Audit, ModuleCatalog.ForPermission(Permissions.AuditManage)?.Key);
    }
}

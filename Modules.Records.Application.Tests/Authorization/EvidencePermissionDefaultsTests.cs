using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.11 PR 2 (<c>Documents/specs/1.11-evidence-custody.md</c>, D23 and "Permissions, scopes and visibility"): the seven
/// evidence permissions, the roles that hold them by default and at what scope, the three kept apart from administration, the
/// module, and the evidence settings (D27).
/// </summary>
public sealed class EvidencePermissionDefaultsTests
{
    private static readonly string[] Evidence =
    [
        Permissions.EvidenceRead, Permissions.EvidenceIntake, Permissions.EvidenceCustody, Permissions.EvidenceApproveDisposition,
        Permissions.EvidenceHold, Permissions.EvidenceAudit, Permissions.EvidenceManage,
    ];

    [Fact]
    public void The_seven_permissions_are_in_the_catalogue_and_the_switchable_evidence_module()
    {
        Assert.All(Evidence, p =>
        {
            Assert.Contains(p, Permissions.Agency);
            Assert.Equal("Property and evidence", Assert.Single(PermissionCatalog.AgencyPermissions, i => i.Permission == p).Area);
            Assert.Equal(ModuleCatalog.Evidence, ModuleCatalog.ForPermission(p)?.Key);
        });
        Assert.Equal(Evidence.Order(StringComparer.Ordinal),
            Permissions.All.Where(p => p.StartsWith("evidence.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        var module = ModuleCatalog.Find(ModuleCatalog.Evidence)!;
        Assert.True(module.Switchable);
        Assert.Empty(module.DependsOn);
        Assert.Equal("Property and evidence", module.Name);
    }

    [Fact]
    public void Custody_approval_and_holds_are_restricted_access_and_every_evidence_act_needs_evidence_read()
    {
        Assert.Equal(
            new[] { Permissions.EvidenceApproveDisposition, Permissions.EvidenceCustody, Permissions.EvidenceHold },
            Evidence.Where(RolePermissions.RestrictedAccess.Contains).Order(StringComparer.Ordinal));
        Assert.All(Evidence.Where(p => p != Permissions.EvidenceRead),
            p => Assert.Equal([Permissions.EvidenceRead], PermissionCatalog.Requires(p)));
        Assert.Empty(PermissionCatalog.Requires(Permissions.EvidenceRead));
    }

    [Fact]
    public void Only_evidence_read_takes_a_narrower_scope()
    {
        Assert.Equal(PermissionScopes.All, PermissionScopes.AllowedFor(Permissions.EvidenceRead));
        Assert.Contains(Permissions.EvidenceRead, PermissionScopes.AppliedByVisibility);
        Assert.All(Evidence.Where(p => p != Permissions.EvidenceRead),
            p => Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(p)));
    }

    public static TheoryData<string, string[]> Defaults() => new()
    {
        { RoleNames.Officer, [Permissions.EvidenceIntake, Permissions.EvidenceRead] },
        { RoleNames.Investigator, [Permissions.EvidenceIntake, Permissions.EvidenceRead] },
        { RoleNames.InvestigationsSupervisor, [Permissions.EvidenceIntake, Permissions.EvidenceRead] },
        { RoleNames.Supervisor, [Permissions.EvidenceApproveDisposition, Permissions.EvidenceHold, Permissions.EvidenceIntake, Permissions.EvidenceRead] },
        { RoleNames.Records, [Permissions.EvidenceIntake, Permissions.EvidenceRead] },
        { RoleNames.RecordsSupervisor, [Permissions.EvidenceApproveDisposition, Permissions.EvidenceHold, Permissions.EvidenceIntake, Permissions.EvidenceRead] },
        { RoleNames.EvidenceTechnician, [Permissions.EvidenceCustody, Permissions.EvidenceIntake, Permissions.EvidenceManage, Permissions.EvidenceRead] },
        { RoleNames.Command, [Permissions.EvidenceApproveDisposition, Permissions.EvidenceAudit, Permissions.EvidenceHold, Permissions.EvidenceRead] },
        { RoleNames.Admin, [Permissions.EvidenceAudit, Permissions.EvidenceIntake, Permissions.EvidenceManage, Permissions.EvidenceRead] },
        { RoleNames.Auditor, [Permissions.EvidenceAudit, Permissions.EvidenceRead] },
        { RoleNames.Dispatcher, [] },
        { RoleNames.Analyst, [] },
        { RoleNames.InternalAffairs, [] },
        { RoleNames.Super, [] },
    };

    [Theory]
    [MemberData(nameof(Defaults))]
    public void Each_role_holds_the_evidence_permissions_the_spec_gives_it(string role, string[] expected)
        => Assert.Equal(expected, RolePermissions.For(role).Where(p => p.StartsWith("evidence.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

    [Fact]
    public void The_officer_reads_their_own_evidence_and_every_other_default_is_agency_wide()
    {
        Assert.Equal(PermissionScope.Own, RolePermissions.ScopeFor(RoleNames.Officer, Permissions.EvidenceRead));
        foreach (var role in RoleNames.Agency)
            foreach (var permission in RolePermissions.For(role).Where(p => p.StartsWith("evidence.", StringComparison.Ordinal)))
                if (!(role == RoleNames.Officer && permission == Permissions.EvidenceRead))
                    Assert.Equal(PermissionScope.Agency, RolePermissions.ScopeFor(role, permission));
    }

    [Fact]
    public void No_default_role_holds_both_halves_of_a_separated_duty()
    {
        // D15 and D23: the person who moves an item never approves its disposal, and an administrator who can create
        // accounts or change roles never approves one (1.3 PR 7 lists these pairs; until then the defaults keep them apart).
        foreach (var role in RoleNames.All)
        {
            var held = RolePermissions.For(role);
            if (!held.Contains(Permissions.EvidenceApproveDisposition))
                continue;
            Assert.DoesNotContain(Permissions.EvidenceCustody, held);
            Assert.DoesNotContain(Permissions.AdminUsers, held);
            Assert.DoesNotContain(Permissions.AdminRoles, held);
        }
        Assert.Equal([RoleNames.EvidenceTechnician], RolePermissions.RolesWith(Permissions.EvidenceCustody));
    }

    [Fact]
    public void A_legacy_role_gains_the_evidence_defaults_of_its_role_and_the_legacy_records_role_is_no_custodian()
    {
        foreach (var role in RoleNames.BeforeDefaultRoleSet)
        {
            Assert.DoesNotContain(RolePermissions.Legacy(role), p => p.StartsWith("evidence.", StringComparison.Ordinal));
            var legacy = Modules.Records.Domain.Entities.AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), role);
            legacy.KeepOnLegacyBasis([]);
            var held = Modules.Records.Application.Roles.RoleGrants.Held(legacy);
            Assert.All(RolePermissions.For(role).Where(p => p.StartsWith("evidence.", StringComparison.Ordinal)), p => Assert.True(held.ContainsKey(p), $"{role} {p}"));
        }
        Assert.DoesNotContain(Permissions.EvidenceCustody, RolePermissions.For(RoleNames.Records));
    }

    [Fact]
    public void The_five_settings_are_declared_in_the_evidence_area_with_their_permissions_and_defaults()
    {
        var tagSource = SettingsCatalog.Get(ConfigurationKeys.EvidenceTagSource);
        var tagFormat = SettingsCatalog.Get(ConfigurationKeys.EvidenceTagFormat);
        var witness = SettingsCatalog.Get(ConfigurationKeys.EvidenceIntakeWitness);
        var classes = SettingsCatalog.Get(ConfigurationKeys.EvidenceCategoryClasses);
        var links = SettingsCatalog.Get(ConfigurationKeys.DigitalEvidenceLinkTemplates);
        Assert.All(new[] { tagSource, tagFormat, witness, classes, links }, d => Assert.Equal(SettingAreas.Evidence, d.Area));
        Assert.Contains(SettingAreas.Evidence, SettingAreas.All);

        // The tag settings are the agency's numbering; evidence policy needs evidence.manage as well (D27).
        Assert.Equal((Permissions.AdminConfig, Permissions.AdminConfig, Permissions.EvidenceManage, Permissions.EvidenceManage),
            (tagSource.Permission, tagFormat.Permission, witness.Permission, classes.Permission));
        Assert.Equal(Permissions.AdminConfig, links.Permission);
        Assert.True(links.IdentifiesAgency); // never in a file one agency gives another

        foreach (var state in new[] { StateProfile.Texas, StateProfile.FromConfigValue("CO") })
        {
            Assert.Equal(EvidenceTagSources.Generated, tagSource.Default(state));
            Assert.Equal("EV-yyyy-xxxxxx", tagFormat.Default(state));
            Assert.Equal("Drugs,Currency", witness.Default(state));
            Assert.Equal(EvidenceCategoryClasses.DefaultValue, classes.Default(state));
            Assert.Equal("None", links.Default(state));
        }
        Assert.Null(tagFormat.Validate("EV-yyyy-xxxxxx"));
        Assert.NotNull(tagFormat.Validate("EV:yyyy-xxxx"));
        Assert.Equal("Firearm,Currency", witness.Canonical("currency, firearm"));
        Assert.Equal("None", witness.Canonical("none"));
        Assert.NotNull(witness.Validate("Guns"));
        Assert.Equal("Firearm=Firearm", classes.Canonical(" Firearm = firearm "));
        Assert.NotNull(classes.Validate("Firearm=Gun"));
        Assert.Equal("BodyWornCamera=https://video.example.gov/{id}", links.Canonical(" BodyWornCamera = https://video.example.gov/{id} | "));
        Assert.Null(links.Validate("BodyWornCamera=https://video.example.gov/{id}"));
        Assert.NotNull(links.Validate("BodyWornCamera=javascript:alert('{id}')"));
    }
}

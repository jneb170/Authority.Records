using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3 PR 6 (<c>Documents/specs/1.3-permissions-remaining.md</c>, "Default roles"): the default roles (thirteen, and the
/// custodian of records since roadmap 1.20 PR 7a), their display names, the owner's rulings they carry, permissions that require another (D34) and the legacy basis (D26).
/// </summary>
public sealed class DefaultRoleSetTests
{
    [Fact]
    public void There_are_fifteen_agency_roles_each_with_a_display_name_and_a_description()
    {
        Assert.Equal(15, RoleNames.Agency.Count);
        Assert.Equal(RoleNames.All.Count, RoleNames.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(RoleNames.All, r => Assert.False(string.IsNullOrWhiteSpace(RoleNames.DisplayName(r))));
        Assert.Equal(RoleNames.All.Count, RoleNames.All.Select(RoleNames.DisplayName).Distinct(StringComparer.Ordinal).Count());
        Assert.All(RoleNames.Agency, r => Assert.NotEqual(string.Empty, PermissionCatalog.DescribeRole(r)));
        Assert.Equal("Internal affairs investigator", RoleNames.DisplayName(RoleNames.InternalAffairs));
        Assert.Equal("Records clerk", RoleNames.DisplayName(RoleNames.Records));
        Assert.Equal("Something else", RoleNames.DisplayName("Something else"));
    }

    [Fact]
    public void The_eight_roles_from_before_keep_their_keys_and_have_a_legacy_set()
    {
        Assert.Equal(
            [RoleNames.Admin, RoleNames.Command, RoleNames.Supervisor, RoleNames.Officer, RoleNames.Investigator, RoleNames.Dispatcher, RoleNames.Records, RoleNames.Analyst],
            RoleNames.BeforeDefaultRoleSet);
        Assert.All(RoleNames.BeforeDefaultRoleSet, r => Assert.Contains(r, RoleNames.Agency));
        foreach (var role in RoleNames.Agency)
        {
            if (RoleNames.BeforeDefaultRoleSet.Contains(role))
            {
                Assert.NotEmpty(RolePermissions.Legacy(role));
                Assert.All(RolePermissions.Legacy(role), p => Assert.Contains(p, Permissions.Agency));
            }
            else
            {
                Assert.Empty(RolePermissions.Legacy(role));
            }
        }
    }

    [Fact]
    public void A_legacy_role_holds_its_default_and_its_legacy_set_each_at_the_wider_scope()
    {
        foreach (var role in RoleNames.BeforeDefaultRoleSet)
        {
            var legacy = RoleGrants.LegacyDefaults(role);
            Assert.All(RoleGrants.Defaults(role), g => Assert.True(legacy[g.Key] >= g.Value, $"{role} {g.Key}"));
            Assert.All(RolePermissions.Legacy(role), p => Assert.Equal(PermissionScope.Agency, legacy[p]));
        }
        // What the upgrade's change row names for the officer: the writes it keeps at agency scope, and its case work.
        Assert.Equal(
            [Permissions.ArrestWrite, Permissions.CaseWork, Permissions.CitationWrite, Permissions.IncidentWrite],
            RoleGrants.KeptByLegacyBasis(RoleNames.Officer));
        Assert.Contains(Permissions.CaseSupervise, RoleGrants.KeptByLegacyBasis(RoleNames.Supervisor));
        Assert.Contains(Permissions.IncidentRead, RoleGrants.KeptByLegacyBasis(RoleNames.Dispatcher));
        Assert.Empty(RoleGrants.KeptByLegacyBasis(RoleNames.Command));
        Assert.Empty(RoleGrants.KeptByLegacyBasis(RoleNames.InternalAffairs));
    }

    [Fact]
    public void Internal_affairs_lifts_Internal_and_command_only_sees_it()
    {
        // The owner's rulings of 6 December 2026: an internal affairs role holding both; Command keeps restricted.internal
        // without record.restrict; record.restrict for the patrol supervisor (and internal affairs).
        var internalAffairs = RolePermissions.For(RoleNames.InternalAffairs);
        Assert.Contains(Permissions.RecordRestrict, internalAffairs);
        Assert.Contains(Permissions.RestrictedInternal, internalAffairs);
        Assert.Contains(Permissions.RestrictedInternal, RolePermissions.For(RoleNames.Command));
        Assert.DoesNotContain(Permissions.RecordRestrict, RolePermissions.For(RoleNames.Command));
        Assert.Equal([RoleNames.Supervisor, RoleNames.InternalAffairs], RolePermissions.RolesWith(Permissions.RecordRestrict));
        Assert.Equal([RoleNames.Command, RoleNames.RecordsSupervisor, RoleNames.InternalAffairs], RolePermissions.RolesWith(Permissions.RestrictedInternal));
        // At least one default role can lift Internal agency-wide.
        Assert.Contains(RoleNames.Agency, r =>
            RolePermissions.For(r).Contains(Permissions.RecordRestrict) && RolePermissions.For(r).Contains(Permissions.RestrictedInternal)
            && RolePermissions.ScopeFor(r, Permissions.RecordRestrict) == PermissionScope.Agency);
    }

    [Fact]
    public void Internal_affairs_also_lifts_Sensitive_and_marks_Internal_on_a_sensitive_record()
    {
        // The owner's decision of 8 December 2026 (#597, question 6): a change of restrictions needs every one the record
        // carries, so internal affairs holds restricted.sensitive as well, agency-wide.
        var internalAffairs = RolePermissions.For(RoleNames.InternalAffairs);
        Assert.Contains(Permissions.RestrictedSensitive, internalAffairs);
        Assert.Equal(PermissionScope.Agency, RolePermissions.ScopeFor(RoleNames.InternalAffairs, Permissions.RestrictedSensitive));
        Assert.Equal(PermissionScope.Agency, RolePermissions.ScopeFor(RoleNames.InternalAffairs, Permissions.RecordRestrict));
        // Not juvenile records: the decision names Sensitive only.
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, internalAffairs);
        Assert.Equal(
            [RoleNames.Command, RoleNames.Supervisor, RoleNames.RecordsSupervisor, RoleNames.InternalAffairs],
            RolePermissions.RolesWith(Permissions.RestrictedSensitive));
    }

    [Fact]
    public void The_investigator_makes_and_edits_the_arrests_and_citations_of_the_cases_assigned_to_them()
    {
        // The owner's decision of 8 December 2026 (#597, question 5): assigned scope, as for the incidents; an officer keeps
        // own scope, which reaches another officer's incident through reading it (RecordTarget.ReadSuffices).
        foreach (var permission in new[] { Permissions.IncidentWrite, Permissions.ArrestWrite, Permissions.CitationWrite })
        {
            Assert.Contains(permission, RolePermissions.For(RoleNames.Investigator));
            Assert.Equal(PermissionScope.Assigned, RolePermissions.ScopeFor(RoleNames.Investigator, permission));
            Assert.Equal(PermissionScope.Own, RolePermissions.ScopeFor(RoleNames.Officer, permission));
        }
    }

    [Fact]
    public void The_records_supervisor_can_finish_a_court_order_that_reaches_another_persons_restricted_record()
    {
        // 3.3 Q11 (the owner's ruling of 6 December 2026): someone who works court orders and can open the sensitive and
        // internal candidates, and confirm as a second person.
        var held = RolePermissions.For(RoleNames.RecordsSupervisor);
        foreach (var permission in new[]
                 {
                     Permissions.CourtOrderRead, Permissions.CourtOrderWrite, Permissions.CourtOrderConfirm, Permissions.CourtOrderCarryOut,
                     Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive, Permissions.RestrictedInternal,
                 })
            Assert.Contains(permission, held);
        Assert.True(RolePermissions.For(RoleNames.Records).IsSubsetOf(held));
        Assert.DoesNotContain(Permissions.RecordRestrict, held);
        Assert.Contains(Permissions.IncidentDelete, held);
    }

    [Fact]
    public void Only_the_records_unit_sees_nondisclosed_records_by_the_permission()
        => Assert.Equal([RoleNames.Records, RoleNames.RecordsSupervisor], RolePermissions.RolesWith(Permissions.RestrictedNondisclosure).Order(StringComparer.Ordinal));

    [Fact]
    public void The_spec_table_roles_hold_what_it_gives_them()
    {
        // The audit log, evidence audits (roadmap 1.11, D19 and D23), the interfaces' connections and what left the agency
        // through them (roadmap 1G.0, D35), and who asked the state and national files (1G.1, D18).
        Assert.Equal(
            [Permissions.AuditRead, Permissions.ConfigRead, Permissions.EvidenceAudit, Permissions.EvidenceRead, Permissions.InterfaceAudit,
                Permissions.InterfaceRead, Permissions.LookupAudit, Permissions.PicklistRead],
            RolePermissions.For(RoleNames.Auditor).Order(StringComparer.Ordinal));
        // The evidence technician is the custodian since 1.11 PR 2 (the Records role was until 1.3 PR 6 added this role, the
        // owner's decision 8 of 6 December 2026); it reads records and writes none.
        Assert.DoesNotContain(RolePermissions.For(RoleNames.EvidenceTechnician), p => p.EndsWith(".write", StringComparison.Ordinal));
        Assert.Contains(Permissions.IncidentRead, RolePermissions.For(RoleNames.EvidenceTechnician));
        Assert.Equal([RoleNames.EvidenceTechnician], RolePermissions.RolesWith(Permissions.EvidenceCustody));
        // A dispatcher looks up the indices and holds no report.
        var dispatcher = RolePermissions.For(RoleNames.Dispatcher);
        foreach (var read in new[] { Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.CaseRead })
            Assert.DoesNotContain(read, dispatcher);
        Assert.Contains(Permissions.NameRead, dispatcher);
        Assert.Contains(Permissions.RecordsRead, dispatcher);
        // Cases are screened, assigned and supervised by the investigations supervisor.
        Assert.DoesNotContain(Permissions.CaseSupervise, RolePermissions.For(RoleNames.Supervisor));
        Assert.Equal(PermissionScope.Unit, RolePermissions.ScopeFor(RoleNames.InvestigationsSupervisor, Permissions.CaseSupervise));
        // Who works cases, and so may be given one (1.3R, R16): administrators among them by default.
        Assert.Equal([RoleNames.Admin, RoleNames.Supervisor, RoleNames.Officer, RoleNames.Investigator, RoleNames.InvestigationsSupervisor],
            RolePermissions.RolesWith(Permissions.CaseWork));
    }

    [Fact]
    public void Every_default_role_and_every_legacy_set_holds_what_each_of_its_permissions_requires()
    {
        foreach (var role in RoleNames.All)
        {
            Assert.Null(PermissionCatalog.MissingRequirements(RolePermissions.For(role)));
            Assert.Null(PermissionCatalog.MissingRequirements(RolePermissions.Legacy(role)));
        }
    }

    [Fact]
    public void Each_write_delete_and_act_on_a_record_requires_its_areas_read()
    {
        Assert.Equal([Permissions.IncidentRead], PermissionCatalog.Requires(Permissions.IncidentWrite));
        Assert.Equal([Permissions.IncidentRead], PermissionCatalog.Requires(Permissions.IncidentApprove));
        Assert.Equal([Permissions.IncidentRead], PermissionCatalog.Requires(Permissions.IncidentVoid));
        Assert.Equal([Permissions.ArrestRead], PermissionCatalog.Requires(Permissions.ArrestApprove));
        Assert.Equal([Permissions.CaseRead], PermissionCatalog.Requires(Permissions.CaseWork));
        Assert.Equal([Permissions.CaseRead], PermissionCatalog.Requires(Permissions.CaseSupervise));
        Assert.Equal([Permissions.RecordsRead], PermissionCatalog.Requires(Permissions.RecordsDelete));
        Assert.Equal([Permissions.CourtOrderRead], PermissionCatalog.Requires(Permissions.CourtOrderWrite));
        Assert.Empty(PermissionCatalog.Requires(Permissions.IncidentRead));
        Assert.Empty(PermissionCatalog.Requires(Permissions.NameMerge));
        // Who edits the structure or the roles reads the settings that shape them (1.3R, rulings of #642 and #709).
        Assert.Equal([Permissions.ConfigRead], PermissionCatalog.Requires(Permissions.AdminOrg));
        Assert.Equal([Permissions.ConfigRead], PermissionCatalog.Requires(Permissions.AdminRoles));
        Assert.Empty(PermissionCatalog.Requires(Permissions.AdminUsers));
        // Every write and delete of the catalogue has its area's read.
        foreach (var permission in Permissions.Agency.Where(p => p.EndsWith(".write", StringComparison.Ordinal) || p.EndsWith(".delete", StringComparison.Ordinal)))
            Assert.Equal([permission[..permission.IndexOf('.')] + ".read"], PermissionCatalog.Requires(permission));
    }

    /// <summary>
    /// Merging is refused to whoever a pseudonym hides a victim's name from (<c>name.merge.pseudonym</c>, the owner's ruling of 25 December 2026):
    /// no role that merges by default is held up by it. A default that changes this takes its merges away while a victim is protected.
    /// </summary>
    [Fact]
    public void Every_role_that_merges_names_by_default_sees_every_protected_name()
    {
        var merging = RolePermissions.RolesWith(Permissions.NameMerge);
        Assert.Equal(
            new[] { RoleNames.Admin, RoleNames.Records, RoleNames.RecordsSupervisor, RoleNames.Supervisor }.Order(StringComparer.Ordinal),
            merging.Order(StringComparer.Ordinal));
        Assert.All(merging, role =>
        {
            Assert.True(RoleGrants.Defaults(role).TryGetValue(Permissions.RecordsPseudonym, out var scope), role);
            Assert.Equal(PermissionScope.Agency, scope);
        });
    }

    [Fact]
    public void A_role_is_refused_with_a_permission_but_not_what_it_requires_naming_both()
    {
        Assert.Equal(
            "A role holds a permission only together with what it needs: case.work needs case.read; incident.write needs incident.read. Give the role both, or neither.",
            PermissionCatalog.MissingRequirements([Permissions.IncidentWrite, Permissions.CaseWork, Permissions.NameRead]));

        // At any scope.
        var grants = new SetAgencyRoleGrantsValidator().Validate(new SetAgencyRoleGrantsCommand(RoleNames.Officer,
            [new RoleGrantInput(Permissions.IncidentWrite, "own"), new RoleGrantInput(Permissions.NameRead, "agency")], 0, false));
        Assert.Contains(grants.Errors, e => e.ErrorMessage.Contains("incident.write needs incident.read", StringComparison.Ordinal));
        Assert.True(new SetAgencyRoleGrantsValidator().Validate(new SetAgencyRoleGrantsCommand(RoleNames.Officer,
            [new RoleGrantInput(Permissions.IncidentWrite, "own"), new RoleGrantInput(Permissions.IncidentRead, "unit")], 0, false)).IsValid);
    }
}

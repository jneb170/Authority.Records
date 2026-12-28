using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, PR 5: a role's grant carries a scope, stored as <c>permission@scope</c> beside the permission alone, which
/// is agency scope (D24). Every role stored before scopes therefore holds each permission agency-wide, and so does every
/// role an existing agency kept on its legacy basis (PR 6, D26): existing agencies and roles keep exactly the access they
/// have. The default role set (PR 6) holds some narrower, each at a scope it may be held at. Only permissions on the
/// agency's own records can be scoped (D25).
/// </summary>
public sealed class PermissionScopeTests
{
    [Fact]
    public void Every_legacy_role_holds_every_permission_agency_wide()
    {
        foreach (var role in RoleNames.BeforeDefaultRoleSet)
        {
            Assert.NotEmpty(RolePermissions.Legacy(role));
            foreach (var (permission, scope) in RoleGrants.LegacyDefaults(role).Where(g => RolePermissions.Legacy(role).Contains(g.Key)))
                Assert.True(scope == PermissionScope.Agency, $"{role} holds {permission} at {scope} on its legacy basis.");
        }
    }

    [Fact]
    public void Every_default_grant_is_at_a_scope_its_permission_may_be_held_at()
    {
        foreach (var role in RoleNames.All)
            foreach (var (permission, scope) in RoleGrants.Defaults(role))
                Assert.True(PermissionScopes.AllowedFor(permission).Contains(scope), $"{role} holds {permission} at {scope} by default.");
    }

    [Fact]
    public void The_default_role_set_narrows_what_the_table_narrows_and_nothing_else()
    {
        // Documents/specs/1.3-permissions-remaining.md, "Default roles": scope agency unless shown.
        var narrower = RoleNames.All
            .SelectMany(role => RoleGrants.Defaults(role).Where(g => g.Value != PermissionScope.Agency)
                .Select(g => $"{role} {g.Key}@{PermissionScopes.NameOf(g.Value)}"))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(new[]
        {
            "InternalAffairs incident.write@own",
            "Investigator arrest.write@assigned", "Investigator case.work@assigned", "Investigator citation.write@assigned",
            "Investigator incident.write@assigned",
            "InvestigationsSupervisor case.supervise@unit", "InvestigationsSupervisor case.work@unit",
            "InvestigationsSupervisor restricted.juvenile@unit",
            "Officer arrest.write@own", "Officer case.work@assigned", "Officer citation.write@own", "Officer incident.write@own",
            // Roadmap 1.11, D23: the evidence the officer submitted, holds, or must receive or confirm.
            "Officer evidence.read@own",
            "Supervisor arrest.approve@unit", "Supervisor arrest.delete@unit", "Supervisor arrest.write@unit",
            "Supervisor case.work@assigned", "Supervisor citation.delete@unit", "Supervisor citation.write@unit",
            "Supervisor incident.approve@unit", "Supervisor incident.archive@unit", "Supervisor incident.clear@unit",
            "Supervisor incident.delete@unit", "Supervisor incident.reopen@unit", "Supervisor incident.void@unit",
            "Supervisor incident.write@unit", "Supervisor record.restrict@unit", "Supervisor records.delete@unit",
            "Supervisor records.route@unit", "Supervisor restricted.juvenile@unit", "Supervisor restricted.sensitive@unit",
        }.Order(StringComparer.Ordinal), narrower);
    }

    [Fact]
    public void A_role_stored_before_scopes_holds_each_of_its_permissions_agency_wide()
    {
        // As every row an agency saved on the Roles page before PR 5 reads: permission names, no scope.
        foreach (var role in RoleNames.Agency)
        {
            var row = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), role);
            var chosen = RolePermissions.For(role).Where(p => p != Permissions.IncidentDelete).ToList();
            row.SetPermissions(chosen, RoleGrants.StoredDefaults(role));

            var held = RoleGrants.Held(row);

            Assert.All(held, g => Assert.Equal(PermissionScope.Agency, g.Value));
            Assert.Equal(chosen.Concat(RolePermissions.LockedFor(role)).ToHashSet().Order(), held.Keys.Order());
        }
    }

    [Theory]
    [InlineData(Permissions.IncidentRead)]
    [InlineData(Permissions.ArrestRead)]
    [InlineData(Permissions.CitationRead)]
    [InlineData(Permissions.CaseRead)]
    [InlineData(Permissions.IncidentWrite)]
    [InlineData(Permissions.IncidentApprove)]
    [InlineData(Permissions.ArrestWrite)]
    [InlineData(Permissions.CitationDelete)]
    [InlineData(Permissions.CaseWork)]
    [InlineData(Permissions.CaseSupervise)]
    [InlineData(Permissions.RecordsWrite)]
    [InlineData(Permissions.RecordsPrint)]
    [InlineData(Permissions.NibrsReport)]
    [InlineData(Permissions.FieldContactRead)]
    [InlineData(Permissions.FieldContactWrite)]
    [InlineData(Permissions.FieldContactReview)]
    [InlineData(Permissions.FieldContactDelete)]
    public void The_reads_and_the_commands_on_records_take_every_scope(string permission)
    {
        // PR 5: the reads join the visibility rule (first part); every request on a record checks its permission's scope
        // against the record (third part).
        Assert.Equal(PermissionScopes.All, PermissionScopes.AllowedFor(permission));
        Assert.All(PermissionScopes.All, scope => Assert.Null(PermissionScopes.Refusal(permission, scope)));
    }

    [Theory]
    [InlineData(Permissions.RecordsRead, true)]
    [InlineData(Permissions.RecordsExport, true)]
    [InlineData(Permissions.FieldContactManage, true)]
    [InlineData(Permissions.NameRead, false)]
    [InlineData(Permissions.AdminRoles, false)]
    [InlineData(Permissions.AdminConfig, false)]
    public void What_is_not_about_one_record_is_held_agency_wide_only(string permission, bool scopable)
    {
        Assert.Equal(new[] { PermissionScope.Agency }, PermissionScopes.AllowedFor(permission));
        Assert.Equal(scopable, PermissionScopes.IsScopable(permission));
        Assert.Null(PermissionScopes.Refusal(permission, PermissionScope.Agency));
        Assert.NotNull(PermissionScopes.Refusal(permission, PermissionScope.Unit));
        Assert.Equal(scopable, PermissionScopes.AgencyWideOnly.ContainsKey(permission));
    }

    [Theory]
    [InlineData(Permissions.RecordsRoute)]
    [InlineData(Permissions.RecordRestrict)]
    public void What_decides_for_a_unit_takes_unit_division_or_agency_scope(string permission)
    {
        // PR 5, third part: records.route's scope must cover the new unit (D38), and record.restrict decides for a unit's
        // records as the restricted-access permissions it gives do; own and assigned cover no unit.
        Assert.Equal(new[] { PermissionScope.Unit, PermissionScope.Division, PermissionScope.Agency }, PermissionScopes.AllowedFor(permission));
        Assert.Contains("covers no unit", PermissionScopes.Refusal(permission, PermissionScope.Own));
        Assert.NotNull(PermissionScopes.Refusal(permission, PermissionScope.Assigned));
    }

    [Theory]
    [InlineData(Permissions.RestrictedJuvenile)]
    [InlineData(Permissions.RestrictedSensitive)]
    [InlineData(Permissions.RestrictedInternal)]
    public void Restricted_access_takes_unit_division_or_agency_scope_and_not_own_or_assigned(string permission)
    {
        // PR 5, second part: own and assigned would add nothing to the sight a user's part in a record gives them (D21).
        Assert.Equal(new[] { PermissionScope.Unit, PermissionScope.Division, PermissionScope.Agency }, PermissionScopes.AllowedFor(permission));
        Assert.Null(PermissionScopes.Refusal(permission, PermissionScope.Unit));
        Assert.Null(PermissionScopes.Refusal(permission, PermissionScope.Division));
        Assert.Contains("part in it", PermissionScopes.Refusal(permission, PermissionScope.Own));
        Assert.NotNull(PermissionScopes.Refusal(permission, PermissionScope.Assigned));
    }

    [Fact]
    public void Access_to_nondisclosed_records_is_held_agency_wide_or_not_at_all()
    {
        // 3.3 D15: the court's order does not depend on whose unit's record it is.
        Assert.Equal(new[] { PermissionScope.Agency }, PermissionScopes.AllowedFor(Permissions.RestrictedNondisclosure));
        Assert.NotNull(PermissionScopes.Refusal(Permissions.RestrictedNondisclosure, PermissionScope.Unit));
    }

    [Theory]
    [InlineData(Permissions.IncidentWrite, true)]
    [InlineData(Permissions.CaseWork, true)]
    [InlineData(Permissions.RecordsRead, true)]
    [InlineData(Permissions.NibrsReport, true)]
    [InlineData(Permissions.RestrictedJuvenile, true)]
    [InlineData(Permissions.RecordRestrict, true)]
    [InlineData(Permissions.NameRead, false)]
    [InlineData(Permissions.LocationWrite, false)]
    [InlineData(Permissions.ChargeRead, false)]
    [InlineData(Permissions.AdminUsers, false)]
    [InlineData(Permissions.ProtectionOrderRead, false)]
    public void Only_permissions_on_the_agencys_own_records_are_scopable(string permission, bool scopable)
    {
        Assert.Equal(scopable, PermissionScopes.IsScopable(permission));
    }

    [Fact]
    public void A_scope_narrower_than_agency_is_only_offered_on_a_scopable_permission()
    {
        foreach (var permission in Permissions.Agency.Where(p => PermissionScopes.AllowedFor(p).Count > 1))
            Assert.True(PermissionScopes.IsScopable(permission), permission);
    }

    [Theory]
    [InlineData("incident.read", "incident.read", PermissionScope.Agency)]
    [InlineData("incident.read@agency", "incident.read", PermissionScope.Agency)]
    [InlineData("incident.read@unit", "incident.read", PermissionScope.Unit)]
    [InlineData("case.read@DIVISION", "case.read", PermissionScope.Division)]
    [InlineData("arrest.read@own", "arrest.read", PermissionScope.Own)]
    [InlineData("citation.read@assigned", "citation.read", PermissionScope.Assigned)]
    public void A_stored_grant_reads_as_a_permission_and_a_scope(string grant, string permission, PermissionScope scope)
    {
        Assert.True(PermissionScopes.TryReadGrant(grant, out var readPermission, out var readScope));
        Assert.Equal((permission, scope), (readPermission, readScope));
        Assert.Equal(scope == PermissionScope.Agency ? permission : $"{permission}@{PermissionScopes.NameOf(scope)}",
            PermissionScopes.Grant(permission, scope));
    }

    [Fact]
    public void A_grant_whose_scope_cannot_be_read_or_is_not_allowed_is_not_held()
    {
        var row = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), RoleNames.Officer);
        row.SetPermissions(["incident.read@nearby", "records.read@unit", "records.route@own", "arrest.read@own"], RolePermissions.For(RoleNames.Officer));

        var held = RoleGrants.Held(row);

        Assert.Equal(new[] { Permissions.ArrestRead }, held.Keys);
        Assert.Equal(PermissionScope.Own, held[Permissions.ArrestRead]);
    }

    [Fact]
    public void A_change_grants_what_it_adds_or_widens_and_nothing_for_what_it_removes_or_narrows()
    {
        var before = new Dictionary<string, PermissionScope>
        {
            [Permissions.IncidentRead] = PermissionScope.Unit,
            [Permissions.ArrestRead] = PermissionScope.Agency,
            [Permissions.CitationRead] = PermissionScope.Agency,
        };
        var after = new Dictionary<string, PermissionScope>
        {
            [Permissions.IncidentRead] = PermissionScope.Agency,   // widened
            [Permissions.ArrestRead] = PermissionScope.Own,        // narrowed
            [Permissions.CaseRead] = PermissionScope.Division,     // added
        };                                                         // citation.read removed

        Assert.Equal(
            new[]
            {
                new KeyValuePair<string, PermissionScope>(Permissions.CaseRead, PermissionScope.Division),
                new KeyValuePair<string, PermissionScope>(Permissions.IncidentRead, PermissionScope.Agency),
            },
            RoleGrants.Widened(before, after));
    }

    [Fact]
    public void A_change_that_adds_what_a_kept_permission_needs_gives_that_one_as_well()
    {
        // Kept without its need, evidence.custody grants nothing (D34); name.write keeps lacking its own.
        var before = new Dictionary<string, PermissionScope>
        {
            [Permissions.EvidenceCustody] = PermissionScope.Agency,
            [Permissions.NameWrite] = PermissionScope.Agency,
        };
        var after = new Dictionary<string, PermissionScope>(before) { [Permissions.EvidenceRead] = PermissionScope.Own };

        Assert.Equal([Permissions.EvidenceCustody, Permissions.EvidenceRead], RoleGrants.Widened(before, after).Select(g => g.Key));
        // Held with its need already, it is given by nothing.
        Assert.Empty(RoleGrants.Widened(after, after));
        Assert.Empty(RoleGrants.Widened(after, before));
    }

    [Fact]
    public void Nobody_grants_wider_than_they_hold()
    {
        var widened = new[]
        {
            new KeyValuePair<string, PermissionScope>(Permissions.IncidentRead, PermissionScope.Agency),
            new KeyValuePair<string, PermissionScope>(Permissions.ArrestRead, PermissionScope.Unit),
            new KeyValuePair<string, PermissionScope>(Permissions.CaseRead, PermissionScope.Own),
        };
        var editor = new Dictionary<string, PermissionScope>
        {
            [Permissions.IncidentRead] = PermissionScope.Division,
            [Permissions.ArrestRead] = PermissionScope.Unit,
        };

        Assert.Equal(
            new[] { "incident.read at agency scope (you hold it at division)", Permissions.CaseRead },
            RoleGrants.NotHeldBy(widened, editor));
    }
}

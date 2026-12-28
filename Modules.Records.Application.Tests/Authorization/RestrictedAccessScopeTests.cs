using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, PR 5 (second part): the restricted-access permissions at a scope, as <see cref="RecordAccess"/> resolves them.
/// Held at agency scope, a category qualifies on every record of the agency (<see cref="RecordAccess.Qualifies"/>); held at
/// unit or division scope, only on the records owned within the user's unit or division subtree, or by no unit, and only once
/// the agency organises access by unit (D8). Every role an existing agency kept on its legacy basis (1.3 PR 6, D26), and every
/// role stored before scopes, holds each restricted permission agency-wide: existing agencies and roles keep exactly the
/// restricted access they have, and the agency's structure is not even read for them. The default role set narrows the
/// patrol and investigations supervisors' to their unit (PR 6), which reaches as far as agency until the agency organises
/// access by unit.
/// </summary>
public sealed class RestrictedAccessScopeTests
{
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid North = Guid.NewGuid();
    private static readonly Guid South = Guid.NewGuid();
    private static readonly Guid Vice = Guid.NewGuid();

    private const int Juvenile = (int)RecordRestrictions.Juvenile;
    private const int Sensitive = (int)RecordRestrictions.Sensitive;
    private const int Internal = (int)RecordRestrictions.Internal;

    /// <summary>A user in North, whose division (Patrol) also holds South; Vice is in another division.</summary>
    private static ScopeUnits InNorth(bool byUnit = true) => new(byUnit, [North], [North, South]);

    private static RecordAccess Holding(IReadOnlyDictionary<string, PermissionScope> grants, Func<ScopeUnits?>? units = null)
        => RecordAccess.For(Agency, User, grants.ContainsKey, scopeOf: p => grants.TryGetValue(p, out var s) ? s : null,
            scopeUnits: units ?? (() => InNorth()));

    private static RecordRestrictions Categories(IEnumerable<string> permissions)
    {
        var held = permissions.ToHashSet();
        var categories = RecordRestrictions.None;
        if (held.Contains(Permissions.RestrictedJuvenile)) categories |= RecordRestrictions.Juvenile;
        if (held.Contains(Permissions.RestrictedSensitive)) categories |= RecordRestrictions.Sensitive;
        if (held.Contains(Permissions.RestrictedInternal)) categories |= RecordRestrictions.Internal;
        // A record a restored backup brought back against a court order (roadmap 1.20, D29): whoever carries orders out deals with it.
        if (held.Contains(Permissions.CourtOrderCarryOut)) categories |= RecordRestrictions.HeldForCourtOrder;
        // A record under an order of nondisclosure (3.3 D15), here in an agency whose setting is not known: only its permission.
        if (held.Contains(Permissions.RestrictedNondisclosure)) categories |= RecordRestrictions.Nondisclosed;
        // A record a court sealed (3.3 D18): the custodian of records alone.
        if (held.Contains(Permissions.RestrictedSealed)) categories |= RecordRestrictions.Sealed;
        return categories;
    }

    [Fact]
    public void Every_legacy_role_and_every_role_stored_before_scopes_qualifies_agency_wide_as_before()
    {
        foreach (var role in RoleNames.All)
        {
            // On its legacy basis (D26), and as an agency saved it on the Roles page before PR 5 (bare permission names).
            var asStored = new List<IReadOnlyDictionary<string, PermissionScope>>();
            if (RoleNames.BeforeDefaultRoleSet.Contains(role))
            {
                var legacy = AgencyRole.Create(Guid.NewGuid(), Agency, role);
                legacy.KeepOnLegacyBasis([]);
                asStored.Add(RoleGrants.Held(legacy));
            }
            else if (RoleNames.Agency.Contains(role)
                     && !RoleGrants.Defaults(role).Any(g => PermissionScopes.AppliedByVisibility.Contains(g.Key) && g.Value != PermissionScope.Agency))
            {
                asStored.Add(RoleGrants.Defaults(role));
            }
            if (RoleNames.Agency.Contains(role))
            {
                var row = AgencyRole.Create(Guid.NewGuid(), Agency, role);
                row.SetPermissions([.. RolePermissions.For(role)], RoleGrants.StoredDefaults(role));
                asStored.Add(RoleGrants.Held(row));
            }
            foreach (var grants in asStored)
            {
                var structureRead = false;
                var access = Holding(grants, () => { structureRead = true; return InNorth(); });

                // Exactly the categories it held before scopes, on every record of the agency, whatever the record's unit.
                Assert.Equal(Categories(grants.Keys), access.Qualifies);
                Assert.Equal(RecordRestrictions.None, access.QualifiesInUnitSubtree);
                Assert.Equal(RecordRestrictions.None, access.QualifiesInDivisionSubtree);
                Assert.False(access.QualifiesByUnit);
                foreach (var unit in new Guid?[] { null, North, South, Vice, Guid.NewGuid() })
                    Assert.Equal(Juvenile + Sensitive + Internal & access.UnqualifiedRestrictions,
                        access.UnqualifiedOn(Juvenile + Sensitive + Internal, unit));
                Assert.False(structureRead, $"{role}: the agency's structure was read for a role holding nothing narrower than agency.");
            }
        }
    }

    [Theory]
    [InlineData(RoleNames.Supervisor, RecordRestrictions.Juvenile | RecordRestrictions.Sensitive)]
    [InlineData(RoleNames.InvestigationsSupervisor, RecordRestrictions.Juvenile)]
    public void The_default_supervisors_qualify_in_their_unit_once_the_agency_organises_access_by_unit(string role, RecordRestrictions categories)
    {
        // 1.3 PR 6: the default role set holds these at unit scope; agency-wide while the agency does not organise by unit (D8).
        var grants = RoleGrants.Defaults(role);

        var byUnit = Holding(grants);
        Assert.Equal(RecordRestrictions.None, byUnit.Qualifies);
        Assert.Equal(categories, byUnit.QualifiesInUnitSubtree);
        Assert.Equal(0, byUnit.UnqualifiedOn((int)categories, North));
        Assert.Equal((int)categories, byUnit.UnqualifiedOn((int)categories, Vice));

        var agencyWide = Holding(grants, () => InNorth(byUnit: false));
        Assert.Equal(categories, agencyWide.Qualifies);
        Assert.Equal(0, agencyWide.UnqualifiedOn((int)categories, Vice));
    }

    [Theory]
    [InlineData(RoleNames.Command)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.RecordsSupervisor)]
    [InlineData(RoleNames.InternalAffairs)]
    public void The_other_default_roles_with_restricted_access_qualify_agency_wide(string role)
    {
        var grants = RoleGrants.Defaults(role);
        var access = Holding(grants);
        Assert.Equal(Categories(grants.Keys), access.Qualifies);
        Assert.NotEqual(RecordRestrictions.None, access.Qualifies);
    }

    /// <summary>
    /// Records under an order of nondisclosure (3.3 D15): open to every reader while the agency's setting says so, closed whatever
    /// part the reader had when it does not, and never asked of a holder of the permission. A setting nobody can read closes them.
    /// </summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, null, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, null, true)]
    public void A_nondisclosed_record_is_open_by_the_agencys_setting_or_the_permission(bool holds, bool? byPermissionOnly, bool open)
    {
        var asked = 0;
        var access = RecordAccess.For(Agency, User, p => p == Permissions.IncidentRead || (holds && p == Permissions.RestrictedNondisclosure),
            nondisclosureByPermissionOnly: byPermissionOnly is { } only ? () => { asked++; return only; } : null);

        Assert.Equal(open, access.Qualifies.HasFlag(RecordRestrictions.Nondisclosed));
        Assert.Equal(open ? 0 : (int)RecordRestrictions.Nondisclosed, access.HiddenWhateverTheirPart & (int)RecordRestrictions.Nondisclosed);
        Assert.Equal(open ? 0 : (int)RecordRestrictions.Nondisclosed, access.UnqualifiedOn((int)RecordRestrictions.Nondisclosed, null));
        // Not the marks of the records held for a court order, which a name can carry.
        Assert.True(access.HeldRecordsHidden);
        Assert.Equal(!holds && byPermissionOnly is not null ? 1 : 0, asked);
    }

    [Theory]
    [InlineData(PermissionScope.Unit)]
    [InlineData(PermissionScope.Division)]
    public void Unit_and_division_qualify_agency_wide_while_the_agency_does_not_organise_access_by_unit(PermissionScope scope)
    {
        var access = Holding(new Dictionary<string, PermissionScope> { [Permissions.RestrictedSensitive] = scope }, () => InNorth(byUnit: false));

        Assert.Equal(RecordRestrictions.Sensitive, access.Qualifies);
        Assert.False(access.QualifiesByUnit);
        Assert.Equal(0, access.UnqualifiedOn(Sensitive, Vice));
    }

    [Fact]
    public void A_unit_grant_qualifies_on_the_users_unit_subtree_and_unowned_records_only()
    {
        var access = Holding(new Dictionary<string, PermissionScope> { [Permissions.RestrictedSensitive] = PermissionScope.Unit });

        Assert.Equal(RecordRestrictions.None, access.Qualifies);
        Assert.Equal(RecordRestrictions.Sensitive, access.QualifiesInUnitSubtree);
        Assert.Equal(RecordRestrictions.None, access.QualifiesInDivisionSubtree);
        Assert.True(access.QualifiesByUnit && access.UsesUnitScopes);
        Assert.Equal(0, access.UnqualifiedOn(Sensitive, North));
        Assert.Equal(0, access.UnqualifiedOn(Sensitive, null)); // D9: owned by no unit
        Assert.Equal(Sensitive, access.UnqualifiedOn(Sensitive, South));
        Assert.Equal(Sensitive, access.UnqualifiedOn(Sensitive, Vice));
        // A category it does not hold is lacking wherever the record is.
        Assert.Equal(Juvenile, access.UnqualifiedOn(Sensitive | Juvenile, North));
    }

    [Fact]
    public void A_division_grant_qualifies_on_the_users_division_subtree_and_covers_their_unit_subtree()
    {
        var access = Holding(new Dictionary<string, PermissionScope>
        {
            [Permissions.RestrictedJuvenile] = PermissionScope.Division,
            [Permissions.RestrictedSensitive] = PermissionScope.Unit,
            [Permissions.RestrictedInternal] = PermissionScope.Agency,
        });

        Assert.Equal(RecordRestrictions.Internal, access.Qualifies);
        Assert.Equal(RecordRestrictions.Juvenile | RecordRestrictions.Sensitive, access.QualifiesInUnitSubtree);
        Assert.Equal(RecordRestrictions.Juvenile, access.QualifiesInDivisionSubtree);
        Assert.Equal(0, access.UnqualifiedOn(Juvenile | Sensitive | Internal, North));
        Assert.Equal(Sensitive, access.UnqualifiedOn(Juvenile | Sensitive | Internal, South));
        Assert.Equal(Juvenile | Sensitive, access.UnqualifiedOn(Juvenile | Sensitive | Internal, Vice));
    }

    [Fact]
    public void A_case_is_covered_by_the_unit_it_is_assigned_to_as_well_as_by_its_incidents()
    {
        // Owner, 6 December 2026 (15:41 UTC): a category lacking on the incident is still covered at the case's assigned unit.
        var access = Holding(new Dictionary<string, PermissionScope>
        {
            [Permissions.RestrictedJuvenile] = PermissionScope.Division,
            [Permissions.RestrictedSensitive] = PermissionScope.Unit,
        });
        var onVice = access.UnqualifiedOn(Juvenile | Sensitive, Vice);
        Assert.Equal(Juvenile | Sensitive, onVice);

        Assert.Equal(0, access.UnqualifiedOnCase(Juvenile | Sensitive, onVice, North));
        Assert.Equal(Sensitive, access.UnqualifiedOnCase(Juvenile | Sensitive, onVice, South));
        Assert.Equal(Juvenile | Sensitive, access.UnqualifiedOnCase(Juvenile | Sensitive, onVice, Vice));
        // Unassigned adds nothing: never D9's "no unit", which every subtree covers.
        Assert.Equal(Juvenile | Sensitive, access.UnqualifiedOnCase(Juvenile | Sensitive, onVice, null));
        // A category covered on the incident stays covered whatever unit the case is assigned to.
        Assert.Equal(0, access.UnqualifiedOnCase(Juvenile | Sensitive, access.UnqualifiedOn(Juvenile | Sensitive, North), Vice));
        // An agency-wide holder lacks nothing; one holding nothing lacks everything whatever the units.
        Assert.Equal(0, Holding(new Dictionary<string, PermissionScope> { [Permissions.RestrictedSensitive] = PermissionScope.Agency })
            .UnqualifiedOnCase(Sensitive, 0, Vice));
        var none = Holding(new Dictionary<string, PermissionScope>());
        Assert.Equal(Sensitive, none.UnqualifiedOnCase(Sensitive, none.UnqualifiedOn(Sensitive, North), North));
    }

    [Fact]
    public void A_structure_that_cannot_be_read_covers_only_unowned_records()
    {
        // No answer about the agency's structure: a unit grant covers no unit (fails closed), only records owned by none.
        var access = Holding(new Dictionary<string, PermissionScope> { [Permissions.RestrictedJuvenile] = PermissionScope.Unit }, () => null);

        Assert.Equal(RecordRestrictions.None, access.Qualifies);
        Assert.Equal(Juvenile, access.UnqualifiedOn(Juvenile, North));
        Assert.Equal(0, access.UnqualifiedOn(Juvenile, null));
    }

    [Fact]
    public void Giving_a_role_that_holds_restricted_access_wider_than_the_assigner_holds_it_is_logged_as_given()
    {
        // D27's Warn mode lets an administrator give a role whose restricted access they do not hold, and logs it. A grant
        // reaching further than the assigner's own, by scope alone, is given in the same sense (D37 with scopes).
        var roles = new SupervisorJuvenileAtUnit();
        var supervisor = new UserRoleAccount(Guid.NewGuid(), Guid.NewGuid(), Agency, IsActive: true, [RoleNames.Supervisor], [Agency]);

        var given = UserRoleAssignmentRule.RestrictedAccessGiven(roles, supervisor, [(RoleNames.Records, Agency)], RoleDays.ForGood(new AgencyDays()));

        Assert.Contains($"{Permissions.RestrictedJuvenile} at agency scope (you hold it at unit)", given);
        // As before for one the assigner does not hold at all, and nothing for an officer's role, which holds none.
        Assert.Contains(Permissions.WarrantConfidential, given);
        Assert.Empty(UserRoleAssignmentRule.RestrictedAccessGiven(roles, supervisor, [(RoleNames.Officer, Agency)], RoleDays.ForGood(new AgencyDays())));
    }

    /// <summary>The default roles, but the Supervisor holds <c>restricted.juvenile</c> at unit scope.</summary>
    private sealed class SupervisorJuvenileAtUnit : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role)
            => RolePermissions.For(role).ToDictionary(p => p,
                p => role == RoleNames.Supervisor && p == Permissions.RestrictedJuvenile ? PermissionScope.Unit : PermissionScope.Agency);

        public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
            => RolePermissions.IsGranted(permission, isInRole);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
            => RolePermissions.IsGranted(permission, isInRole);

        public void Invalidate(Guid agencyId) { }
    }

    [Fact]
    public void A_scope_caught_half_way_qualifies_for_nothing_beyond_the_users_part_in_a_record()
    {
        // Held by the first answer and gone by the second (the roles changed between them): own, the narrowest, which a
        // restricted permission is never held at, so it qualifies nowhere.
        var access = RecordAccess.For(Agency, User, p => p == Permissions.RestrictedJuvenile, scopeOf: _ => null, scopeUnits: () => InNorth());

        Assert.Equal(RecordRestrictions.None, access.Qualifies);
        Assert.Equal(RecordRestrictions.None, access.QualifiesInUnitSubtree);
        Assert.Equal(Juvenile, access.UnqualifiedOn(Juvenile, null));
    }
}

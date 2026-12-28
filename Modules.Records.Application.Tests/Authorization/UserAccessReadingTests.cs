using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Queries;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// How the access reads of roadmap 1.3 PR 7a (a permission's holders, a user's effective access) work out what a user's roles
/// give them: the roles a permission comes from and the widest scope, whether it reaches them as the server's check answers,
/// and why not (a permission it needs missing, D34; its module or one it needs switched off; a module limited to units they
/// are not in), with unit and division scope read as agency until the agency organises access by unit (D8).
/// </summary>
public sealed class UserAccessReadingTests
{
    private static readonly Guid Agency = Guid.Parse("6f0c9a3e-2b1d-4c58-9e7a-1d2c3b4a5f60");
    private static readonly Guid User = Guid.Parse("0b6e2f1a-9c3d-4e5f-8a7b-6c5d4e3f2a10");
    private static readonly Guid Squad = Guid.Parse("2a3b4c5d-6e7f-4a8b-9c0d-1e2f3a4b5c6d");
    private static readonly DateOnly On = new(2026, 11, 2);

    private static Dictionary<string, PermissionScope> Grants(params (string Permission, PermissionScope Scope)[] grants)
        => grants.ToDictionary(g => g.Permission, g => g.Scope, StringComparer.Ordinal);

    private static UserAccessReading Reading(
        Dictionary<string, Dictionary<string, PermissionScope>> roles, ModuleState? modules = null, bool scopesByUnit = false,
        IReadOnlySet<Guid>? units = null)
    {
        modules ??= new ModuleState();
        var organization = new Organization(scopesByUnit, units ?? new HashSet<Guid>());
        modules.Organization = organization;
        return new UserAccessReading(new Roles(roles, modules), modules, organization);
    }

    private static AgencyUserDto Holding(params string[] roles) => new(User, "Reviewed Person", null, true, roles);

    /// <summary>Somebody who holds these roles for these days: their <c>Roles</c> are those of <see cref="On"/>.</summary>
    private static AgencyUserDto Holding(params HeldRole[] holdings) =>
        new(User, "Reviewed Person", null, true, holdings.Where(h => h.Covers(On)).Select(h => h.Role).Distinct().ToList(), Holdings: holdings);

    [Fact]
    public void A_permission_none_of_the_users_roles_holds_is_not_read()
    {
        var reading = Reading(new() { [RoleNames.Officer] = Grants((Permissions.IncidentRead, PermissionScope.Agency)) });

        Assert.Null(reading.Read(Agency, Holding(RoleNames.Officer), Permissions.ArrestRead));
        // A role the user is not in gives them nothing.
        Assert.Null(reading.Read(Agency, Holding(RoleNames.Records), Permissions.IncidentRead));
    }

    [Fact]
    public void Each_role_that_gives_it_is_named_with_its_scope_and_the_widest_is_the_users()
    {
        var reading = Reading(new()
        {
            [RoleNames.Officer] = Grants((Permissions.IncidentRead, PermissionScope.Own)),
            [RoleNames.Supervisor] = Grants((Permissions.IncidentRead, PermissionScope.Agency)),
        });

        var held = reading.Read(Agency, Holding(RoleNames.Supervisor, RoleNames.Officer), Permissions.IncidentRead)!;

        // In RoleNames.All order, whatever order the user's roles come in.
        var expectedOrder = RoleNames.All.Where(r => r is RoleNames.Officer or RoleNames.Supervisor).ToList();
        Assert.Equal(expectedOrder, held.FromRoles.Select(r => r.Role));
        Assert.Equal(expectedOrder.Select(r => r == RoleNames.Officer ? "own" : "agency"), held.FromRoles.Select(r => r.Scope));
        Assert.Equal(RoleNames.DisplayName(RoleNames.Supervisor), held.FromRoles.Single(r => r.Role == RoleNames.Supervisor).DisplayName);
        Assert.Equal(PermissionScope.Agency, held.Scope);
        Assert.True(held.InEffect);
        Assert.Equal(PermissionScope.Agency, held.EffectiveScope);
        Assert.Null(held.NotInEffect);
        Assert.Null(held.Note);
        Assert.Empty(held.ThroughUnits);
    }

    [Theory]
    [InlineData(PermissionScope.Unit, false, PermissionScope.Agency)]
    [InlineData(PermissionScope.Division, false, PermissionScope.Agency)]
    [InlineData(PermissionScope.Unit, true, PermissionScope.Unit)]
    [InlineData(PermissionScope.Division, true, PermissionScope.Division)]
    [InlineData(PermissionScope.Own, false, PermissionScope.Own)]
    [InlineData(PermissionScope.Assigned, true, PermissionScope.Assigned)]
    public void Unit_and_division_reach_the_whole_agency_until_it_organises_access_by_unit(
        PermissionScope held, bool scopesByUnit, PermissionScope effective)
    {
        var reading = Reading(new() { [RoleNames.Officer] = Grants((Permissions.IncidentRead, held)) }, scopesByUnit: scopesByUnit);

        var read = reading.Read(Agency, Holding(RoleNames.Officer), Permissions.IncidentRead)!;

        Assert.Equal(held, read.Scope);
        Assert.Equal(effective, read.EffectiveScope);
        Assert.Equal(scopesByUnit, reading.ScopesByUnit(Agency));
    }

    [Fact]
    public void A_permission_held_without_what_it_needs_does_not_reach_and_names_what_is_missing()
    {
        var reading = Reading(new() { [RoleNames.Officer] = Grants((Permissions.IncidentWrite, PermissionScope.Agency)) });

        var read = reading.Read(Agency, Holding(RoleNames.Officer), Permissions.IncidentWrite)!;

        Assert.False(read.InEffect);
        Assert.Null(read.EffectiveScope);
        Assert.Equal(NotInEffectReasons.RequirementMissing, read.NotInEffect);
        Assert.Contains(Permissions.IncidentRead, read.Note);
    }

    [Fact]
    public void What_it_needs_may_come_from_another_of_the_users_roles()
    {
        var reading = Reading(new()
        {
            [RoleNames.Officer] = Grants((Permissions.IncidentWrite, PermissionScope.Agency)),
            [RoleNames.Records] = Grants((Permissions.IncidentRead, PermissionScope.Agency)),
        });

        Assert.True(reading.Read(Agency, Holding(RoleNames.Officer, RoleNames.Records), Permissions.IncidentWrite)!.InEffect);
    }

    [Fact]
    public void A_case_permission_without_incident_read_reaches_no_case_and_says_so()
    {
        // The request's check passes, but RecordAccess lets nobody read a case without incident.read.
        var roles = new Dictionary<string, Dictionary<string, PermissionScope>>
        {
            [RoleNames.Officer] = Grants((Permissions.CaseRead, PermissionScope.Agency), (Permissions.CaseWork, PermissionScope.Agency)),
        };
        var reading = Reading(roles);

        foreach (var permission in new[] { Permissions.CaseRead, Permissions.CaseWork })
        {
            var read = reading.Read(Agency, Holding(RoleNames.Officer), permission)!;
            Assert.False(read.InEffect);
            Assert.Null(read.EffectiveScope);
            Assert.Equal(NotInEffectReasons.RequirementMissing, read.NotInEffect);
            Assert.Equal("A case is read only with its incident: it needs incident.read, which none of the user's roles holds.", read.Note);
        }

        roles[RoleNames.Records] = Grants((Permissions.IncidentRead, PermissionScope.Own));
        var withIncidents = Reading(roles).Read(Agency, Holding(RoleNames.Officer, RoleNames.Records), Permissions.CaseRead)!;
        Assert.True(withIncidents.InEffect);
        Assert.Equal(PermissionScope.Agency, withIncidents.EffectiveScope);
    }

    [Fact]
    public void A_module_switched_off_is_named_and_so_is_the_module_a_module_needs()
    {
        var roles = new Dictionary<string, Dictionary<string, PermissionScope>>
        {
            [RoleNames.Officer] = Grants((Permissions.IncidentRead, PermissionScope.Agency), (Permissions.CaseRead, PermissionScope.Agency)),
        };
        var reading = Reading(roles, new ModuleState { Off = [ModuleCatalog.Incidents] });

        var incidents = reading.Read(Agency, Holding(RoleNames.Officer), Permissions.IncidentRead)!;
        Assert.False(incidents.InEffect);
        Assert.Equal(NotInEffectReasons.ModuleSwitchedOff, incidents.NotInEffect);
        Assert.Equal("Incidents is switched off for this agency.", incidents.Note);

        var cases = reading.Read(Agency, Holding(RoleNames.Officer), Permissions.CaseRead)!;
        Assert.False(cases.InEffect);
        Assert.Equal(NotInEffectReasons.ModuleSwitchedOff, cases.NotInEffect);
        Assert.Equal("Cases needs Incidents, which is switched off for this agency.", cases.Note);
    }

    [Fact]
    public void A_module_limited_to_units_reaches_a_user_in_one_through_that_unit_and_no_one_else()
    {
        var roles = new Dictionary<string, Dictionary<string, PermissionScope>>
        {
            [RoleNames.Officer] = Grants((Permissions.CitationRead, PermissionScope.Agency)),
        };
        var limited = new ModuleState { Limited = { [ModuleCatalog.Citations] = [Squad] } };

        var inSquad = Reading(roles, limited, units: new HashSet<Guid> { Squad }).Read(Agency, Holding(RoleNames.Officer), Permissions.CitationRead)!;
        Assert.True(inSquad.InEffect);
        Assert.Equal([Squad], inSquad.ThroughUnits);

        var outside = Reading(roles, limited).Read(Agency, Holding(RoleNames.Officer), Permissions.CitationRead)!;
        Assert.False(outside.InEffect);
        Assert.Equal(NotInEffectReasons.ModuleLimitedToUnits, outside.NotInEffect);
        Assert.Empty(outside.ThroughUnits);
    }

    [Fact]
    public void A_unit_limit_on_a_module_the_permissions_module_needs_applies_and_is_named()
    {
        // Cases needs Incidents: a limit on Incidents keeps case.read from a user outside its units, as the check does.
        var roles = new Dictionary<string, Dictionary<string, PermissionScope>>
        {
            // With incident.read, without which no case is read at all.
            [RoleNames.Officer] = Grants((Permissions.CaseRead, PermissionScope.Agency), (Permissions.IncidentRead, PermissionScope.Agency)),
        };
        var limited = new ModuleState { Limited = { [ModuleCatalog.Incidents] = [Squad] } };

        var outside = Reading(roles, limited).Read(Agency, Holding(RoleNames.Officer), Permissions.CaseRead)!;
        Assert.False(outside.InEffect);
        Assert.Equal(NotInEffectReasons.ModuleLimitedToUnits, outside.NotInEffect);
        Assert.Equal("Cases needs Incidents, which is limited to units the user is not assigned to today.", outside.Note);

        var reading = Reading(roles, limited, units: new HashSet<Guid> { Squad });
        var inSquad = reading.Read(Agency, Holding(RoleNames.Officer), Permissions.CaseRead)!;
        Assert.True(inSquad.InEffect);
        Assert.Equal([Squad], inSquad.ThroughUnits);
        var limit = Assert.Single(reading.LimitsOf(Agency, ModuleCatalog.Find(ModuleCatalog.Cases)!));
        Assert.Equal(ModuleCatalog.Incidents, limit.Module.Key);
    }

    [Fact]
    public void Under_two_limits_the_user_must_be_in_both_and_the_one_they_are_outside_is_named()
    {
        var other = Guid.Parse("7c8d9e0f-1a2b-4c3d-8e4f-5a6b7c8d9e0f");
        var roles = new Dictionary<string, Dictionary<string, PermissionScope>>
        {
            // With incident.read, without which no case is read at all.
            [RoleNames.Officer] = Grants((Permissions.CaseRead, PermissionScope.Agency), (Permissions.IncidentRead, PermissionScope.Agency)),
        };
        var limited = new ModuleState { Limited = { [ModuleCatalog.Cases] = [Squad], [ModuleCatalog.Incidents] = [other] } };

        var read = Reading(roles, limited, units: new HashSet<Guid> { Squad }).Read(Agency, Holding(RoleNames.Officer), Permissions.CaseRead)!;

        Assert.False(read.InEffect);
        Assert.Equal("Cases needs Incidents, which is limited to units the user is not assigned to today.", read.Note);
        Assert.Empty(read.ThroughUnits);
    }

    [Fact]
    public void A_role_assigned_for_dates_is_a_source_with_its_days_beside_the_standing_one()
    {
        var reading = Reading(new()
        {
            [RoleNames.Officer] = Grants((Permissions.IncidentRead, PermissionScope.Own)),
            [RoleNames.Supervisor] = Grants((Permissions.IncidentRead, PermissionScope.Agency)),
        });
        var last = On.AddDays(9);
        var person = Holding(HeldRole.Standing(RoleNames.Officer), new HeldRole(RoleNames.Officer, On.AddDays(-2), last),
            new HeldRole(RoleNames.Supervisor, On.AddDays(1), last));

        var held = reading.Read(Agency, person, Permissions.IncidentRead)!;

        Assert.Equal([(RoleNames.Officer, (DateOnly?)null, (DateOnly?)null), (RoleNames.Officer, On.AddDays(-2), last)],
            held.FromRoles.Select(r => (r.Role, r.StartsOn, r.EndsOn)));
        var later = Assert.Single(held.LaterRoles);
        Assert.Equal((RoleNames.Supervisor, "agency", On.AddDays(1), last), (later.Role, later.Scope, later.StartsOn, later.EndsOn));
        // What starts tomorrow widens nothing today.
        Assert.Equal((PermissionScope.Own, true, PermissionScope.Own), (held.Scope, held.InEffect, held.EffectiveScope));
    }

    [Fact]
    public void A_permission_only_a_role_still_to_start_holds_is_listed_as_not_started_from_the_first_day_it_comes()
    {
        var reading = Reading(new()
        {
            [RoleNames.Officer] = Grants((Permissions.CitationRead, PermissionScope.Agency)),
            [RoleNames.Supervisor] = Grants((Permissions.IncidentRead, PermissionScope.Unit)),
            [RoleNames.Records] = Grants((Permissions.IncidentRead, PermissionScope.Agency)),
        });
        var person = Holding(HeldRole.Standing(RoleNames.Officer), new HeldRole(RoleNames.Supervisor, On.AddDays(3), null),
            new HeldRole(RoleNames.Records, On.AddDays(20), On.AddDays(30)));

        var held = reading.Read(Agency, person, Permissions.IncidentRead)!;

        Assert.Empty(held.FromRoles);
        Assert.Equal(2, held.LaterRoles.Count);
        Assert.Equal(PermissionScope.Agency, held.Scope);
        Assert.False(held.InEffect);
        Assert.Null(held.EffectiveScope);
        Assert.Equal(NotInEffectReasons.NotStarted, held.NotInEffect);
        Assert.Equal($"It comes with a role assigned from {On.AddDays(3):yyyy-MM-dd}.", held.Note);

        // One that is over is no source of anything.
        Assert.Null(reading.Read(Agency, Holding(new HeldRole(RoleNames.Records, On.AddDays(-9), On.AddDays(-1))), Permissions.IncidentRead));
    }

    [Fact]
    public void A_refusal_for_no_reason_it_knows_says_the_check_refused_it()
    {
        // The check is the authority: when it refuses and nothing explains it (the roles or modules changed during the read),
        // the read says so rather than claiming the permission reaches the user.
        var reading = Reading(new() { [RoleNames.Officer] = Grants((Permissions.IncidentRead, PermissionScope.Agency)) },
            new ModuleState { RefuseAll = true });

        var read = reading.Read(Agency, Holding(RoleNames.Officer), Permissions.IncidentRead)!;

        Assert.False(read.InEffect);
        Assert.Equal(NotInEffectReasons.Refused, read.NotInEffect);
    }

    /// <summary>Stored grants per role, checked as <c>AgencyRolePermissions</c> checks them: held, with what it needs, module allowing.</summary>
    private sealed class Roles(Dictionary<string, Dictionary<string, PermissionScope>> grants, IAgencyModules modules) : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role)
            => grants.TryGetValue(role, out var held) ? held.Keys.ToHashSet(StringComparer.Ordinal) : new HashSet<string>();

        public IReadOnlyDictionary<string, PermissionScope> GrantsFor(Guid agencyId, string role)
            => grants.TryGetValue(role, out var held) ? held : new Dictionary<string, PermissionScope>();

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
            => IsGranted(agencyId, Guid.Empty, permission, isInRole);

        public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole)
            => Held(permission, isInRole) && PermissionCatalog.Requires(permission).All(r => Held(r, isInRole))
               && modules.Allows(agencyId, userId, permission);

        private bool Held(string permission, Func<string, bool> isInRole) => grants.Any(g => isInRole(g.Key) && g.Value.ContainsKey(permission));

        public void Invalidate(Guid agencyId) { }
    }

    private sealed class ModuleState : IAgencyModules
    {
        public string[] Off { get; init; } = [];
        public Dictionary<string, HashSet<Guid>> Limited { get; } = new(StringComparer.Ordinal);
        public bool RefuseAll { get; init; }
        public Organization? Organization { get; set; }

        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => !Off.Contains(moduleKey);

        public bool IsEnabled(Guid agencyId, string moduleKey)
            => IsSwitchedOn(agencyId, moduleKey) && ModuleCatalog.DependenciesOf(moduleKey).All(d => IsSwitchedOn(agencyId, d));

        public bool Allows(Guid agencyId, string permission) => Allows(agencyId, Guid.Empty, permission);

        public bool Allows(Guid agencyId, Guid userId, string permission)
        {
            if (RefuseAll)
                return false;
            var module = ModuleCatalog.ForPermission(permission);
            if (module is null)
                return true;
            // As AgencyModules.Allows: the module's own limit and those of the modules it needs, the user in a listed unit of each.
            var place = Organization!.For(agencyId, userId).UnitsAndAncestors;
            return IsEnabled(agencyId, module.Key)
                   && new[] { module.Key }.Concat(ModuleCatalog.DependenciesOf(module.Key))
                       .All(key => LimitedTo(agencyId, key) is not { } units || units.Overlaps(place));
        }

        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => Limited.GetValueOrDefault(moduleKey);

        public void Invalidate(Guid agencyId) { }
    }

    private sealed class Organization(bool scopesByUnit, IReadOnlySet<Guid> units) : IUserOrganization
    {
        private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, On);

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
            => units.Count == 0
                ? UserOrganization.Unassigned(agencyId, userId, on)
                : new UserOrganization(agencyId, userId, on, units.First(), units, None, units, None, units, units);

        public DateOnly TodayIn(Guid agencyId) => On;

        public bool ScopesByUnit(Guid agencyId) => scopesByUnit;

        public void Invalidate(Guid agencyId) { }
    }
}

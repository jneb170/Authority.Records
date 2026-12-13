using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3R PR 3a: an agency's roles are its default roles, keyed by their code names, and its custom roles, keyed
/// <c>custom-</c> and twelve lower-case letters and digits (R1), so a custom key can never be a default key, <c>Super</c> or an
/// Identity role; and the defaults as roles became data are frozen for the rows saved before (R9).
/// </summary>
public sealed class AgencyRoleNamesTests
{
    [Theory]
    [InlineData("custom-abcdef123456", true)]
    [InlineData("custom-000000000000", true)]
    [InlineData("custom-ABCDEF123456", false)]
    [InlineData("custom-abcdef12345", false)]
    [InlineData("custom-abcdef1234567", false)]
    [InlineData("custom-abcdef-12345", false)]
    [InlineData("custom-abcdef123456\n", false)]
    [InlineData(" custom-abcdef123456", false)]
    [InlineData("Custom-abcdef123456", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_custom_key_is_custom_and_twelve_lower_case_letters_and_digits(string? key, bool isCustom)
        => Assert.Equal(isCustom, AgencyRoleNames.IsCustomKey(key));

    [Fact]
    public void No_default_key_nor_Super_is_a_custom_key_and_only_the_agency_roles_are_default_keys()
    {
        foreach (var role in RoleNames.All)
        {
            Assert.False(AgencyRoleNames.IsCustomKey(role), role);
            Assert.Equal(role != RoleNames.Super, AgencyRoleNames.IsDefaultKey(role));
            Assert.Equal(role != RoleNames.Super, AgencyRoleNames.IsRoleKey(role));
        }
        Assert.False(AgencyRoleNames.IsDefaultKey("officer"));
        Assert.True(AgencyRoleNames.IsRoleKey("custom-abcdef123456"));
    }

    [Fact]
    public void A_row_counts_by_its_default_key_or_as_a_well_formed_custom_role()
    {
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        Assert.True(AgencyRoleNames.Counts(AgencyRole.Create(jurisdiction, agency, RoleNames.Officer)));
        Assert.True(AgencyRoleNames.Counts(AgencyRole.CreateCustom(jurisdiction, agency, "custom-abcdef123456", "Reserve", null, null, [], null)));
        Assert.False(AgencyRoleNames.Counts(AgencyRole.Create(jurisdiction, agency, "Ghost")));
        Assert.False(AgencyRoleNames.Counts(AgencyRole.Create(jurisdiction, agency, "custom-abcdef123456")));
        Assert.False(AgencyRoleNames.Counts(AgencyRole.CreateCustom(jurisdiction, agency, "custom-x", "Odd", null, null, [], null)));
    }

    [Fact]
    public void The_name_shown_is_the_agencys_else_the_codes()
    {
        var row = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), RoleNames.Officer);
        Assert.Equal("Patrol officer", AgencyRoleNames.NameShown(RoleNames.Officer, null));
        Assert.Equal("Patrol officer", AgencyRoleNames.NameShown(RoleNames.Officer, row));
        row.Rename("Deputy", null);
        Assert.Equal("Deputy", AgencyRoleNames.NameShown(RoleNames.Officer, row));
    }

    [Fact]
    public void The_defaults_as_roles_became_data_are_frozen_for_every_agency_role_and_read_as_grants()
    {
        foreach (var role in RoleNames.Agency)
        {
            var frozen = RolePermissions.AsOfRoleEditor(role);
            Assert.NotEmpty(frozen);
            foreach (var (permission, scope) in PermissionScopes.Read(frozen))
            {
                Assert.True(Permissions.Agency.Contains(permission) || Permissions.Retired.Contains(permission), $"{role}: {permission}");
                Assert.Contains(scope, PermissionScopes.AllowedFor(permission));
            }
        }
        Assert.Empty(RolePermissions.AsOfRoleEditor(RoleNames.Super));
        Assert.Empty(RolePermissions.AsOfRoleEditor("custom-abcdef123456"));
    }

    [Fact]
    public void A_row_saved_before_roles_were_data_was_saved_against_the_frozen_defaults()
    {
        var officer = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), RoleNames.Officer);
        Assert.True(RoleGrants.DefaultsSeen(officer).SetEquals(RolePermissions.AsOfRoleEditor(RoleNames.Officer)));

        officer.SetPermissions(["incident.read"], ["incident.read", "records.route"], savedByEditor: true);
        Assert.True(RoleGrants.DefaultsSeen(officer).SetEquals(["incident.read", "records.route"]));

        var empty = AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-abcdef123456", "Volunteer", null, null, [], null);
        Assert.Empty(RoleGrants.DefaultsSeen(empty));
        Assert.Empty(RoleGrants.DefaultsOf(empty.RoleName, empty));
        Assert.Equal(RoleGrants.Defaults(RoleNames.Officer), RoleGrants.DefaultsOf(RoleNames.Officer, null));
    }
}

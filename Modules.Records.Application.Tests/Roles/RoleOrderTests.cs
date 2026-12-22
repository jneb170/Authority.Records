using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Roles;

/// <summary>The order of an agency's roles (<see cref="RoleOrder"/>, roadmap 3.11, D21): whose settings somebody with several gets.</summary>
public sealed class RoleOrderTests
{
    private const string Reserve = "custom-abcdef123456";
    private const string Cadet = "custom-zyxwvu654321";
    private static readonly SettingDefinition Setting = SettingsCatalog.Get(ConfigurationKeys.RoleOrder);

    [Fact]
    public void An_agency_that_chose_no_order_has_the_codes_then_its_own_roles_as_they_were_made() =>
        Assert.Equal([.. RoleNames.Agency, Cadet, Reserve], RoleOrder.Rank(null, [.. RoleNames.Agency, Cadet, Reserve]));

    [Fact]
    public void Roles_left_out_rank_after_those_named_and_one_that_is_not_active_is_passed_over()
    {
        var active = new[] { RoleNames.Admin, RoleNames.Supervisor, RoleNames.Officer, Cadet, Reserve };

        Assert.Equal([Reserve, RoleNames.Officer, RoleNames.Admin, RoleNames.Supervisor, Cadet],
            RoleOrder.Rank($"{Reserve},{RoleNames.Dispatcher},{RoleNames.Officer}", active));
    }

    [Theory]
    [InlineData("Officer,Admin", "Officer,Admin", null)]
    [InlineData(" Officer ; Admin ", "Officer,Admin", null)]
    [InlineData("custom-abcdef123456,Admin", "custom-abcdef123456,Admin", null)]
    [InlineData("", "", "at least one role")]
    [InlineData("officer", "officer", "not a role's key")]
    [InlineData("Super,Admin", "Super,Admin", "not a role's key")]
    [InlineData("Night shift", "Night shift", "not a role's key")]
    [InlineData("Admin,Officer,Admin", "Admin,Officer,Admin", "named twice")]
    public void Only_role_keys_each_named_once_are_an_order(string typed, string stored, string? refusal)
    {
        Assert.Equal(stored, Setting.Canonical(typed));
        if (refusal is null)
            Assert.Null(Setting.Validate(typed));
        else
            Assert.Contains(refusal, Setting.Validate(typed)!, StringComparison.Ordinal);
    }

    /// <summary>A list of roles is the same in any order everywhere else; here the order is the setting.</summary>
    [Fact]
    public void The_same_roles_in_another_order_are_another_value()
    {
        Assert.False(Setting.SameValue("Officer,Admin", "Admin,Officer"));
        Assert.True(Setting.SameValue("Officer, Admin", "Officer,Admin"));
        Assert.True(SettingsCatalog.Get(ConfigurationKeys.LockTakeoverRoles).SameValue("Supervisor,Admin", "Admin,Supervisor"));
        Assert.True(Setting.IsDefault(string.Join(",", RoleNames.Agency), StateProfile.Texas));
    }

    [Fact]
    public void Only_the_agencys_own_roles_may_be_ranked_and_a_file_keeps_those_it_has()
    {
        var roles = new Roles(Reserve);
        var context = new SettingContext(StateProfile.Texas, Guid.NewGuid(), roles);

        Assert.Null(Setting.Validate($"{Reserve},Admin", context));
        Assert.Contains($"{Cadet} is not a role of this agency", Setting.Validate($"{Reserve},{Cadet}", context)!, StringComparison.Ordinal);
        Assert.Equal($"Officer,{Reserve}", RoleOrder.KnownHere($"{Cadet},Officer,{Reserve}", roles, context.AgencyId));
        Assert.Null(RoleOrder.KnownHere(Cadet, roles, context.AgencyId));
    }

    private sealed class Roles(string custom) : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool HasRole(Guid agencyId, string role) => role == custom || RoleNames.Agency.Contains(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }
}

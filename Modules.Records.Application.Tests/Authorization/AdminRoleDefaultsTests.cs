using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, D37: nobody gives a role whose permissions they do not hold, and the agency administrator gives users
/// their roles. So the Admin role's defaults must hold every agency permission any other default role holds, except the
/// restricted-access ones (D27), or a new agency could not give its people their roles. A track that adds a permission
/// to another role adds it to Admin too, or to <see cref="RolePermissions.RestrictedAccess"/>.
/// </summary>
public sealed class AdminRoleDefaultsTests
{
    [Fact]
    public void Admin_holds_by_default_every_permission_another_role_does_but_restricted_access()
    {
        var admin = RolePermissions.For(RoleNames.Admin);
        var missing = RoleNames.Agency
            .Where(r => r != RoleNames.Admin)
            .SelectMany(r => RolePermissions.For(r).Select(p => (Role: r, Permission: p)))
            .Where(x => !admin.Contains(x.Permission) && !RolePermissions.RestrictedAccess.Contains(x.Permission))
            .Select(x => $"{x.Permission} ({x.Role})")
            .Distinct()
            .ToList();

        Assert.True(missing.Count == 0,
            "The Admin role must hold, by default, every agency permission another default role holds, or mark it restricted "
            + "access (RolePermissions.RestrictedAccess): " + string.Join(", ", missing));
    }

    [Fact]
    public void Admin_holds_no_restricted_access_permission_by_default()
    {
        Assert.Empty(RolePermissions.For(RoleNames.Admin).Where(RolePermissions.RestrictedAccess.Contains));
        Assert.All(RolePermissions.RestrictedAccess, p => Assert.Contains(p, Permissions.Agency));
    }
}

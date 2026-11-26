using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Infrastructure;

/// <summary>An agency that never changed a role: every role holds its default from <see cref="RolePermissions"/>.</summary>
internal sealed class DefaultAgencyRoles : IAgencyRolePermissions
{
    public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

    public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole) => IsGranted(agencyId, permission, isInRole);


    public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
        => RolePermissions.IsGranted(permission, isInRole);

    public void Invalidate(Guid agencyId) { }
}

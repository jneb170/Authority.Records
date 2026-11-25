using Microsoft.AspNetCore.Authorization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.UI.Authorization;

/// <summary>Met when the user holds any one of <see cref="AnyOf"/> in their active agency.</summary>
public sealed record PermissionRequirement(IReadOnlyList<string> AnyOf) : IAuthorizationRequirement;

/// <summary>
/// Decides <see cref="PermissionRequirement"/> with <see cref="IAgencyRolePermissions"/> for the active agency, the
/// same answer the request guard gets from <c>ICurrentUserContext.HasPermission</c>, so a page or link is offered
/// exactly when the server will serve it (roadmap 1.3). Scoped: in a circuit it sees the circuit's active agency.
/// </summary>
public sealed class PermissionAuthorizationHandler(IAgencyRolePermissions rolePermissions, ITenantProvider tenant)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var agencyId = AgencyId();
            if (requirement.AnyOf.Any(p => rolePermissions.IsGranted(agencyId, p, context.User.IsInRole)))
                context.Succeed(requirement);
        }
        return Task.CompletedTask;
    }

    // HttpTenantProvider throws for a user with no agency claim (Super); such a user holds only default permissions.
    private Guid AgencyId()
    {
        try
        {
            return tenant.GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }
}

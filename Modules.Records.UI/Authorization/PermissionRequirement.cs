using Microsoft.AspNetCore.Authorization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Authorization;

/// <summary>Met when the user holds any one of <see cref="AnyOf"/> in their active agency.</summary>
public sealed record PermissionRequirement(IReadOnlyList<string> AnyOf) : IAuthorizationRequirement;

/// <summary>
/// Decides <see cref="PermissionRequirement"/> with <see cref="IAgencyRolePermissions"/> for the active agency, the
/// same answer the request guard gets from <c>ICurrentUserContext.HasPermission</c>, so a page or link is offered
/// exactly when the server will serve it (roadmap 1.3). Scoped: in a circuit it sees the circuit's active agency.
/// </summary>
/// <remarks>
/// The router authorizes a page before the layout has loaded the active agency, and until then the tenant
/// provider answers with the user's primary agency. Each agency tailors its roles, so the handler loads the active
/// agency first; where that cannot happen yet (an HTTP request before any component has rendered), the primary
/// agency is used, as it is for that request's data.
/// </remarks>
public sealed class PermissionAuthorizationHandler(
    IAgencyRolePermissions rolePermissions,
    ITenantProvider tenant,
    IActiveAgencyContext? activeAgency = null)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
            return;

        await EnsureActiveAgencyLoadedAsync();
        var agencyId = AgencyId();
        var userId = Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;
        var homeAgencyId = BlazorCurrentUserContext.HomeAgencyOf(context.User);
        if (requirement.AnyOf.Any(p => rolePermissions.IsGrantedToUser(agencyId, homeAgencyId, userId, p, context.User.IsInRole)))
            context.Succeed(requirement);
    }

    private async Task EnsureActiveAgencyLoadedAsync()
    {
        if (activeAgency is null || activeAgency.HasLoaded)
            return;

        try
        {
            await activeAgency.EnsureLoadedAsync();
        }
        catch (InvalidOperationException)
        {
            // The authentication state is not set yet: authorization middleware on a plain HTTP request.
        }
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

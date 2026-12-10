using Microsoft.AspNetCore.Authorization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Authorization;

/// <summary>Met when the user holds any one of <see cref="AnyOf"/> in their active agency.</summary>
public sealed record PermissionRequirement(IReadOnlyList<string> AnyOf) : IAuthorizationRequirement;

/// <summary>
/// Decides <see cref="PermissionRequirement"/> with <see cref="IAgencyRolePermissions"/> for the active agency by
/// <see cref="ActiveAgencyPermissions"/>, the same answer the request guard gets from
/// <c>ICurrentUserContext.HasPermission</c> and the API gives, so a page or link is offered exactly when the server will
/// serve it (roadmap 1.3; classic B0, D10). Scoped: in a circuit it sees the circuit's active agency.
/// </summary>
/// <remarks>
/// The router authorizes a page before the layout has loaded the active agency. Each agency tailors its roles, so the
/// handler loads the active agency first: on an HTTP request, the agency <c>SessionStateMiddleware</c> resolved for it;
/// in a circuit, the session's (classic B0, D19). Where the context cannot load, the tenant provider's answer is used, as
/// it is for the request's data. A session that works in no agency (<see cref="Guid.Empty"/>) holds no agency-level
/// permission there unless the account has no home agency either.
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
        if (requirement.AnyOf.Any(p => ActiveAgencyPermissions.IsGranted(rolePermissions, agencyId, homeAgencyId, userId, p, context.User.IsInRole)))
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
            // The authentication state is not set yet: the tenant provider's answer applies.
        }
    }

    // HttpTenantProvider throws for a request with no ActiveAgencyFeature (a Super user's, which has no home agency and so
    // holds only default permissions); any other user it leaves in no agency holds only jurisdiction-level ones.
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

using System.Security.Claims;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.UI.Api.Systems;

/// <summary>The outside system whose key let this request in, on the systems routes only; null everywhere else.</summary>
public sealed class HttpInterfaceCaller(IHttpContextAccessor accessor) : IInterfaceCaller
{
    public InterfaceCall? Call =>
        ApiRoutes.IsSystemsRequest(accessor.HttpContext) ? accessor.HttpContext!.Features.Get<InterfaceCall>() : null;
}

/// <summary>
/// The tenant of a request on the systems routes (roadmap 1G.0, D25): the jurisdiction and agency of the key's connection and
/// nothing else, never a claim, a header or anything the call said. There is no user to give. Before the key has been
/// accepted there is no agency either, and a query then finds nothing (<see cref="WorksForOneAgency"/>).
/// </summary>
public sealed class SystemsTenantProvider(IInterfaceCaller caller) : ITenantProvider
{
    public Guid GetJurisdictionId() => Call.JurisdictionId;

    public Guid GetAgencyId() => Call.AgencyId;

    public Guid GetUserId() => throw new InvalidOperationException("A call from an outside system has no user.");

    /// <summary>Always: without a user, a query would otherwise read as background work, across the jurisdiction.</summary>
    public bool WorksForOneAgency => true;

    public void SetJurisdictionId(Guid jurisdictionId)
    {
        if (jurisdictionId != Call.JurisdictionId)
            throw new InvalidOperationException("A call from an outside system works in its key's jurisdiction only.");
    }

    private InterfaceCall Call =>
        caller.Call ?? throw new InvalidOperationException("The call has no agency: its key has not been accepted.");
}

/// <summary>
/// The "user" of a request on the systems routes: nobody, holding no role and no permission, so nothing but a request marked
/// for outside systems can run (<see cref="InterfaceCallerRequestAttribute"/>).
/// </summary>
public sealed class SystemsCurrentUserContext : ICurrentUserContext
{
    public bool IsInRole(string roleName) => false;
    public bool HasPermission(string permission) => false;
    public PermissionScope? ScopeOf(string permission) => null;
    public bool IsDemoUser => false;
    public bool IsSharedDemoAccount => false;
    public ClaimsPrincipal? BrowserUser => null;
}

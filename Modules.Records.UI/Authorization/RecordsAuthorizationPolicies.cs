using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Modules.Records.UI.Authorization;

/// <summary>
/// Registers authorization for the UI host. Every policy is a permission name, resolved by
/// <see cref="PermissionPolicyProvider"/> and decided by <see cref="PermissionAuthorizationHandler"/> against the
/// active agency's roles, as the MediatR requests are (roadmap 1.3), so a guarded page admits exactly the users the
/// server will serve.
/// </summary>
public static class RecordsAuthorizationPolicies
{
    public static void RegisterPolicies(IServiceCollection services)
    {
        services.AddAuthorization();
        services.Replace(ServiceDescriptor.Singleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>());
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

        // A refused page says why: its module is switched off, it is not found, or the role lacks it (PageRefusal).
        services.AddScoped<PageRefusalExplainer>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, PageRefusalResultHandler>();

        // Each refusal of a signed-in user is a Denied row in the audit trail (roadmap 1.4 PR 4c, CJIS AU-2).
        services.AddScoped<Services.Audit.PageRefusalAuditRecorder>();
    }
}

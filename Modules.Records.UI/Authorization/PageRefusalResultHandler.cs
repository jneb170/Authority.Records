using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Modules.Records.UI.Api;
using Modules.Records.UI.Pages.Account;

namespace Modules.Records.UI.Authorization;

/// <summary>
/// A full page load refused by a page's permission policy (roadmap 1.3). The default answer redirects every refusal
/// to the access-denied page and its role message. Here a page of a module the agency switched off redirects to that
/// page with the module named, so it says "{Module} is switched off for this agency"; a page of a record type the user
/// cannot read at all answers 404, which the status code pages show as the app's not-found page. Other refusals, the
/// API and signed-out visitors keep the default. The interactive router decides the same way (Components/PageNotAuthorized).
/// </summary>
public sealed class PageRefusalResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden
            && !ApiRoutes.IsApiRequest(context)
            && context.User.Identity?.IsAuthenticated == true
            && authorizeResult.AuthorizationFailure is { } failure
            && context.RequestServices.GetService<PageRefusalExplainer>() is { } explainer)
        {
            var refused = failure.FailedRequirements.OfType<PermissionRequirement>()
                .Select(r => PermissionPolicyProvider.AnyOf([.. r.AnyOf]))
                .ToList();
            var refusal = refused.Count == 0 ? PageRefusal.Role : await explainer.ExplainAsync(refused);
            switch (refusal.Kind)
            {
                case PageRefusalKind.ModuleSwitchedOff:
                    context.Response.Redirect(AccessDeniedModel.ModuleSwitchedOffPath(refusal.Module!.Key));
                    return;
                case PageRefusalKind.NotFound:
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
            }
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}

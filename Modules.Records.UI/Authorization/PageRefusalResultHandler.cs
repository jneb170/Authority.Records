using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Modules.Records.UI.Api;
using Modules.Records.UI.Pages.Account;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Authorization;

/// <summary>
/// A full page load refused by a page's permission policy (roadmap 1.3). The default answer redirects every refusal
/// to the access-denied page and its role message. Here a page of a module the agency switched off redirects to that
/// page with the module named, so it says "{Module} is switched off for this agency"; a page of a record type the user
/// cannot read at all answers 404, which the status code pages show as the app's not-found page. Other refusals, the
/// API and signed-out visitors keep the default. The interactive router decides the same way (Components/PageNotAuthorized).
/// </summary>
/// <remarks>
/// Every refusal of a signed-in user by a permission policy, a page's, a Razor Page's or an endpoint's, is also written to
/// the audit trail as a <c>Denied</c> row before it is answered (<see cref="PageRefusalAuditRecorder"/>; roadmap 1.4 PR
/// 4c, CJIS AU-2): it is decided before any MediatR request runs, so the pipeline never sees it. The API's routes ask
/// only for a signed-in user and leave permissions to their requests, whose rows the pipeline writes. A session refused
/// for want of a second factor is the sign-in's to record (<c>SecondFactorRequired</c>), not this handler's.
/// </remarks>
public sealed class PageRefusalResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden && context.User.Identity?.IsAuthenticated == true)
        {
            var refused = authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<PermissionRequirement>()
                .Select(r => PermissionPolicyProvider.AnyOf([.. r.AnyOf]))
                .ToList() ?? [];
            PageRefusal? refusal = null;
            try
            {
                if (!ApiRoutes.IsApiRequest(context)
                    && authorizeResult.AuthorizationFailure is not null
                    && context.RequestServices.GetService<PageRefusalExplainer>() is { } explainer)
                {
                    refusal = refused.Count == 0 ? PageRefusal.Role : await explainer.ExplainAsync(refused);
                }
            }
            finally
            {
                // Recorded even when the explanation fails: the attempt was refused either way, its reason then unknown.
                if (context.RequestServices.GetService<PageRefusalAuditRecorder>() is { } recorder)
                {
                    // What the page needs, as the router's refusal names it (every policy on the page).
                    await recorder.RecordAsync(
                        PageRefusalAuditRecorder.TargetOf(context),
                        policy.Requirements.OfType<PermissionRequirement>().Select(r => PermissionPolicyProvider.AnyOf([.. r.AnyOf])),
                        refusal?.Kind,
                        PageRefusalAuditRecorder.RouteValuesOf(context),
                        changes: !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)),
                        // A page refused as not found answers 404 and stays on its address, which the circuit routes again;
                        // every other refusal is answered elsewhere.
                        circuitFollows: refusal?.Kind == PageRefusalKind.NotFound);
                }
            }

            switch (refusal?.Kind)
            {
                case PageRefusalKind.ModuleSwitchedOff:
                    context.Response.Redirect(AccessDeniedModel.ModuleSwitchedOffPath(refusal!.Module!.Key));
                    return;
                case PageRefusalKind.NotFound:
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
            }
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}

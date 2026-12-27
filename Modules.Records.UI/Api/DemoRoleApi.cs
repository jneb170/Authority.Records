using System.Security.Claims;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Api;

/// <summary>A role a visitor may take in the public demo (<see cref="DemoVisitorRole"/>).</summary>
/// <param name="Key">What the demo's sign-in form and <c>PUT /api/v1/auth/demo-role</c> send.</param>
/// <param name="Name">What people read, such as "Patrol officer".</param>
/// <param name="Description">One line on what the role does.</param>
public sealed record DemoRoleResponse(string Key, string Name, string Description)
{
    internal static IReadOnlyList<DemoRoleResponse> Of(IEnumerable<DemoVisitorRole> roles) =>
        [.. roles.Select(r => new DemoRoleResponse(r.Key, r.Name, r.Description))];
}

/// <summary>The role a demo visitor changes to: a <see cref="DemoRoleResponse.Key"/> from <c>GET /api/v1/auth/options</c>.</summary>
public sealed record DemoRoleRequest(string? Role);

/// <summary>A demo visitor's change of role. <see cref="DemoEntry"/> holds every rule; this only answers.</summary>
internal static class DemoRoleApi
{
    public const string Description =
        "For a visitor of the public demo only: signs them in to their own account for one of demoRoles from GET /auth/options, made " +
        "the first time they take it, and ends the session they had; the new one ends when that one would have. A role's account keeps its drafts, so changing back finds them. " +
        "Answers /me for the new session. Fetch the antiforgery token again afterwards. 400 validation for any other role. 404 " +
        "not-found for anybody but a demo visitor, and where the server offers no choice. 409 demo-role-unavailable while another " +
        "request makes that account, or when it may not sign in. 429 demo-limit once the hour's visitor accounts are used up: the " +
        "visitor keeps the role they have. 429 rate-limited after too many refusals from the client's address. Changing to the " +
        "role already held does nothing.";

    public static async Task<IResult> ChangeAsync(
        DemoRoleRequest request, HttpContext http, ClaimsPrincipal user, DemoEntry demo, SignInThrottle throttle,
        Func<ApplicationUser?, Task<CurrentUserResponse>> describe)
    {
        // Not the request's token: once an account is being made, a client that goes away does not stop it halfway.
        var result = await demo.ChangeRoleAsync(user, request.Role, CancellationToken.None);
        if (result.Outcome is DemoEntryOutcome.Entered or DemoEntryOutcome.AlreadyInRole)
            return TypedResults.Ok(await describe(result.Account));

        // Each refusal is an audit row, so they are bounded as the demo button's are (roadmap 1.5 PR 7a, D17).
        using (var refusal = throttle.Begin(http, SignInTryKind.SignIn, account: null))
        {
            if (refusal.IsRefused)
                return SignInTryRefusal.Problem(http, refusal);
        }
        await demo.RecordRefusalAsync(result, DemoEntry.ChangeRoleStep, user);
        return result.Outcome switch
        {
            DemoEntryOutcome.UnknownRole => ApiProblems.Invalid(nameof(DemoRoleRequest.Role), "The demo does not offer that role."),
            DemoEntryOutcome.Full => ApiProblems.Problem(StatusCodes.Status429TooManyRequests, ApiProblems.DemoLimitCode, "Demo limit reached",
                "The demo makes a limited number of visitor accounts each hour, and they are used up. You keep the role you have. Try again later."),
            DemoEntryOutcome.NotOffered => ApiProblems.NotFound("demo role", "account"),
            _ => ApiProblems.Problem(StatusCodes.Status409Conflict, ApiProblems.DemoRoleUnavailableCode, "Role not ready",
                "That role could not be opened now, so you keep the one you have. Try again in a moment."),
        };
    }
}

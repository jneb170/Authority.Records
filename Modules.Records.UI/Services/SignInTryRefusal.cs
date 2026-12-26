using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Services;

/// <summary>
/// The answer to a try <see cref="SignInThrottle"/> refused (roadmap 1.5 PR 7a, D17): 429 with <c>Retry-After</c>, and one sentence for
/// both limits, so it says nothing about the account typed; another when the only thing in its way was how many were being checked at
/// that moment. Not the account lockout, whose message sends the user to an administrator: this one passes by itself.
/// </summary>
public static class SignInTryRefusal
{
    public static string Message(SignInTry attempt) =>
        (attempt.IsAtOnce ? "Too many tries from this network are being checked at this moment." : "Too many wrong tries have come from this network in the last minute.") +
        $" Wait {Wait(attempt)}, then try again. " +
        "This try was not checked, and it does not count toward locking an account.";

    private static string Wait(SignInTry attempt) =>
        SignInThrottle.Seconds(attempt.RetryAfter) is var seconds && seconds == 1 ? "1 second" : $"{seconds} seconds";

    /// <summary>
    /// Makes <paramref name="page"/>'s answer the refusal: the status, the header, and the sentence in place of any other message. The
    /// page then shows itself as it does for a wrong password.
    /// </summary>
    public static void Refuse(this PageModel page, SignInTry attempt)
    {
        SetStatus(page.HttpContext, attempt);
        page.ModelState.Clear();
        page.ModelState.AddModelError(string.Empty, Message(attempt));
    }

    /// <summary>
    /// Gives a re-authentication's try back unless it was wrong: it was right, or nothing was checked because the password or the code
    /// was still missing. One that ended the session, or came to one that cannot be unlocked, stays counted.
    /// </summary>
    public static void GiveBackUnlessWrong(this SignInTry attempt, ReauthenticationOutcome outcome)
    {
        if (outcome is ReauthenticationOutcome.Unlocked or ReauthenticationOutcome.Reauthenticated
            or ReauthenticationOutcome.PasswordMissing or ReauthenticationOutcome.CodeRequired)
            attempt.GiveBack();
    }

    /// <summary>The API's answer: the problem its own sign-in limit gives, with the sentence.</summary>
    public static IResult Problem(HttpContext http, SignInTry attempt)
    {
        SetStatus(http, attempt);
        return ApiProblems.Problem(StatusCodes.Status429TooManyRequests, ApiProblems.RateLimitedCode, "Too many tries", Message(attempt));
    }

    private static void SetStatus(HttpContext http, SignInTry attempt)
    {
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers.RetryAfter = SignInThrottle.Seconds(attempt.RetryAfter).ToString(CultureInfo.InvariantCulture);
    }
}

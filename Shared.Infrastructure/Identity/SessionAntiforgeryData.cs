using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Binds each antiforgery token to the session it was issued in (roadmap 1.5, D22; CJIS IA-5 o (1) m and SC-23): a token
/// from another session, even the same user's, is refused. Before sign-in the session is empty, as the token is.
/// </summary>
/// <remarks>
/// Antiforgery already binds a token to the signed-in user; this adds the session's <c>sid</c>. A client fetches a new
/// token after signing in or out (the React shell drops its token on both, and retries once after a refusal for the same
/// user).
/// </remarks>
public sealed class SessionAntiforgeryData : IAntiforgeryAdditionalDataProvider
{
    public string GetAdditionalData(HttpContext context) => SessionOf(context);

    public bool ValidateAdditionalData(HttpContext context, string additionalData) =>
        string.Equals(additionalData ?? string.Empty, SessionOf(context), StringComparison.Ordinal);

    private static string SessionOf(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirst(AuditClaims.SessionId)?.Value ?? string.Empty
            : string.Empty;
}

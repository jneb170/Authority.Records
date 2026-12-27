using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Writes the audit trail's <see cref="AuditCategories.Authentication"/> rows (roadmap 1.4, D13, CJIS AU-2 c (1)):
/// each sign-in, refused attempt, second step, re-issued session and sign-out, with where it came from and the session
/// it issued or ended. Used by <see cref="AuditingSignInManager"/>, and by the API's sign-in endpoint for the
/// refusals it decides itself.
/// </summary>
/// <remarks>
/// <para>
/// A row that issues a session is written before the session is: if it cannot be written, the sign-in is refused with
/// <see cref="AuditUnavailableException"/>, because a session with no record of how it began is the unlogged log-on
/// CJIS AU-2 forbids. Any other row that cannot be written is logged as an error and the attempt goes on as it would
/// have: a refusal stays a refusal, and a sign-out still signs out.
/// </para>
/// <para>
/// A row takes the account's agency and jurisdiction (D19). A Super account, an unknown user name and an account with
/// no agency are written with neither.
/// </para>
/// <para>
/// The accounts it reads (whether an account is Super, whether an e-mail domain is one an account uses) come from an
/// accounts context of their own for each call (<see cref="AccountsContextLease"/>; roadmap 1.4 PR 4c, #338), never
/// the scope's, so whatever holds the recorder shares no context with the scope's other requests.
/// </para>
/// </remarks>
public sealed partial class SignInAuditRecorder(
    IAuditWriter writer,
    IAuditOrigin origin,
    IServiceScopeFactory scopes,
    IAuditIdentifierTokenizer tokenizer,
    ILogger<SignInAuditRecorder> logger)
{
    /// <summary>How much of a user name no account has is tokenized.</summary>
    public const int MaxAttemptedNameLength = 64;

    /// <summary>A new session id: 128 random bits, as 32 hexadecimal digits.</summary>
    public static string NewSessionId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Records a row about <paramref name="user"/>, attributed to the account's own agency.</summary>
    /// <param name="noticeVersion">The logon notice this step acknowledged (roadmap 1.5 PR 4, <see cref="LogonNotice.Version"/>), kept in the row's payload.</param>
    public async Task RecordAsync(
        string action, string step, ApplicationUser user, string message, string? sessionId = null, bool issuesSession = false,
        string? noticeVersion = null)
    {
        var attribution = await AttributionAsync(user);
        await RecordAsync(action, step, user, attribution, message, sessionId, issuesSession, noticeVersion);
    }

    /// <summary>Records a row about <paramref name="user"/>, with the attribution <see cref="AttributionAsync"/> already gave.</summary>
    public Task RecordAsync(
        string action, string step, ApplicationUser user, (Guid Jurisdiction, Guid Agency)? attribution, string message,
        string? sessionId, bool issuesSession, string? noticeVersion = null)
    {
        var entry = Entry(action, step, message, Guid.TryParse(user.Id, out var id) ? id : null, attribution, sessionId);
        if (noticeVersion is not null)
            entry = entry with { Payload = JsonSerializer.Serialize(new { noticeVersion }) };
        return WriteAsync(entry, issuesSession);
    }

    /// <summary>
    /// Records a row about a session, from its server-side row: the session's user's, with its <c>sid</c>, in the agency chain
    /// its sign-in used. For the sweeper (roadmap 1.5) that is an exception to 1.4 D19's <c>access:system</c>, because the
    /// agency's security officer must see it; for the lock, unlock and re-authentication rows (PR 3a) it is the owner's
    /// answer on #655: the sign-in agency's chain, whatever agency the session works in. The origin is the work's.
    /// </summary>
    /// <param name="required">
    /// The row restores access (<see cref="AuthenticationActions.SessionUnlocked"/>, <see cref="AuthenticationActions.Reauthenticated"/>,
    /// D21): if it cannot be written, this throws <see cref="AuditUnavailableException"/> and the caller restores nothing.
    /// </param>
    public Task RecordAsync(string action, string step, SessionState session, string message, bool required = false)
    {
        var attribution = session is { AgencyId: { } agency, JurisdictionId: { } jurisdiction } && agency != Guid.Empty && jurisdiction != Guid.Empty
            ? (jurisdiction, agency)
            : ((Guid, Guid)?)null;
        var userId = Guid.TryParse(session.UserId, out var id) ? id : (Guid?)null;
        return WriteAsync(Entry(action, step, message, userId, attribution, session.Id), required);
    }

    /// <summary>Records a row about a signed-in principal (a sign-out), attributed to the agency its claims carry.</summary>
    public Task RecordAsync(string action, string step, ClaimsPrincipal principal, string message)
    {
        var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
        var jurisdiction = Guid.TryParse(principal.FindFirstValue("jurisdiction"), out var j) ? j : (Guid?)null;
        var agency = Guid.TryParse(principal.FindFirstValue("agency"), out var a) ? a : (Guid?)null;
        var attribution = agency is { } agencyId && agencyId != Guid.Empty && jurisdiction is { } jurisdictionId
            ? (jurisdictionId, agencyId)
            : ((Guid, Guid)?)null;
        return WriteAsync(Entry(action, step, message, userId, attribution, principal.FindFirstValue(AuditClaims.SessionId)), required: false);
    }

    /// <summary>
    /// Records a row about where <paramref name="principal"/>'s session works (classic B0, D5, D8), in the agency
    /// <paramref name="attribution"/> names rather than the one its claims carry, with the agencies it is about as its
    /// subjects. When <paramref name="required"/>, a row that cannot be written throws <see cref="AuditUnavailableException"/>,
    /// so the caller changes nothing: a switch of agency with no record of it does not happen.
    /// </summary>
    public Task RecordSessionAgencyAsync(
        string action, string step, ClaimsPrincipal principal, (Guid Jurisdiction, Guid Agency)? attribution, string message,
        IReadOnlyList<AuditSubject> subjects, string payload, bool required)
    {
        var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : (Guid?)null;
        var entry = Entry(action, step, message, userId, attribution, principal.FindFirstValue(AuditClaims.SessionId)) with
        {
            Subjects = subjects,
            Payload = payload,
        };
        return WriteAsync(entry, required);
    }

    /// <summary>
    /// Records an attempt with no account behind it: a user name no account has, or an expired second step. The name
    /// typed is never kept as it is, because it is often a password typed in the wrong box: only its keyed token, made with
    /// the user-name key that no lookup holds (D11, PR 5b), and, when it reads as an e-mail address, its domain.
    /// </summary>
    public async Task RecordAnonymousAsync(string action, string step, string message, string? attemptedName = null)
    {
        var payload = "{}";
        if (!string.IsNullOrWhiteSpace(attemptedName))
        {
            var name = Truncate(attemptedName.Trim(), MaxAttemptedNameLength);
            payload = JsonSerializer.Serialize(new
            {
                attemptedUserName = AttemptedNameToken(name),
                attemptedDomain = await KnownDomainAsync(name),
            });
        }
        await WriteAsync(Entry(action, step, message, userId: null, attribution: null, sessionId: null) with { Payload = payload }, required: false);
    }

    /// <summary>
    /// The typed name's token under the user-name key. A key that cannot be had throws (never the name); the row is then
    /// written with the name only as "provided", so a refused sign-in is still recorded and still answered as refused.
    /// </summary>
    private string AttemptedNameToken(string name)
    {
        try
        {
            return tokenizer.Tokenize(AuditIdentifier.UserName, name.ToLowerInvariant()) ?? AuditCriteria.Provided;
        }
        catch (Exception exception)
        {
            // Not the exception itself: its message could quote what it failed on. Its type is enough to find the cause.
            logger.LogError("Could not tokenize a sign-in attempt's user name ({Error}); it is recorded as provided.", exception.GetType().Name);
            return AuditCriteria.Provided;
        }
    }

    /// <summary>
    /// The typed name's e-mail domain, only when an account's e-mail address uses it: then it says which agency's staff
    /// were tried. "Tr0ub4dor@Horse.Staple" reads as an address, but no account is at horse.staple, so nothing is kept.
    /// </summary>
    private async Task<string?> KnownDomainAsync(string name)
    {
        var at = name.LastIndexOf('@');
        if (at <= 0 || !EmailDomain().IsMatch(name[(at + 1)..]))
            return null;

        var domain = name[(at + 1)..];
        var suffix = "@" + domain.ToUpperInvariant();
        try
        {
            await using var accounts = AccountsContextLease.Create(scopes);
            return await accounts.Context.Users.AnyAsync(u => u.NormalizedEmail != null && u.NormalizedEmail.EndsWith(suffix))
                ? domain.ToLowerInvariant()
                : null;
        }
        catch (Exception exception)
        {
            // The domain is a convenience; the row is written without it.
            logger.LogWarning(exception, "Could not check a sign-in attempt's domain.");
            return null;
        }
    }

    /// <summary>A host name of at least two labels, as an e-mail domain is; "P@ssw0rd!" has none.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex EmailDomain();

    private AuditAccessEntry Entry(
        string action, string step, string message, Guid? userId, (Guid Jurisdiction, Guid Agency)? attribution, string? sessionId)
    {
        var refused = action is AuthenticationActions.SignInFailed or AuthenticationActions.LockedOut
            or AuthenticationActions.NotAllowed or AuthenticationActions.SecondFactorFailed
            or AuthenticationActions.SecondFactorNotEnrolled or AuthenticationActions.ActiveAgencyRefused
            or AuthenticationActions.PasswordChangeRequired or AuthenticationActions.NoticeNotAcknowledged
            or AuthenticationActions.ReauthenticationRequired;
        var failed = action is AuthenticationActions.ActiveAgencyNotChanged or AuthenticationActions.ReauthenticationNotApplied
            or AuthenticationActions.AuthenticatorNotChanged;
        return new AuditAccessEntry
        {
            Category = AuditCategories.Authentication,
            ActionType = action,
            EventType = step,
            Outcome = refused ? AuditOutcomes.Denied : failed ? AuditOutcomes.Failed : AuditOutcomes.Succeeded,
            Severity = refused || failed || action == AuthenticationActions.SessionRevoked ? "Warning" : "Information",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = attribution?.Jurisdiction,
            AgencyId = attribution?.Agency,
            UserId = userId,
            Source = origin.Source,
            ClientAddress = origin.ClientAddress,
            SessionId = sessionId,
            Message = message,
        };
    }

    /// <summary>
    /// The agency a row about <paramref name="user"/> goes to: the account's own agency and its jurisdiction, or none for an
    /// account in no agency or a Super account (D19).
    /// </summary>
    public async Task<(Guid Jurisdiction, Guid Agency)?> AttributionAsync(ApplicationUser user)
    {
        if (user.AgencyId == Guid.Empty || user.JurisdictionId == Guid.Empty)
            return null;
        // Super belongs to no agency (D19), as its claims say (RecordsUserClaimsPrincipalFactory).
        await using var accounts = AccountsContextLease.Create(scopes);
        return await accounts.Users.IsInRoleAsync(user, RoleNames.Super) ? null : (user.JurisdictionId, user.AgencyId);
    }

    /// <param name="required">
    /// The row issues a session, or moves one to another agency: if it cannot be written, the caller must not go on, so this
    /// throws <see cref="AuditUnavailableException"/>.
    /// </param>
    private async Task WriteAsync(AuditAccessEntry entry, bool required)
    {
        try
        {
            // The behavior's bound, and not the request's token: a client that goes away does not skip its row.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await writer.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception) when (required)
        {
            logger.LogError(exception, "The audit row for {Action} could not be written, so what it records did not take effect.",
                entry.ActionType);
            throw new AuditUnavailableException(exception);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The audit row for {Action} could not be written.", entry.ActionType);
        }
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}

using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Identity;

/// <summary>How a switch of agency ended (<see cref="ActiveAgencySwitcher.SwitchAsync"/>).</summary>
public enum ActiveAgencySwitchOutcome
{
    /// <summary>The session works in the agency asked for now; both rows were written first.</summary>
    Switched,

    /// <summary>The session was already in the agency asked for: nothing was written.</summary>
    AlreadyActive,

    /// <summary>The account may not work in the agency asked for (or it names none); one refusal row was written.</summary>
    Refused,

    /// <summary>The session had ended, or the principal names no session of its own: nothing changed.</summary>
    SessionEnded,
}

/// <summary>The outcome of a switch, and the agency the session works in after it with the agencies it may switch to.</summary>
public sealed record ActiveAgencySwitchResult(ActiveAgencySwitchOutcome Outcome, ActiveAgencyFeature Active);

/// <summary>
/// Where a signed-in session works (classic B0): the request's agency, checked against the account's agencies on every
/// request (D4, D5), and the one way to move the session to another of them (D6 to D8), used by
/// <c>PUT /api/v1/auth/active-agency</c> and, from B0a2, by the classic header.
/// </summary>
/// <remarks>
/// <para>
/// A switch reads the account's agencies from the database, not the session store's copy, so an agency the account has
/// just left is refused at once. It records the move in both agencies before the session moves (D8): if either row
/// cannot be written, <see cref="AuditUnavailableException"/> leaves the session where it was.
/// </para>
/// <para>
/// A Super user works in no agency (D15): it gets no answer, and a switch is refused like any other. A jurisdiction
/// administrator, whose account has no agency of its own, works in the first agency it may by name.
/// </para>
/// </remarks>
public sealed class ActiveAgencySwitcher(ISessionStore sessions, SignInAuditRecorder audit, IServiceScopeFactory scopes)
{
    /// <summary>The <c>EventType</c> of the switch's rows.</summary>
    public const string SwitchStep = "ActiveAgencySwitch";

    /// <summary>
    /// The agency <paramref name="principal"/>'s request works in, from its open <paramref name="session"/>: null for a
    /// principal that works in no agency (Super). A stored choice the account may no longer work in is put back to none,
    /// and the one request that put it back writes its <see cref="AuthenticationActions.ActiveAgencyReset"/> row (D5).
    /// </summary>
    /// <param name="step">Names the check in the row it writes.</param>
    public async Task<ActiveAgencyFeature?> ResolveAsync(ClaimsPrincipal principal, SessionState session, string step)
    {
        if (!WorksInAnAgency(principal))
            return null;

        var active = new ActiveAgencyFeature(ActiveAgency.Resolve(session), session.UsableAgencies);
        if (session.ActiveAgencyId is { } stale && stale != active.AgencyId
            // Not the request's token: a client that goes away does not leave the stale choice stored.
            && await sessions.ClearActiveAgencyAsync(session.Id, session.UserId, stale, CancellationToken.None))
        {
            // Not required: the reset stands even when its row cannot be written, because the session must not stay in
            // an agency its account has left (D5).
            await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyReset, step, principal,
                AttributionOf(active.AgencyId, active.Agencies) ?? SignInAttribution(session),
                "The session's chosen agency was put back: the account may no longer work there.",
                [AuditSubject.ById(AuditSubjects.Agency, stale)],
                Payload(("fromAgencyId", stale), ("toAgencyId", active.AgencyId)),
                required: false);
        }
        return active;
    }

    /// <summary>
    /// Moves <paramref name="principal"/>'s session from <paramref name="current"/> (the request's answer of
    /// <see cref="ResolveAsync"/>; null for Super) to <paramref name="agencyId"/>, if the account may work there now.
    /// Throws <see cref="AuditUnavailableException"/>, having changed nothing, when the move cannot be recorded.
    /// </summary>
    public async Task<ActiveAgencySwitchResult> SwitchAsync(
        ClaimsPrincipal principal, ActiveAgencyFeature? current, Guid agencyId, CancellationToken cancellationToken)
    {
        var none = current ?? new ActiveAgencyFeature(Guid.Empty, []);
        var sessionId = principal.FindFirstValue(AuditClaims.SessionId);
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (sessionId is null || userId is null)
            return new(ActiveAgencySwitchOutcome.SessionEnded, none);

        var account = AccountAgencies.None;
        if (current is not null && WorksInAnAgency(principal))
        {
            await using var accounts = AccountsContextLease.Create(scopes);
            account = (await AccountAgencies.LoadAsync(accounts.Context, [userId], cancellationToken)).GetValueOrDefault(userId)
                ?? AccountAgencies.None;
        }

        var target = account.Usable.FirstOrDefault(a => a.Id == agencyId);
        if (target is null)
        {
            // One answer and one row for every reason (D7). The id asked for is kept, never echoed back.
            await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyRefused, SwitchStep, principal,
                AttributionOf(none.AgencyId, none.Agencies) ?? ClaimsAttribution(principal),
                "Switch of agency refused: the account may not work in the agency asked for.",
                [AuditSubject.ById(AuditSubjects.Agency, agencyId)],
                Payload(("requestedAgencyId", agencyId)),
                required: false);
            return new(ActiveAgencySwitchOutcome.Refused, none);
        }

        var after = new ActiveAgencyFeature(target.Id, account.Usable);
        if (target.Id == none.AgencyId)
            return new(ActiveAgencySwitchOutcome.AlreadyActive, after);

        // Both rows before the move (D8): the agency left learns of the departure, the agency entered of the arrival, each
        // naming the other. A row that cannot be written throws, and the session stays where it was.
        var payload = Payload(("fromAgencyId", none.AgencyId), ("toAgencyId", target.Id));
        await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyChanged, SwitchStep, principal,
            AttributionOf(none.AgencyId, none.Agencies.Concat(account.Usable).ToList()) ?? ClaimsAttribution(principal),
            "The session moved to another agency at its user's request.",
            [AuditSubject.ById(AuditSubjects.Agency, target.Id)], payload, required: true);
        await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyChanged, SwitchStep, principal,
            (target.JurisdictionId, target.Id),
            "The session moved into this agency at its user's request.",
            none.AgencyId == Guid.Empty ? [] : [AuditSubject.ById(AuditSubjects.Agency, none.AgencyId)], payload, required: true);

        // Not the request's token: the rows are written, so the move they record must not be left half done.
        return await sessions.SetActiveAgencyAsync(sessionId, userId, target.Id, CancellationToken.None)
            ? new(ActiveAgencySwitchOutcome.Switched, after)
            : new(ActiveAgencySwitchOutcome.SessionEnded, none);
    }

    /// <summary>
    /// The agencies <paramref name="user"/> may work in and the one a new session of theirs starts in (D3, D4): for the
    /// answer to a sign-in, which describes the session before any request of it has been resolved.
    /// </summary>
    public async Task<ActiveAgencyFeature?> NewSessionAsync(ApplicationUser user, ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (!WorksInAnAgency(principal))
            return null;
        await using var accounts = AccountsContextLease.Create(scopes);
        var account = (await AccountAgencies.LoadAsync(accounts.Context, [user.Id], cancellationToken)).GetValueOrDefault(user.Id)
            ?? AccountAgencies.None;
        return new ActiveAgencyFeature(ActiveAgency.Resolve(null, account.Home, account.Usable), account.Usable);
    }

    /// <summary>
    /// Whether the principal may work in an agency at all: it carries the <c>agency</c> claim, which a Super user's does
    /// not (<see cref="RecordsUserClaimsPrincipalFactory"/>), and is not Super.
    /// </summary>
    public static bool WorksInAnAgency(ClaimsPrincipal principal) =>
        principal.HasClaim(c => c.Type == "agency") && !principal.IsInRole(RoleNames.Super);

    private static (Guid Jurisdiction, Guid Agency)? AttributionOf(Guid agencyId, IReadOnlyList<SessionAgency> known) =>
        agencyId != Guid.Empty && known.FirstOrDefault(a => a.Id == agencyId) is { } agency
            ? (agency.JurisdictionId, agency.Id)
            : null;

    /// <summary>Where the session's sign-in rows went (1.4, D19), for a row with no agency the session works in.</summary>
    private static (Guid Jurisdiction, Guid Agency)? SignInAttribution(SessionState session) =>
        session is { AgencyId: { } agency, JurisdictionId: { } jurisdiction } && agency != Guid.Empty && jurisdiction != Guid.Empty
            ? (jurisdiction, agency)
            : null;

    /// <summary>The principal's own agency and jurisdiction, as its sign-out row takes them; none for Super.</summary>
    private static (Guid Jurisdiction, Guid Agency)? ClaimsAttribution(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue("agency"), out var agency) && agency != Guid.Empty
        && Guid.TryParse(principal.FindFirstValue("jurisdiction"), out var jurisdiction) && jurisdiction != Guid.Empty
            ? (jurisdiction, agency)
            : null;

    private static string Payload(params (string Name, Guid Value)[] values) =>
        JsonSerializer.Serialize(values.ToDictionary(v => v.Name, v => v.Value == Guid.Empty ? null : (Guid?)v.Value));
}

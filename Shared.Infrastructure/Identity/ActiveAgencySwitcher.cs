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

    /// <summary>
    /// The session is locked for inactivity (roadmap 1.5 PR 3a, D5): it cannot switch until it is unlocked, so nothing changed
    /// and nothing was written. Answered before anything about the agency asked for.
    /// </summary>
    SessionLocked,

    /// <summary>
    /// The session moved to another agency (another switch, or a reset) between this switch's read and its update: this one
    /// did not take effect, and its rows say so.
    /// </summary>
    ChangedMeanwhile,
}

/// <summary>The outcome of a switch, and the agency the session works in after it with the agencies it may switch to.</summary>
public sealed record ActiveAgencySwitchResult(ActiveAgencySwitchOutcome Outcome, ActiveAgencyFeature Active);

/// <summary>
/// Where a signed-in session works (classic B0): the request's agency, checked against the account's agencies on every
/// request (D4, D5), and the one way to move the session to another of them (D6 to D8), used by
/// <c>PUT /api/v1/auth/active-agency</c> and by the classic header (D19).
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
public sealed class ActiveAgencySwitcher(
    ISessionStore sessions,
    SignInAuditRecorder audit,
    IServiceScopeFactory scopes,
    ISessionLimits limits,
    TimeProvider time)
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
    /// The agency <paramref name="principal"/>'s session works in now, for a Blazor circuit, which has no request of its own to
    /// carry <c>SessionStateMiddleware</c>'s answer (D19): the session as the store holds it (a copy at most
    /// <see cref="SessionStore.CacheLifetime"/> old, which this process's own switches clear), resolved and checked against
    /// the account's agencies as every request's is (D4, D5). Null for a principal that works in no agency (Super); no agency
    /// for one that names no session, or whose session has ended or is another account's.
    /// </summary>
    /// <param name="step">Names the check in the row a reset writes.</param>
    public async Task<ActiveAgencyFeature?> CurrentAsync(ClaimsPrincipal principal, string step, CancellationToken cancellationToken)
    {
        if (!WorksInAnAgency(principal))
            return null;

        var none = new ActiveAgencyFeature(Guid.Empty, []);
        var sessionId = principal.FindFirstValue(AuditClaims.SessionId);
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (sessionId is null || userId is null)
            return none;

        var session = await sessions.FindAsync(sessionId, cancellationToken);
        if (session is null || session.Ended || !string.Equals(session.UserId, userId, StringComparison.Ordinal))
            return none;
        return await ResolveAsync(principal, session, step);
    }

    /// <summary>
    /// Moves <paramref name="principal"/>'s session to <paramref name="agencyId"/>, if the account may work there now.
    /// Throws <see cref="AuditUnavailableException"/>, having moved nothing, when the move cannot be recorded.
    /// </summary>
    /// <remarks>
    /// The session and the account's agencies are read from the database, not the store's copy, and the move is one update
    /// conditional on the choice that read found, so the agency the rows name as left is the one the session leaves: a
    /// switch made meanwhile (another tab, another process) makes this one fail with
    /// <see cref="ActiveAgencySwitchOutcome.ChangedMeanwhile"/> rather than overwrite it. A switch whose rows were written
    /// but which then does not happen (the second row fails, or the session ended or moved meanwhile) adds a row in each of
    /// those agencies saying it did not take effect, so neither trail is left saying the session moved. A failure of the
    /// accounts database at the update itself is told the same way before it is rethrown.
    /// </remarks>
    public async Task<ActiveAgencySwitchResult> SwitchAsync(ClaimsPrincipal principal, Guid agencyId, CancellationToken cancellationToken)
    {
        var none = new ActiveAgencyFeature(Guid.Empty, []);
        var sessionId = principal.FindFirstValue(AuditClaims.SessionId);
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (sessionId is null || userId is null)
            return new(ActiveAgencySwitchOutcome.SessionEnded, none);

        SessionState? session = null;
        if (WorksInAnAgency(principal))
        {
            session = await sessions.ReadAsync(sessionId, cancellationToken);
            if (session is null || session.Ended || !string.Equals(session.UserId, userId, StringComparison.Ordinal))
                return new(ActiveAgencySwitchOutcome.SessionEnded, none);

            // A locked session cannot switch (roadmap 1.5 PR 3a, D5), whoever asks: the API's middleware refuses the request
            // first, but the classic header calls this from a circuit, outside MediatR. Read uncached, as the switch is.
            var idle = await limits.IdleLockAsync(session.AgencyIds, cancellationToken);
            if (session.LockedUtc is not null || time.GetUtcNow().UtcDateTime >= session.LastActivityUtc + idle)
                return new(ActiveAgencySwitchOutcome.SessionLocked, new ActiveAgencyFeature(ActiveAgency.Resolve(session), session.UsableAgencies));
        }

        // Where the session is now, by the same rule every request follows (D4); nowhere for Super.
        var from = session is null ? none : new ActiveAgencyFeature(ActiveAgency.Resolve(session), session.UsableAgencies);
        var left = AttributionOf(from.AgencyId, from.Agencies)
            ?? (session is null ? ClaimsAttribution(principal) : SignInAttribution(session));

        var target = from.Agencies.FirstOrDefault(a => a.Id == agencyId);
        if (target is null)
        {
            // One answer and one row for every reason (D7), in the agency the session is in. The id asked for is kept,
            // never echoed back.
            await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyRefused, SwitchStep, principal, left,
                "Switch of agency refused: the account may not work in the agency asked for.",
                [AuditSubject.ById(AuditSubjects.Agency, agencyId)], Payload(("requestedAgencyId", agencyId)), required: false);
            return new(ActiveAgencySwitchOutcome.Refused, from);
        }

        var after = new ActiveAgencyFeature(target.Id, from.Agencies);
        if (target.Id == from.AgencyId)
            return new(ActiveAgencySwitchOutcome.AlreadyActive, after);

        // Both rows before the move (D8): the agency left learns of the departure, the agency entered of the arrival, each
        // naming the other. If either cannot be written, this throws and the session stays where it was.
        var entered = (target.JurisdictionId, target.Id);
        var payload = Payload(("fromAgencyId", from.AgencyId), ("toAgencyId", target.Id));
        await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyChanged, SwitchStep, principal, left,
            "The session moved to another agency at its user's request.",
            [AuditSubject.ById(AuditSubjects.Agency, target.Id)], payload, required: true);
        try
        {
            await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyChanged, SwitchStep, principal, entered,
                "The session moved into this agency at its user's request.",
                from.AgencyId == Guid.Empty ? [] : [AuditSubject.ById(AuditSubjects.Agency, from.AgencyId)], payload, required: true);
        }
        catch (AuditUnavailableException)
        {
            await DidNotTakeEffectAsync(principal, [left], target.Id, "it could not be recorded in the agency asked for");
            throw;
        }

        // Not the request's token: the rows are written, so the move they record must not be left half done.
        SessionState? now;
        try
        {
            if (await sessions.SetActiveAgencyAsync(sessionId, userId, target.Id, session!.ActiveAgencyId, CancellationToken.None))
                return new(ActiveAgencySwitchOutcome.Switched, after);

            // The session ended, or another request moved it, between the read and the update. This request's rows did
            // not take effect, and each agency it wrote to is told so; where the session is now decides the answer.
            now = await sessions.ReadAsync(sessionId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The accounts database failed between the rows and the move: whether the row moved is unknown here, so the
            // agencies are told the switch may not have taken effect, and the request fails as the failure says.
            await DidNotTakeEffectAsync(principal, [left, entered], target.Id, "the session could not be updated");
            throw;
        }

        if (now is null || now.Ended || !string.Equals(now.UserId, userId, StringComparison.Ordinal))
        {
            await DidNotTakeEffectAsync(principal, [left, entered], target.Id, "the session ended meanwhile");
            return new(ActiveAgencySwitchOutcome.SessionEnded, none);
        }

        var where = new ActiveAgencyFeature(ActiveAgency.Resolve(now), now.UsableAgencies);
        if (where.AgencyId == target.Id)
        {
            // Two requests for the same agency at once (a double click, two tabs): the other one moved the session where
            // this one asked, so the answer is the same as if it had come second.
            await DidNotTakeEffectAsync(principal, [left, entered], target.Id, "another request had already moved the session there");
            return new(ActiveAgencySwitchOutcome.AlreadyActive, where);
        }

        await DidNotTakeEffectAsync(principal, [left, entered], target.Id, "the session moved to another agency meanwhile");
        return new(ActiveAgencySwitchOutcome.ChangedMeanwhile, where);
    }

    /// <summary>
    /// After a switch's rows were written but the switch did not happen: a row in each of those agencies saying so, so their
    /// trails do not say the session moved. Not required, as no session moves on it; a row that cannot be written is logged.
    /// </summary>
    private async Task DidNotTakeEffectAsync(
        ClaimsPrincipal principal, IEnumerable<(Guid Jurisdiction, Guid Agency)?> agencies, Guid requested, string why)
    {
        foreach (var attribution in agencies.Distinct())
        {
            await audit.RecordSessionAgencyAsync(AuthenticationActions.ActiveAgencyNotChanged, SwitchStep, principal, attribution,
                $"The switch of agency did not take effect: {why}.",
                [AuditSubject.ById(AuditSubjects.Agency, requested)], Payload(("requestedAgencyId", requested)), required: false);
        }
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

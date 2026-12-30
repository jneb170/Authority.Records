namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// The <c>Category</c> of an audit row: <see cref="Change"/> for a row written from a domain event, an access kind
/// (<see cref="AuditKind"/>) for an access row, or one of the others. An access row for an <see cref="AuditKind.Change"/>
/// request (refused, failed, or one that recorded nothing) is <see cref="Command"/>, never <see cref="Change"/>: a change
/// row records a change that happened, and a refusal must not read as one.
/// </summary>
public static class AuditCategories
{
    public const string Change = "Change";
    public const string Command = "Command";
    public const string Authentication = "Authentication";
    public const string Account = "Account";
    public const string Integrity = "Integrity";

    /// <summary>
    /// A read of the audit log itself, or a change of its settings (<see cref="AuditKind.AuditRead"/>): shown only to those who
    /// manage the log (roadmap 1.4, D20).
    /// </summary>
    public const string AuditRead = nameof(AuditKind.AuditRead);

    /// <summary>A search (<see cref="AuditKind.Search"/>): its row lists every record it found.</summary>
    public const string Search = nameof(AuditKind.Search);

    /// <summary>A page of a list (<see cref="AuditKind.List"/>): its row lists every record on it.</summary>
    public const string List = nameof(AuditKind.List);

    /// <summary>An export or a downloaded file (<see cref="AuditKind.Export"/>): its row lists every record in it.</summary>
    public const string Export = nameof(AuditKind.Export);

    public static string Of(AuditKind kind) => kind == AuditKind.Change ? Command : kind.ToString();
}

/// <summary>The <c>Outcome</c> of an audited attempt (CJIS AU-3: the outcome of the event).</summary>
public static class AuditOutcomes
{
    public const string Succeeded = "Succeeded";
    public const string Denied = "Denied";
    public const string Rejected = "Rejected";
    public const string NotFound = "NotFound";
    public const string Conflict = "Conflict";
    public const string Cancelled = "Cancelled";
    public const string Failed = "Failed";
}

/// <summary>
/// The <c>ActionType</c> of an <see cref="AuditCategories.Integrity"/> row (roadmap 1.4 PR 5, CJIS AU-9): what the
/// audit trail's own protection did. Integrity rows go in the never-purged <c>records:</c> chains.
/// </summary>
public static class IntegrityActions
{
    /// <summary>The verifier checked the chains and found nothing new wrong.</summary>
    public const string VerificationPassed = "VerificationPassed";

    /// <summary>The sealer or the verifier found a break: an altered, inserted or missing row, or a deleted chain.</summary>
    public const string BreakDetected = "BreakDetected";

    /// <summary>
    /// An audit alert opened (PR 5e): a failed audit write, the sealer behind, an audit key that cannot be read or the
    /// verifier overdue. A break's alert is recorded by its <see cref="BreakDetected"/> row.
    /// </summary>
    public const string AlertOpened = "AlertOpened";

    /// <summary>
    /// An audit manager (or Super, for a shared log) acknowledged an alert with a reason (PR 5e): for a break, as a known
    /// exception, which lets retention remove the entries after it once they are past the cutoff.
    /// </summary>
    public const string AlertAcknowledged = "AlertAcknowledged";

    /// <summary>The chain heads moved to a new epoch: the records database was created afresh, or its key was lost.</summary>
    public const string EpochStarted = "EpochStarted";

    /// <summary>
    /// The key a purpose's identifier tokens (PR 5b) or custody digests (1.11, D21) are made with, named in the trail: on its
    /// first start, and on the first start over a records database created afresh.
    /// </summary>
    public const string KeyRecorded = "KeyRecorded";

    /// <summary>
    /// An identifier, user-name or custody key the trail named was replaced (PR 5b; 1.11, D21): still readable, or lost, in
    /// which case the tokens made with it can no longer be matched, or the custody events digested with it checked.
    /// </summary>
    public const string KeyReplaced = "KeyReplaced";

    /// <summary>Retention removed the oldest entries of an agency's access log (PR 5d), leaving a checkpoint.</summary>
    public const string RetentionApplied = "RetentionApplied";

    /// <summary>
    /// The retention an access log is kept under changed (PR 5d): a longer period applied, a cut was saved and waits 30
    /// days, a cut applied once it had waited, or a waiting cut was withdrawn.
    /// </summary>
    public const string RetentionChanged = "RetentionChanged";

    /// <summary>
    /// A background job changed records with a set-based update that writes no change rows (PR 5d): the job and how many
    /// rows it changed.
    /// </summary>
    public const string MaintenanceUpdate = "MaintenanceUpdate";

    /// <summary>
    /// A file kept on a record (roadmap 1.8, D16 with A7) did not hash to the SHA-256 recorded when it was stored, was missing
    /// from the file store or could not be read, when it was to be served: it was not served, and the request failed.
    /// </summary>
    public const string RecordFileMismatch = "RecordFileMismatch";

    /// <summary>
    /// Records that a court order had removed were back, as after a restored backup, and the system removed them again (roadmap
    /// 1.20 PR 4c, D29). The row names the order and counts, never a record (D21).
    /// </summary>
    public const string RestoredRecordsRemoved = "RestoredRecordsRemoved";

    /// <summary>Such records could not be removed again exactly, and are hidden until somebody has dealt with them (D29).</summary>
    public const string RestoredRecordsHeld = "RestoredRecordsHeld";

    /// <summary>
    /// Such a record that stays, because the order only took a person out of it, is as the order left it again and is no longer hidden (PR 5b).
    /// </summary>
    public const string RestoredRecordsShown = "RestoredRecordsShown";

    /// <summary>
    /// A restored backup had a carried-out order of nondisclosure, or its lift, as it was before (roadmap 1.20 PR 6b, D29): the system put the marks on
    /// its records again, or took them off, and wrote on the order what was missing. The row names the order and counts, and says what is left to a person.
    /// </summary>
    public const string RestoredMarksSet = "RestoredMarksSet";

    /// <summary>
    /// A restored backup had an order that sealed records as it was before it was carried out, or before it was lifted (roadmap 1.20 PR 7b-2, B6): the
    /// system sealed its records again and wrote on the order what was missing. It never lifts such an order: where the journal says that it was lifted,
    /// the row says that a custodian of records has to lift it again. The row names the order and counts.
    /// </summary>
    public const string RestoredSealsSet = "RestoredSealsSet";

    /// <summary>
    /// A restored backup had an order that had ended as it was before, or did not have it (roadmap 1.20 PR 10b, D28, D29): the system ended it again, and the
    /// register keeps nothing of whom it was about. Or that could not be done, and the row says why. It names the order and counts.
    /// </summary>
    public const string RestoredOrderEnded = "RestoredOrderEnded";

    /// <summary>
    /// The audit trail said again, as after a restore of it, or still, what a court order had removed, and the system emptied those entries
    /// (roadmap 1.20 PR 9, D27, D29). The row names the order and counts.
    /// </summary>
    public const string RestoredEntriesEmptied = "RestoredEntriesEmptied";

    /// <summary>
    /// The content of an audit entry was removed, because the record it was about was (roadmap 1.20 PR 9): the row names the
    /// entry and two digests, by which the chains still verify, and never why (D25). It is written in the same transaction, and
    /// a content removed without one is a break.
    /// </summary>
    public const string Redaction = "Redaction";
}

/// <summary>Where a request came from (CJIS AU-3: the source of the event).</summary>
public static class AuditSources
{
    public const string Web = "Web";
    public const string Api = "Api";
    public const string System = "System";

    /// <summary>
    /// An outside system calling with its key on <c>/api/v1/systems</c> (roadmap 1G.0 PR 3), or a connection of the agency's sending a record
    /// to one by its rule (PR 12b): no user, no session.
    /// </summary>
    public const string Interface = "Interface";
}

/// <summary>The claims the audit trail reads from a signed-in principal.</summary>
public static class AuditClaims
{
    /// <summary>
    /// The session's id (D16): a random 128-bit value issued with each new session, kept when the same user's cookie is
    /// re-issued or its security stamp re-checked, and written on every row of that session (CJIS AU-3(1)).
    /// </summary>
    public const string SessionId = "sid";
}

/// <summary>
/// The <c>ActionType</c> of an <see cref="AuditCategories.Authentication"/> row (CJIS AU-2 c (1): successful and
/// unsuccessful log-on attempts). Its <c>EventType</c> names the sign-in step that wrote it.
/// </summary>
public static class AuthenticationActions
{
    /// <summary>A new session was issued.</summary>
    public const string SignIn = "SignIn";

    /// <summary>The same user's session cookie was issued again (a second factor enrolled or reset), keeping its id.</summary>
    public const string SessionReissued = "SessionReissued";

    /// <summary>The password was accepted, and a second factor must follow before a session is issued.</summary>
    public const string SecondFactorRequired = "SecondFactorRequired";

    /// <summary>A wrong password, or a user name no account has.</summary>
    public const string SignInFailed = "SignInFailed";

    /// <summary>The account is locked out, or this attempt locked it.</summary>
    public const string LockedOut = "LockedOut";

    /// <summary>The account may not sign in (deactivated).</summary>
    public const string NotAllowed = "NotAllowed";

    /// <summary>A wrong authenticator or recovery code, or a second step whose first step had expired.</summary>
    public const string SecondFactorFailed = "SecondFactorFailed";

    /// <summary>The agency requires a second factor and the account has none, so no session was issued.</summary>
    public const string SecondFactorNotEnrolled = "SecondFactorNotEnrolled";

    /// <summary>
    /// The account must set a new password first (roadmap 1.5, D14: a temporary password, or a reset second factor), so the
    /// API issued no session. The web app's sign-in issues one confined to <c>/account/set-password</c>, recorded as a sign-in.
    /// </summary>
    public const string PasswordChangeRequired = "PasswordChangeRequired";

    /// <summary>
    /// A sign-in that did not acknowledge the logon notice (roadmap 1.5 PR 4, D10; CJIS AC-8): a form with no tick where one is
    /// asked for, one that showed another notice or none, or an API request that did not say so. No credential was checked.
    /// </summary>
    public const string NoticeNotAcknowledged = "NoticeNotAcknowledged";

    /// <summary>
    /// Tries to sign in, unlock or confirm a password were refused unread, because too many wrong ones had come from their address
    /// within a minute (roadmap 1.5 PR 7a, D17). One row for each address and minute, with how many; no account is named.
    /// </summary>
    public const string SignInThrottled = "SignInThrottled";

    /// <summary>
    /// An outside system's key was accepted (roadmap 1G.0, D25, D28). One row for each key, address (an IPv6 one
    /// counts as its /64) and hour: a system signs on with every call it makes.
    /// </summary>
    public const string KeyAccepted = "KeyAccepted";

    /// <summary>
    /// An outside system's calls were refused at the door (roadmap 1G.0, D29): the first for each address, key and minute as it
    /// happens, and how many followed when the minute is over. The message says why; what was presented is never kept.
    /// </summary>
    public const string KeyRefused = "KeyRefused";

    /// <summary>The user signed out.</summary>
    public const string SignOut = "SignOut";

    /// <summary>
    /// The session was ended by the server: its security stamp changed, the account can no longer sign in, or the server
    /// holds no record of it (roadmap 1.5, D2). The message says why.
    /// </summary>
    public const string SessionRevoked = "SessionRevoked";

    /// <summary>The session reached its absolute limit and the server ended it (roadmap 1.5, D6, D21).</summary>
    public const string SessionExpired = "SessionExpired";

    /// <summary>A new sign-in in the same browser took the session's place (roadmap 1.5, D21).</summary>
    public const string SessionReplaced = "SessionReplaced";

    /// <summary>
    /// The session locked for inactivity (roadmap 1.5 PR 3a, D5, D21): one row per lock, written by the request or the sweeper
    /// that marked it, in the session's sign-in agency's chain.
    /// </summary>
    public const string SessionLocked = "SessionLocked";

    /// <summary>
    /// A locked session was unlocked by its user's password, with a second factor when inactivity had reached 30 minutes, or
    /// by "Continue" for a demo visitor (D5, D16). Written before the session is unlocked; if it cannot be, it is not.
    /// </summary>
    public const string SessionUnlocked = "SessionUnlocked";

    /// <summary>
    /// The user proved their password again in a session that was not locked (D19), so its latest authentication is now.
    /// Written before that takes effect; if it cannot be, it does not.
    /// </summary>
    public const string Reauthenticated = "Reauthenticated";

    /// <summary>
    /// A <see cref="SessionUnlocked"/> or <see cref="Reauthenticated"/> row was written but what it records did not take
    /// effect (the session reached 30 minutes without activity while a password alone was checked), recorded as failed so
    /// the trail does not say the session was restored.
    /// </summary>
    public const string ReauthenticationNotApplied = "ReauthenticationNotApplied";

    /// <summary>
    /// Somebody asked to replace their own authenticator app or recovery codes without having given their password recently, so
    /// nothing was changed (roadmap 1.5; CJIS IA-5 n). An administrator's change refused for that is the <c>Denied</c> row of its request.
    /// </summary>
    public const string ReauthenticationRequired = "ReauthenticationRequired";

    /// <summary>
    /// A change somebody made to their own authenticator app or recovery codes could not be saved, as when another request saved
    /// the account at that moment (roadmap 1.5). What is saved is an <c>Account</c> row.
    /// </summary>
    public const string AuthenticatorNotChanged = "AuthenticatorNotChanged";

    /// <summary>
    /// The session moved from one agency to another at its user's request (classic B0, D8): one row in the agency left and
    /// one in the agency entered, each naming the other, written before the session moves.
    /// </summary>
    public const string ActiveAgencyChanged = "ActiveAgencyChanged";

    /// <summary>
    /// A request to move the session to an agency it may not work in (not one of the account's, inactive, another
    /// jurisdiction's, or no agency at all), recorded as refused in the agency the session is in (classic B0, D7, D8).
    /// </summary>
    public const string ActiveAgencyRefused = "ActiveAgencyRefused";

    /// <summary>
    /// A switch whose <see cref="ActiveAgencyChanged"/> rows were written did not take effect after all (the second row or
    /// the session's update failed, the session ended, or another request moved it): recorded as failed in each agency
    /// those rows went to, so neither trail says the session moved (classic B0, D8).
    /// </summary>
    public const string ActiveAgencyNotChanged = "ActiveAgencyNotChanged";

    /// <summary>
    /// The server put the session's chosen agency back because the account may no longer work there (classic B0, D5),
    /// recorded in the agency the session then works in.
    /// </summary>
    public const string ActiveAgencyReset = "ActiveAgencyReset";
}

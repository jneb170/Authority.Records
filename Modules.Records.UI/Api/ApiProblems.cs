using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Common.Audit;
using System.Diagnostics;
using FluentValidation;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Lookups;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Search;
using Modules.Records.Application.Users;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// How the API reports a refusal or failure: always an RFC 9457 problem details body
/// (<c>application/problem+json</c>) with a stable <c>code</c> a client can switch on and the request's
/// <c>traceId</c>. Never a stack trace, an exception type or a framework message.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>400</term><description>FluentValidation failure (<c>validation</c>, with <c>errors</c> keyed by the
/// validator's property names, as the UI receives them), a body that is not valid JSON, an unsafe request of an account
/// in more than one agency without its <c>X-Active-Agency</c> (<c>bad-request</c>, classic B0, D12), or a missing
/// antiforgery token (<c>antiforgery</c>). An attachment upload whose multipart body cannot be read as the form it is
/// (<c>invalid-upload</c>, roadmap 1.8, A6): no file part, a second one, an unknown or repeated part, a text part over its
/// limit, a body that ends early; refused before any request runs, so with no audit row. A sign-in that does not acknowledge the
/// logon notice, or acknowledges another version of it (<c>notice-not-acknowledged</c>, roadmap 1.5 PR 4), before any
/// credential is checked.</description></item>
/// <item><term>401</term><description>Not signed in (<c>unauthenticated</c>). Never a redirect to the sign-in page.</description></item>
/// <item><term>401</term><description>A session locked for inactivity (<c>session-locked</c>, roadmap 1.5 PR 3a): every route
/// but the session status, re-authentication, the antiforgery token and sign-out, answered before anything else
/// (<c>agency-changed</c> included). The client unlocks it; it is never "signed out".</description></item>
/// <item><term>401</term><description>An administrator's change (a privileged function) whose session has not given its password
/// recently enough (<c>reauthentication-required</c>, roadmap 1.5 PR 7b): nothing was done. The client asks for the password,
/// sends it to <c>POST auth/reauthenticate</c>, and sends the request again. Never "signed out" either.</description></item>
/// <item><term>403</term><description><see cref="ModuleSwitchedOffException"/> from <c>AuthorizationBehavior</c> when the
/// request's module is switched off for the agency (<c>module-switched-off</c>, naming the module and what it depends on).</description></item>
/// <item><term>403</term><description><see cref="UnauthorizedAccessException"/> from <c>AuthorizationBehavior</c>
/// (<c>forbidden</c>) (including a lock takeover the agency's <c>LockTakeoverRoles</c> setting does not allow the caller's roles),
/// or a session that has not passed a required second factor (<c>mfa-required</c>), or whose account must set a new password
/// first (<c>password-change-required</c>, roadmap 1.5, D14). An administrator's reset of their own password from user
/// administration (<c>own-password-reset</c>, classic B1a, with <c>setPasswordPath</c>, where they change it with their
/// current password). An administrator's reset of their own authenticator app there (<c>own-authenticator-reset</c>, classic
/// B1b, with <c>mfaPath</c>, their two-step sign-in page). A demo account's reset, authenticator reset, deactivation, deletion,
/// e-mail change or role change while the demo runs (<c>DemoAccount</c>, classic B1a and B1b, 1.3 PR 7b-2).</description></item>
/// <item><term>403</term><description>A report, or a part of one, that needs a permission the reader lacks (roadmap 1.21:
/// <c>report-needs-permission</c>, with <c>permission</c>): an area needs <c>location.read</c>, officer figures
/// <c>reports.officer</c>, the juvenile split <c>restricted.juvenile</c>.</description></item>
/// <item><term>404</term><description>No such record, or one in another agency or jurisdiction (<c>not-found</c>):
/// the tenant query filters hide it, so the API cannot tell the two apart and does not try. An attachment withheld from the
/// caller because it may name a protected victim, or not served because its scan has not said it is clean or (for the
/// content view) it is a kind only downloaded, is answered the same (roadmap 1.8, D12, D17, D18): the codes
/// <c>attachment-withheld</c> and <c>attachment-unavailable</c> are logged and kept on the audit row, never sent. The Texas DPS NIBRS
/// segments for an agency whose state has no addendum (<c>nibrs.texas.unavailable</c>, roadmap 1.2): they do not exist
/// for it; nor do the fields of an agency's own where they are not switched on (<c>added-fields.unavailable</c>, roadmap 4.11).
/// A NIBRS submission's item the route names that is not in the submission (<c>not-found</c>, roadmap 1.15).</description></item>
/// <item><term>409</term><description>A record lock held by someone else or not held by the caller (the domain's
/// <c>record.lock*</c> code, with <c>lockedBy</c> and <c>canTakeOver</c> when another user holds it, and
/// <c>takenOver</c> when the caller's own lock was taken over), a lock takeover that lost a race
/// (<c>record.lock.takeover.conflict</c>), or an optimistic concurrency conflict
/// (<c>concurrency</c>), or a name create or edit stopped by the duplicate check (<c>name.possible-duplicate</c>,
/// or <c>name.duplicate-blocked</c> when the existing record has to be used), with the <c>matches</c>, a property
/// item create stopped by the duplicate check (<c>property.possible-duplicate</c>, roadmap 1.10), with the
/// <c>matches</c>, <c>reasonRequired</c> and <c>reasonMissing</c>, a vehicle create, VIN change or restore stopped by
/// the duplicate check (<c>vehicle.possible-duplicate</c>, roadmap 1.9), with the <c>matches</c>, <c>blocked</c>,
/// <c>vinIndexed</c>, <c>reasonRequired</c> and <c>reasonMissing</c>, a location create or save stopped by the duplicate check it asked
/// for (<c>location.possible-duplicate</c>, roadmap 1.12), with the <c>matches</c>, a boundary version
/// somebody put in force meanwhile (<c>area.version-not-draft</c>) or whose date is another's, with none or the wrong one named to
/// replace (<c>area.version-date-taken</c>, <c>area.version-replaces</c>, roadmap 1.12), a configuration
/// import whose agency, or its region's settings, changed after its preview (<c>configuration-changed</c>), or a request whose
/// <c>X-Active-Agency</c> names another agency than its session's (<c>agency-changed</c>, classic B0, D12: nothing
/// ran).</description></item>
/// <item><term>408</term><description>An upload (an attachment, a boundary file, 1.12, or a file or sample for an interface connection, 1G.0) whose body was still arriving when the host's
/// <c>Attachments:UploadTimeoutSeconds</c> ran out (<c>upload-timeout</c>, roadmap 1.8, A6), refused with no audit
/// row.</description></item>
/// <item><term>401, 403, 408, 409, 413</term><description>On the routes outside systems call (roadmap 1G.0, D28): a key that does not
/// work, whatever the reason (<c>key-invalid</c>); a message type the connection does not take (<c>message-type-not-allowed</c>) or
/// a connection the agency has paused (<c>connection-paused</c>); a message that did not arrive in time (<c>message-timeout</c>); an
/// identifier already used for a message with other content (<c>message-id-reused</c>, with that message's <c>messageId</c>); a
/// message over 1 MB (<c>message-too-large</c>).</description></item>
/// <item><term>413</term><description>A body over the route's size limit (<c>too-large</c>), such as a configuration
/// file over 1 MB. An attachment over the host's limit (refused by the route, with no audit row), or over the agency's or a
/// demo account's (refused by the upload's validator, audited), each with <c>errors</c> keyed <c>Upload</c> (roadmap 1.8,
/// A6).</description></item>
/// <item><term>415</term><description>A body of a type the route does not take (<c>unsupported-media-type</c>, from
/// routing). An attachment whose bytes are not a kind the agency takes (<c>attachment-kind-not-allowed</c>, roadmap 1.8,
/// D9), whatever its name or declared type, with <c>errors</c> keyed <c>Upload</c>.</description></item>
/// <item><term>422</term><description>A report over the fixed limits (roadmap 1.21, D34: <c>report-too-large</c>): more
/// than 5,000 figures, more than 100,000 rows, or reads past the 30-second timeout.</description></item>
/// <item><term>422</term><description>A DPS import's file the reader refuses (<c>dps-file-refused</c>, roadmap 1.25 PR 14):
/// not the workbook it reads, rows it cannot read, or far larger than any DPS file once unpacked.</description></item>
/// <item><term>422</term><description>A boundary file of which nothing was loaded (<c>area.import-refused</c>, roadmap 1.12, D16), with the
/// <c>problems</c> (each the <c>number</c> of a feature or line and a <c>message</c>).</description></item>
/// <item><term>422</term><description>Any other domain rule refusal (the domain's code, e.g.
/// <c>incident.narrative.closed</c>, or <c>attachment-limit-reached</c> for a record that holds as many attachments as the
/// agency allows), or a refusal the application layer raised with a message for the user. A link
/// refused because of its incident (<c>incident.link.voided</c>, <c>incident.link.archived</c>) also carries
/// <c>incidentId</c> and <c>incidentRecordNumber</c>. A citation that cannot be issued yet is
/// <c>citation.issue.incomplete</c>, with the <c>problems</c> that block it (each a <c>code</c> and a
/// <c>message</c>). A batch of evidence custody acts with any item refused is <c>evidence.batch.refused</c>, nothing
/// recorded, with the <c>refusals</c> (each the <c>item</c>'s tag or the id sent, a <c>code</c> and a <c>message</c>). An act on an item of evidence the user is told
/// of by its tag alone is <c>evidence.legal-hold</c>, whatever stands in the way (roadmap 1.20). A VIN that fails the standard checks, saved without a reason, is <c>vehicle.vin-warning</c>, with
/// the <c>warnings</c> (codes, never the VIN; roadmap 1.9, D2).</description></item>
/// <item><term>429</term><description>The per-visitor demo quota (<c>demo-limit</c>) or the sign-in rate limit
/// (<c>rate-limited</c>). A search sent while the user already has two running (<c>search-busy</c>, roadmap 1.14, A6). An
/// attachment upload sent while the user already has two being read, or the host its limit (<c>upload-busy</c>, roadmap
/// 1.8, A6). A filing packet asked for with its files while the user already has one coming, or the host its limit
/// (<c>download-busy</c>, roadmap 1.8, D26). An identifier lookup in the audit log past the agency's hourly limit for each user, or with the
/// lookup switched off (<c>audit-lookup-limit</c>, roadmap 1.4 PR 6b2), with <c>limit</c> and <c>retryAfterSeconds</c>
/// (null when the lookup is off).</description></item>
/// <item><term>500</term><description>An attachment whose stored file was missing, unreadable or did not match its
/// recorded SHA-256 (<c>attachment-integrity</c>, roadmap 1.8, D16, A7): nothing of it was sent, and the failure is in the
/// audit log.</description></item>
/// <item><term>500</term><description>Anything else (<c>server-error</c>), logged with the trace id.</description></item>
/// <item><term>503</term><description>A read (view, search, list, print, export, audit read) whose access audit row
/// could not be written, so it was refused (<c>audit-unavailable</c>, roadmap 1.4). The client may retry.</description></item>
/// <item><term>503</term><description>A report, tile or map read before the agency's report facts have been built for the
/// first time (roadmap 1.21, D34: <c>report-facts-building</c>, "Figures are being prepared"), never zeros. Retry later.</description></item>
/// <item><term>503</term><description>A search that could not finish (roadmap 1.14, A6), never answered in part: past its
/// 10-second budget (<c>search-timeout</c>: add a word or search one kind), or while the read models were rebuilt
/// (<c>search-rebuilding</c>: retry shortly).</description></item>
/// </list>
/// </remarks>
public static class ApiProblems
{
    public const string ValidationCode = "validation";
    /// <summary>An upload that is not the DPS file the import reads (roadmap 1.25 PR 14).</summary>
    public const string DpsFileRefusedCode = "dps-file-refused";
    public const string UnauthenticatedCode = "unauthenticated";

    /// <summary>
    /// 401 for a session locked for inactivity (roadmap 1.5 PR 3a, D5): the client sends the user to unlock it (PR 3a's
    /// interim clients: <c>/account/unlock</c>), never treats it as signed out, and replays nothing until it is unlocked.
    /// </summary>
    public const string SessionLockedCode = "session-locked";

    /// <summary>
    /// 401 for a privileged function asked for more than <c>PrivilegedReauthenticationMinutes</c> after the latest password check
    /// (roadmap 1.5 PR 7b, D19). Nothing was done, so the same request may be sent again once <c>POST auth/reauthenticate</c>
    /// has succeeded. A caller without the permission gets 403 instead and is never asked.
    /// </summary>
    public const string ReauthenticationRequiredCode = "reauthentication-required";
    public const string ForbiddenCode = "forbidden";

    /// <summary>
    /// 403 for a request whose module the agency switched off (roadmap 1.3), with <c>module</c> and <c>moduleName</c>,
    /// and <c>dependsOn</c> and <c>dependsOnName</c> when the module is off because one it needs is. Not a 404: the
    /// route and the records exist, and the refusal is the agency's configuration, which any of its users may know.
    /// </summary>
    public const string ModuleSwitchedOffCode = "module-switched-off";
    public const string MfaRequiredCode = "mfa-required";

    /// <summary>
    /// 403 for an account that must set a new password first (roadmap 1.5, D14): its temporary password, a reset second factor,
    /// or a password that is on the banned list or too old. Sign-in issues no session; a session the web app's sign-in issued is confined to <c>/account/set-password</c>.
    /// </summary>
    public const string PasswordChangeRequiredCode = "password-change-required";
    public const string NotFoundCode = "not-found";
    public const string ConcurrencyCode = "concurrency";

    /// <summary>
    /// 409 for a request whose <c>X-Active-Agency</c> names another agency than the one its session works in (classic B0,
    /// D12): the page was loaded for an agency the session has since left, so nothing ran. Never retried by a client.
    /// </summary>
    public const string AgencyChangedCode = "agency-changed";
    public const string DemoLimitCode = "demo-limit";

    /// <summary>409: a demo visitor's account for the role they asked for is not ready, or may not sign in (<see cref="DemoRoleApi"/>).</summary>
    public const string DemoRoleUnavailableCode = "demo-role-unavailable";
    public const string RateLimitedCode = "rate-limited";

    /// <summary>On the systems routes (roadmap 1G.0, D28): one answer for a key that is missing, unknown, stopped or used from elsewhere.</summary>
    public const string KeyInvalidCode = InterfaceCallRefusedException.KeyInvalidCode;

    /// <summary>On the systems routes: a message over <see cref="ReceiveInterfaceMessageCommand.MaxContentBytes"/> (413).</summary>
    public const string MessageTooLargeCode = "message-too-large";

    /// <summary>On the systems routes: a message that did not arrive in time (408).</summary>
    public const string MessageTimeoutCode = "message-timeout";

    /// <summary>An identifier lookup in the audit log past the agency's hourly limit, or switched off (roadmap 1.4 PR 6b2).</summary>
    public const string AuditLookupLimitCode = "audit-lookup-limit";
    public const string AntiforgeryCode = "antiforgery";
    public const string BadRequestCode = "bad-request";
    public const string MethodNotAllowedCode = "method-not-allowed";
    public const string UnsupportedMediaTypeCode = "unsupported-media-type";
    public const string TooLargeCode = "too-large";
    public const string SignInFailedCode = "sign-in-failed";

    /// <summary>
    /// 400 for a sign-in that did not acknowledge the logon notice (roadmap 1.5 PR 4, D10; CJIS AC-8). No credential was
    /// checked: the client shows the notice from <c>GET /api/v1/auth/options</c>, read again, and the user signs in again.
    /// </summary>
    public const string NoticeNotAcknowledgedCode = "notice-not-acknowledged";
    public const string ServerErrorCode = "server-error";

    /// <summary>The audit row for a read could not be written, so the read was refused (roadmap 1.4, D9). Retry later.</summary>
    public const string AuditUnavailableCode = "audit-unavailable";
    public const string NamePossibleDuplicateCode = "name.possible-duplicate";
    public const string NameDuplicateBlockedCode = "name.duplicate-blocked";
    public const string PropertyPossibleDuplicateCode = "property.possible-duplicate";

    /// <summary>A vehicle create, VIN change or restore stopped by the duplicate check (roadmap 1.9, D10).</summary>
    public const string VehiclePossibleDuplicateCode = "vehicle.possible-duplicate";

    /// <summary>A location's create, or a save that changed its address, stopped by the duplicate check it asked for (roadmap 1.12, D12).</summary>
    public const string LocationPossibleDuplicateCode = "location.possible-duplicate";

    /// <summary>A whole new report whose duplicate questions are not all answered (roadmap 4.13, entry by type, E21): 409, every question at once.</summary>
    public const string ReportPossibleDuplicatesCode = ReportPossibleDuplicatesException.Code;

    /// <summary>A whole new report sent again with its start key after something was added (E22): 409 with the saved report's id.</summary>
    public const string ReportAlreadyStartedCode = ReportAlreadyStartedException.Code;

    /// <summary>A VIN that fails the standard checks, saved without a reason (roadmap 1.9, D2): 422 with the warning codes.</summary>
    public const string VinWarningCode = "vehicle.vin-warning";
    public const string LockTakeoverConflictCode = "record.lock.takeover.conflict";
    public const string ConfigurationChangedCode = ImportAgencyConfigurationCommand.ConfigurationChangedCode;

    /// <summary>The agency's report facts are not built yet (roadmap 1.21, D34): 503, never zeros.</summary>
    public const string ReportFactsBuildingCode = ReportFactsReadiness.BuildingCode;
    public const string ReportTooLargeCode = ReportTooLargeException.ErrorCode;
    public const string ReportNeedsPermissionCode = ReportNeedsPermissionException.ErrorCode;

    /// <summary>
    /// A change to a role or to the agency's structure that widens restricted access without <c>confirmRestrictedAccess</c>
    /// (roadmap 1.3R, R10): 422 with <c>permissions</c>, and <c>opens</c>, each with its module and description for a screen to show.
    /// </summary>
    public const string ConfirmationRequiredCode = Modules.Records.Application.Roles.ConfirmationRequiredException.Code;

    /// <summary>What the description of each route that can answer <see cref="ConfirmationRequiredCode"/> for the structure says of it.</summary>
    internal const string ConfirmationNote = "A change that opens restricted access, or a module limited to some units, is refused "
        + "(422 confirmation-required; permissions names what it opens and opens describes each) until it is sent again with confirmRestrictedAccess true.";

    /// <summary>A change to a retired role (roadmap 1.3R, R5): 422; reinstate it first.</summary>
    public const string RoleRetiredCode = Modules.Records.Application.Roles.RoleRetiredException.Code;

    /// <summary>Retiring a role someone holds or a setting names (roadmap 1.3R, R5): 422 with <c>holders</c> and <c>holderCount</c>, or <c>settings</c>.</summary>
    public const string RoleInUseCode = Modules.Records.Application.Roles.RoleInUseException.Code;

    /// <summary>A search that ran past its 10-second budget (roadmap 1.14, A6): 503, never a partial answer. Add a word or search one kind.</summary>
    public const string SearchTimeoutCode = SearchUnavailableException.TimeoutCode;

    /// <summary>A search that met a rebuild of the read models (roadmap 1.14, A6): 503, never "nothing found". Retry shortly.</summary>
    public const string SearchRebuildingCode = SearchUnavailableException.RebuildingCode;

    /// <summary>A search sent while the user already has <see cref="SearchApiEndpoints.SearchesAtOncePerUser"/> running (roadmap 1.14, A6): 429, nothing searched. Send it once one ends.</summary>
    public const string SearchBusyCode = "search-busy";

    /// <summary>An attachment upload whose multipart body is not the form the route reads (roadmap 1.8, A6); see the remarks.</summary>
    public const string InvalidUploadCode = "invalid-upload";

    /// <summary>An attachment upload refused because the user already has two being read, or the host its limit (roadmap 1.8, A6).</summary>
    public const string UploadBusyCode = "upload-busy";

    /// <summary>A filing packet with its files, refused because the user already has one coming, or the host its limit (roadmap 1.8, D26): 429.</summary>
    public const string DownloadBusyCode = "download-busy";

    /// <summary>An upload whose body did not arrive within the host's <c>Attachments:UploadTimeoutSeconds</c> (roadmap 1.8, A6): 408.</summary>
    public const string UploadTimeoutCode = "upload-timeout";

    /// <summary>An attachment whose bytes are not a kind the agency takes (roadmap 1.8, D9): 415.</summary>
    public const string AttachmentKindNotAllowedCode = AttachmentRefusalCodes.KindNotAllowed;

    /// <summary>A record that already holds as many attachments as the agency allows (roadmap 1.8, D6): 422.</summary>
    public const string AttachmentLimitReachedCode = AttachmentRefusalCodes.LimitReached;

    /// <summary>An attachment whose stored file failed its integrity check, so none of it was sent (roadmap 1.8, D16, A7): 500.</summary>
    public const string AttachmentIntegrityCode = AttachmentIntegrityException.Code;

    /// <summary>A problem response with a code and the trace id.</summary>
    public static IResult Problem(int status, string code, string title, string? detail = null,
        IDictionary<string, object?>? extensions = null)
    {
        var all = new Dictionary<string, object?>(extensions ?? new Dictionary<string, object?>())
        {
            ["code"] = code,
            ["traceId"] = Activity.Current?.Id,
        };
        return Results.Problem(detail: detail, statusCode: status, title: title, extensions: all);
    }

    /// <param name="scope">
    /// Where the caller looked: "agency" for incidents, arrests and citations, "jurisdiction" for the names and
    /// locations every agency in the jurisdiction shares.
    /// </param>
    /// <summary>A 400 for one field the endpoint itself refuses, in the shape a validator's refusal has.</summary>
    public static IResult Invalid(string field, string message) =>
        ForException(new ValidationException([new FluentValidation.Results.ValidationFailure(field, message)]))!;

    public static IResult NotFound(string what = "record", string scope = "agency") =>
        Problem(StatusCodes.Status404NotFound, NotFoundCode, "Not found",
            $"No {what} with that id exists in your {scope}.");

    /// <summary>A search refused because the user already has <see cref="SearchApiEndpoints.SearchesAtOncePerUser"/> running (roadmap 1.14, A6); see <see cref="SearchBusyCode"/>.</summary>
    public static IResult SearchBusy() => Problem(StatusCodes.Status429TooManyRequests, SearchBusyCode, "Too many searches at once",
        $"You already have {SearchApiEndpoints.SearchesAtOncePerUser} searches running. Wait for one to finish, then search again.");

    /// <summary>An attachment upload refused because the user or the host has as many being read as it may (roadmap 1.8, A6).</summary>
    public static IResult UploadBusy() => Problem(StatusCodes.Status429TooManyRequests, UploadBusyCode, "Too many uploads at once",
        "Too many files are being uploaded at once. Wait for one to finish, then send this one again.");

    /// <summary>A filing packet with its files, refused because the user or the host has as many under way as it may (roadmap 1.8, D26).</summary>
    public static IResult DownloadBusy() => Problem(StatusCodes.Status429TooManyRequests, DownloadBusyCode, "Too many downloads at once",
        "A packet with its files is already being put together for you, or several are for others. Wait for it to finish, then try again.");

    /// <summary>An upload whose body was still arriving when the host's time for it ran out (roadmap 1.8, A6).</summary>
    public static IResult UploadTimedOut(TimeSpan allowed) => Problem(StatusCodes.Status408RequestTimeout, UploadTimeoutCode,
        "Upload took too long",
        $"The file did not arrive within {Allowed(allowed)}. Send it again over a faster connection, or send a smaller file.");

    private static string Allowed(TimeSpan allowed) => allowed.TotalSeconds < 120
        ? $"{(int)allowed.TotalSeconds} seconds"
        : $"{(int)allowed.TotalMinutes} minutes";

    /// <summary>An attachment upload whose body is not the form the route reads (roadmap 1.8, A6), saying what is wrong.</summary>
    public static IResult InvalidUpload(string detail) =>
        Problem(StatusCodes.Status400BadRequest, InvalidUploadCode, "Upload not readable", detail);

    /// <summary>
    /// An attachment's file refused for its size or its kind (roadmap 1.8, A6), in the validation shape with the message keyed
    /// <c>Upload</c>, as the upload's validator refuses it, so a client puts it on the file field either way.
    /// </summary>
    public static IResult FileRefused(int status, string code, string title, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["Upload"] = [message] }, detail: message, statusCode: status,
            title: title, extensions: new Dictionary<string, object?> { ["code"] = code, ["traceId"] = Activity.Current?.Id });

    /// <summary>The answer to any request of a locked session but those it may make (D5).</summary>
    public static IResult SessionLocked() => Problem(StatusCodes.Status401Unauthorized, SessionLockedCode, "Session locked",
        $"{SessionLockedException.DefaultMessage} Send your password (and your code, when GET {ApiRoutes.Auth}/session says so) to " +
        $"POST {ApiRoutes.Auth}/reauthenticate, or sign out.");

    /// <summary>The answer to a privileged function whose password check is too old (D19).</summary>
    /// <remarks>The last sentence is for a page loaded before the server asked: it shows the words and has no way to ask.</remarks>
    public static IResult ReauthenticationRequired() => Problem(StatusCodes.Status401Unauthorized, ReauthenticationRequiredCode,
        "Password needed", $"{ReauthenticationRequiredException.DefaultMessage} If this page does not ask for it, reload the page and try again.");

    /// <summary>The systems routes' one answer for a key that does not work, whatever the reason (roadmap 1G.0, D28).</summary>
    public static IResult KeyInvalid() => Problem(StatusCodes.Status401Unauthorized, KeyInvalidCode, "The key is not valid",
        "Send the connection's key in the Authorization header, as Bearer and the key. If it was working before, ask the agency "
        + "whether it has been replaced or revoked.");

    /// <summary>
    /// The body for an error status that arrived without one (a challenge, a forbid, a route that did not match,
    /// a body that failed to bind), so a client always gets problem details.
    /// </summary>
    public static IResult ForStatus(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => Problem(status, UnauthenticatedCode, "Not signed in",
            "Sign in first. API requests use the same account, password and second factor as the web app."),
        StatusCodes.Status403Forbidden => Problem(status, ForbiddenCode, "Forbidden", "You don't have permission to do this."),
        StatusCodes.Status404NotFound => Problem(status, NotFoundCode, "Not found"),
        StatusCodes.Status400BadRequest => Problem(status, BadRequestCode, "Bad request",
            "The request could not be read. Check the JSON body and the route and query values."),
        StatusCodes.Status429TooManyRequests => Problem(status, RateLimitedCode, "Too many requests", "Wait a minute and try again."),
        StatusCodes.Status405MethodNotAllowed => Problem(status, MethodNotAllowedCode, "Method not allowed",
            "This route does not accept that HTTP method."),
        StatusCodes.Status415UnsupportedMediaType => Problem(status, UnsupportedMediaTypeCode, "Unsupported media type",
            "Send the body in a type this route takes, as the API document lists: application/json for most routes, "
            + "multipart/form-data for an attachment upload."),
        StatusCodes.Status413PayloadTooLarge => Problem(status, TooLargeCode, "Too large",
            "The request body is larger than this route accepts."),
        _ => Problem(status, status >= 500 ? ServerErrorCode : $"http-{status}",
            ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } phrase ? phrase : "Error"),
    };

    /// <summary>
    /// The problem for an exception a MediatR request threw, or null for one that is not the client's doing and
    /// must be reported as a server error.
    /// </summary>
    public static IResult? ForException(Exception exception) => exception switch
    {
        ValidationException validation => Validation(validation),

        // An attachment the caller may not see, or that is not served: "not found", as an id that does not exist (roadmap
        // 1.8, D12, D17, D18). The code is logged (LoggedOnlyCode) and on the audit row, never sent. Before the general
        // cases: one is an UnauthorizedAccessException, the other an InvalidOperationException.
        AttachmentWithheldException or AttachmentUnavailableException => NotFound("attachment"),

        AttachmentIntegrityException integrity => Problem(StatusCodes.Status500InternalServerError, AttachmentIntegrityCode,
            "Integrity check failed", integrity.Message),

        // Thrown instead of answered when RouteHandlerOptions.ThrowOnBadRequest is on (Development).
        BadHttpRequestException bad => ForStatus(bad.StatusCode),

        ModuleSwitchedOffException off => Problem(StatusCodes.Status403Forbidden, ModuleSwitchedOffCode, "Module switched off",
            off.Message, new Dictionary<string, object?>
            {
                ["module"] = off.Module.Key,
                ["moduleName"] = off.Module.Name,
                ["dependsOn"] = off.Cause.Key == off.Module.Key ? null : off.Cause.Key,
                ["dependsOnName"] = off.Cause.Key == off.Module.Key ? null : off.Cause.Name,
            }),

        // A report, or a part of one, that needs a permission the reader lacks (roadmap 1.21, D11): which one, so a screen
        // can say so instead of "forbidden".
        ReportNeedsPermissionException needs => Problem(StatusCodes.Status403Forbidden, needs.Code, "Forbidden", needs.Message,
            new Dictionary<string, object?> { ["permission"] = needs.Permission }),

        // SessionGateBehavior's, for a session locked between the middleware's check and the request's (D5).
        SessionLockedException => SessionLocked(),
        // ReauthenticationBehavior's (D19): the client asks for the password and sends the request again.
        ReauthenticationRequiredException => ReauthenticationRequired(),
        // The gate's, for a session that ended between the middleware's check and the request's: as for its cookie.
        SessionEndedException => ForStatus(StatusCodes.Status401Unauthorized),

        // An administrator's own password, which user administration does not reset (the owner's ruling of 13 December, classic
        // B1a): where they change it, with the check of their current password.
        OwnPasswordResetRefusedException own => Problem(StatusCodes.Status403Forbidden, OwnPasswordResetRefusedException.Code, "Forbidden",
            own.Message, new Dictionary<string, object?> { ["setPasswordPath"] = Pages.Account.SetPasswordModel.PagePath }),

        // And their own authenticator app (the owner's ruling of 13 December, classic B1b): where they reset it, with the check
        // of their second factor.
        OwnAuthenticatorResetRefusedException ownApp => Problem(StatusCodes.Status403Forbidden, OwnAuthenticatorResetRefusedException.Code,
            "Forbidden", ownApp.Message, new Dictionary<string, object?> { ["mfaPath"] = Middleware.MfaEnforcementMiddleware.EnrollmentPath }),

        // A demo account, protected while the demo runs (the owner's ruling of 12 December, classic B1a), by the code it names.
        DemoAccountRefusedException demo => Problem(StatusCodes.Status403Forbidden, DemoAccountRefusedException.Code, "Forbidden", demo.Message),

        // A save refused by a separation rule the agency enforces (roadmap 1.3 PR 7c, D27), naming the rule.
        SeparationOfDutiesRefusedException separated => Problem(StatusCodes.Status403Forbidden, SeparationOfDutiesRefusedException.Code,
            "Forbidden", separated.Message, new Dictionary<string, object?> { ["rule"] = separated.Rule }),

        // AuthorizationBehavior's message is for the user; one the framework throws (file access) may name a path.
        UnauthorizedAccessException denied => Problem(StatusCodes.Status403Forbidden, ForbiddenCode, "Forbidden",
            IsOurs(denied) ? denied.Message : "You don't have permission to do this."),

        // Not the client's fault and not a server bug: the audit trail could not record the read (CJIS AU-2, AU-12).
        AuditUnavailableException unavailable => Problem(StatusCodes.Status503ServiceUnavailable, AuditUnavailableCode,
            "Audit log unavailable", unavailable.Message),

        DemoLimitExceededException limit => Problem(StatusCodes.Status429TooManyRequests, DemoLimitCode, "Demo limit reached", limit.Message),

        // Past the hourly limit of identifier lookups (roadmap 1.4 PR 6b2): when another may be made, so a client can say so.
        AuditLookupLimitExceededException lookups => Problem(StatusCodes.Status429TooManyRequests, AuditLookupLimitCode,
            "Identifier lookup limit reached", lookups.Message, new Dictionary<string, object?>
            {
                ["limit"] = lookups.Limit,
                ["retryAfterSeconds"] = lookups.RetryAfter is { } wait ? (int)Math.Ceiling(wait.TotalSeconds) : null,
            }),

        DbUpdateConcurrencyException => Problem(StatusCodes.Status409Conflict, ConcurrencyCode, "Changed by someone else",
            "The record was changed by another user since you read it. Read it again and reapply your change."),

        // A save sent with an expectedVersion older than the record's (1.25 PR 5): the same answer as above.
        RecordVersionConflictException stale => Problem(StatusCodes.Status409Conflict, ConcurrencyCode, "Changed by someone else", stale.Message),

        PossibleDuplicateNameException duplicate => PossibleDuplicate(duplicate),

        PossibleDuplicatePropertyException duplicate => PossibleDuplicate(duplicate),

        PossibleDuplicateVehicleException duplicate => PossibleDuplicate(duplicate),

        PossibleDuplicateLocationException duplicate => PossibleDuplicate(duplicate),

        ReportPossibleDuplicatesException questions => PossibleDuplicates(questions),

        // The start key of a report already saved from a request that differed (E22): which report, the caller's own.
        ReportAlreadyStartedException started => Problem(StatusCodes.Status409Conflict, ReportAlreadyStartedCode, "Report already saved",
            started.Message, new Dictionary<string, object?> { ["incidentId"] = started.IncidentId, ["recordNumber"] = started.RecordNumber }),

        // The VIN's warnings (codes, never the VIN), so a screen can ask for the reason to keep it (roadmap 1.9, D2).
        VinWarningsException vin => Problem(StatusCodes.Status422UnprocessableEntity, vin.Code, "Check the VIN", vin.Message,
            new Dictionary<string, object?> { ["warnings"] = vin.Warnings }),

        DomainException domain when IsLockConflict(domain) =>
            Problem(StatusCodes.Status409Conflict, domain.Code, "Record lock", domain.Message),

        // A takeover that lost a race with another takeover or a save is a conflict, like the lock refusals.
        // (A takeover the agency's LockTakeoverRoles does not allow is an UnauthorizedAccessException: a 403.)
        DomainException { Code: LockTakeoverConflictCode } lost =>
            Problem(StatusCodes.Status409Conflict, lost.Code, "Record lock", lost.Message),

        // What keeps a citation from being issued, as the page lists it (spec decision 11).
        CitationNotReadyToIssueException incomplete => Problem(StatusCodes.Status422UnprocessableEntity, incomplete.Code,
            "Citation not ready to issue", incomplete.Message,
            new Dictionary<string, object?> { ["problems"] = incomplete.Problems }),

        // A batch of custody acts refused (roadmap 1.11, D9): nothing was recorded, and each item refused is named by its tag (or
        // the id sent, for an item not found) with its rule's code, so a scan station marks the bags to set aside.
        Modules.Records.Application.Evidence.Items.EvidenceBatchRefusedException batch => Problem(StatusCodes.Status422UnprocessableEntity, batch.Code, "Refused", batch.Message,
            new Dictionary<string, object?> { ["refusals"] = batch.Refusals }),

        // A boundary file nothing was loaded from (roadmap 1.12, D16): what was wrong, by feature or line, for whoever sent it.
        AreaImportRefusedException boundaries => Problem(StatusCodes.Status422UnprocessableEntity, boundaries.Code, "File refused", boundaries.Message,
            new Dictionary<string, object?> { ["problems"] = boundaries.Problems }),

        // A boundary version somebody put in force meanwhile, and one whose date is another's (roadmap 1.12, D14): read them again.
        DomainException { Code: AreaLayerVersion.NotDraftCode or AreaLayerVersion.DateTakenCode or AreaLayerVersion.ReplacesCode } version =>
            Problem(StatusCodes.Status409Conflict, version.Code, "Boundaries not changed", version.Message),

        // The Texas DPS NIBRS addendum for an agency outside Texas (roadmap 1.2): no such segment exists for it, as the
        // specification's API table says. The domain's code, so a client can tell it from an incident that is not there.
        DomainException { Code: TexasNibrsAvailability.UnavailableCode } texas =>
            Problem(StatusCodes.Status404NotFound, texas.Code, "Not found", texas.Message),

        // Fields of an agency's own, where they are not switched on (roadmap 4.11, D17): the page does not exist for it yet.
        DomainException { Code: AddedFieldsAvailability.UnavailableCode } addedFields =>
            Problem(StatusCodes.Status404NotFound, addedFields.Code, "Not found", addedFields.Message),

        // An item a NIBRS submission route names that is not in the submission (roadmap 1.15 PR 6a): a child the route names
        // under its parent, so a 404 as the parent's would be.
        DomainException { Code: NibrsSubmission.ItemNotFoundCode } item =>
            Problem(StatusCodes.Status404NotFound, NotFoundCode, "Not found", item.Message),

        // A public output built again at issue differs from what was prepared (roadmap 1.21, D40): prepare it again.
        DomainException { Code: PublicOutputCodes.Changed } changed =>
            Problem(StatusCodes.Status409Conflict, changed.Code, "Changed since prepared", changed.Message),

        // The agency's configuration changed between an import's preview and the import: preview again.
        DomainException { Code: ConfigurationChangedCode } changed =>
            Problem(StatusCodes.Status409Conflict, changed.Code, "Configuration changed", changed.Message),

        // A second read-model rebuild while one runs for the jurisdiction: wait for it, then run it again if still needed.
        DomainException { Code: Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsHandler.AlreadyRunningCode } running =>
            Problem(StatusCodes.Status409Conflict, running.Code, "Rebuild already running", running.Message),

        // Two seeds of the evidence defaults at once (roadmap 1.11): seed again, and only what is still missing is added.
        DomainException { Code: Modules.Records.Application.Evidence.Locations.EvidenceDefaults.ChangedMeanwhileCode } seeded =>
            Problem(StatusCodes.Status409Conflict, seeded.Code, "Changed meanwhile", seeded.Message),

        // A record's access list is no longer the one the change started from (roadmap 1.3R PR 10): read it again.
        DomainException { Code: Modules.Records.Application.Restrictions.RecordAccessListCodes.Changed } listed =>
            Problem(StatusCodes.Status409Conflict, listed.Code, "Changed meanwhile", listed.Message),

        // A second count of a location one is already open of (roadmap 1.11, D19): open it when that one is completed or cancelled.
        DomainException { Code: Modules.Records.Application.Evidence.Inventories.EvidenceInventoryCodes.AlreadyOpen } counted =>
            Problem(StatusCodes.Status409Conflict, counted.Code, "Count already open", counted.Message),

        // A disposition's terms changed since the caller read them (roadmap 1.11, D14): read it again before signing off or deciding.
        DomainException { Code: Modules.Records.Domain.Evidence.EvidenceDispositionCodes.TermsChanged } changed =>
            Problem(StatusCodes.Status409Conflict, changed.Code, "Changed meanwhile", changed.Message),

        // A disposal of field contacts already decided, whose contacts are not all to be disposed of now, or that met another save of one (roadmap
        // 1.17, D20): nothing was removed; read it again.
        DomainException { Code: Modules.Records.Domain.Entities.FieldContactDisposal.NotOpenCode or Modules.Records.Domain.Entities.FieldContactDisposal.SelectionChangedCode
            or Modules.Records.Domain.Entities.FieldContactDisposal.BusyCode } disposal =>
            Problem(StatusCodes.Status409Conflict, disposal.Code, "Not disposed of", disposal.Message),

        // A suggestion somebody else answered, is accepting now, or that nothing waits for any more (roadmap 1G.0, D15): read it again.
        DomainException { Code: InterfaceSuggestion.AnsweredCode or InterfaceSuggestion.BeingAcceptedCode or InterfaceSuggestion.SettledCode } answered =>
            Problem(StatusCodes.Status409Conflict, answered.Code, "Answered meanwhile", answered.Message),

        // A link refused because of the incident (1.25 PR 8): which one, so a screen puts the message on that link.
        IncidentLinkRefusedException link => Problem(StatusCodes.Status422UnprocessableEntity, link.Code, "Refused", link.Message,
            new Dictionary<string, object?> { ["incidentId"] = link.IncidentId, ["incidentRecordNumber"] = link.IncidentRecordNumber }),

        AggregateDomainException many => Problem(StatusCodes.Status422UnprocessableEntity, many.Code, "Refused",
            string.Join(" ", many.Errors.Select(e => e.Message))),

        // What an outside system's connection does not allow now, and an identifier it used for another message (1G.0 PR 11).
        InterfaceCallRefusedException { Code: InterfaceCallRefusedException.KeyInvalidCode } => KeyInvalid(),
        InterfaceCallRefusedException refused => Problem(StatusCodes.Status403Forbidden, refused.Code, "Not allowed", refused.Message),
        InterfaceMessageIdReusedException reused => Problem(StatusCodes.Status409Conflict, reused.Code, "Identifier already used", reused.Message,
            new Dictionary<string, object?> { ["messageId"] = reused.FirstMessageId }),

        // A lookup of the state's system (roadmap 1G.1): too many for now, the way to it is down, it could not be logged, or its answers are gone. The rest are 422s.
        LookupRefusedException { Code: LookupRefusedException.LimitCode } many => Problem(StatusCodes.Status429TooManyRequests, many.Code, "Too many lookups", many.Message),
        LookupRefusedException { Code: LookupRefusedException.SwitchDownCode } down =>
            Problem(StatusCodes.Status503ServiceUnavailable, down.Code, "Lookups are not connected", down.Message),
        LookupNotLoggedException unsaved => Problem(StatusCodes.Status503ServiceUnavailable, unsaved.Code, "Not sent", unsaved.Message),
        LookupEndedException ended => Problem(StatusCodes.Status410Gone, ended.Code, "No longer held", ended.Message),

        DomainException domain => Problem(StatusCodes.Status422UnprocessableEntity, domain.Code, "Refused", domain.Message),

        // A DPS file that is not the workbook it should be, or holds rows that cannot be read (roadmap 1.25 PR 14): the
        // reader's message says what to upload instead, as the Charges screen shows it.
        Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes.DpsOffenseCodeFileException file =>
            Problem(StatusCodes.Status422UnprocessableEntity, DpsFileRefusedCode, "File refused", file.Message),

        // A search that could not finish (roadmap 1.14, A6): too slow, or the read models were being rebuilt. Never in part.
        SearchUnavailableException search => Problem(StatusCodes.Status503ServiceUnavailable, search.Code,
            search.Code == SearchRebuildingCode ? "Lists being rebuilt" : "Search took too long", search.Message),

        // Reports (roadmap 1.21, D34): not built yet is not the client's fault and passes; too large is narrowed by the client.
        ReportFactsBuildingException building => Problem(StatusCodes.Status503ServiceUnavailable, building.Code,
            "Figures are being prepared", building.Message),
        ReportTooLargeException tooLarge => Problem(StatusCodes.Status422UnprocessableEntity, tooLarge.Code, "Report too large", tooLarge.Message),
        ReportCellNotFoundException => NotFound("report cell"),
        // A record a public table would count carries a restriction the public rules do not classify yet (D37).
        UnclassifiedRestrictionException unclassified => Problem(StatusCodes.Status422UnprocessableEntity, unclassified.Code, "Refused",
            unclassified.Message),

        // A change that would leave an agency with no administrator on a day, today or later (1.3 PR 7b, 1.3R's R14), and the first such day:
        // a valid change the agency's state refuses, as a save based on an old version is.
        LastAdministratorRefusedException last => Problem(StatusCodes.Status409Conflict, LastAdministratorRefusedException.Code,
            "Last administrator", last.Message,
            new Dictionary<string, object?> { ["date"] = last.Date }),

        // Roles as data (roadmap 1.3R): restricted access widened without the request's confirmation, named so a screen asks
        // for it (R10); a change to a retired role (R5); and retiring a role in use (R5).
        Modules.Records.Application.Roles.ConfirmationRequiredException confirm => Problem(StatusCodes.Status422UnprocessableEntity,
            ConfirmationRequiredCode, "Confirmation required", confirm.Message,
            new Dictionary<string, object?>
            {
                ["permissions"] = confirm.Permissions,
                ["opens"] = confirm.Permissions.Select(PermissionCatalog.Describe)
                    .Select(p => new
                    {
                        permission = p.Permission, area = p.Area, description = p.Description,
                        reason = confirm.Reasons.GetValueOrDefault(p.Permission),
                    }).ToList(),
            }),
        Modules.Records.Application.Roles.RoleRetiredException retired => Problem(StatusCodes.Status422UnprocessableEntity,
            RoleRetiredCode, "Role retired", retired.Message),
        // Retiring a role in use (R5): who holds it, or which settings name it, so a screen names them.
        Modules.Records.Application.Roles.RoleInUseException inUse => Problem(StatusCodes.Status422UnprocessableEntity,
            RoleInUseCode, "Role in use", inUse.Message,
            inUse.Settings.Count > 0
                ? new Dictionary<string, object?> { ["settings"] = inUse.Settings }
                : new Dictionary<string, object?> { ["holders"] = inUse.Holders, ["holderCount"] = inUse.HolderCount }),

        InvalidOperationException invalid when IsOurs(invalid) && IsNotFound(invalid) => NotFoundFrom(invalid.Message),

        InvalidOperationException invalid when IsOurs(invalid) =>
            Problem(StatusCodes.Status422UnprocessableEntity, "refused", "Refused", invalid.Message),

        _ => null,
    };

    /// <summary>
    /// The code of a refusal the client is answered without (an attachment withheld or not served, answered as not found),
    /// for the log; null for any other exception.
    /// </summary>
    public static string? LoggedOnlyCode(Exception exception) => exception switch
    {
        AttachmentWithheldException => AttachmentWithheldException.Code,
        AttachmentUnavailableException => AttachmentUnavailableException.Code,
        _ => null,
    };

    /// <summary>
    /// A validator's refusal: 400 <c>validation</c>, with <c>errors</c> keyed by the validator's property names. An
    /// attachment upload's file refused for its size or its kind is answered with the status its code names instead (roadmap
    /// 1.8, A6, D9: 413 <c>too-large</c>, 415 <c>attachment-kind-not-allowed</c>), with every error of the refusal, so a
    /// client puts each on its field as for any validation failure.
    /// </summary>
    private static IResult Validation(ValidationException validation)
    {
        var errors = validation.Errors
            .GroupBy(e => e.PropertyName ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
        var (status, code, title, detail) =
            validation.Errors.Any(e => e.ErrorCode == AddAttachmentValidator.TooLargeCode)
                ? (StatusCodes.Status413PayloadTooLarge, TooLargeCode, "Too large", "The file is larger than allowed.")
            : validation.Errors.Any(e => e.ErrorCode == AttachmentRefusalCodes.KindNotAllowed)
                ? (StatusCodes.Status415UnsupportedMediaType, AttachmentKindNotAllowedCode, "File kind not allowed",
                    "The file is not a kind this agency takes as attachments.")
            : (StatusCodes.Status400BadRequest, ValidationCode, "Validation failed", "One or more fields are not valid.");
        return Results.ValidationProblem(errors, detail: detail, statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = code, ["traceId"] = Activity.Current?.Id });
    }

    /// <summary>
    /// The domain's lock refusals: held by another user, or not held by the caller. Not the takeover codes
    /// (<c>record.lock.takeover.*</c>): a missing reason, a lock that is free or already yours (422), and the race
    /// (<c>record.lock.takeover.conflict</c>), which <see cref="ForException"/> answers as a conflict of its own.
    /// </summary>
    public static bool IsLockConflict(DomainException exception) => LockConflictCodes.Contains(exception.Code);

    private static readonly HashSet<string> LockConflictCodes = new(StringComparer.Ordinal)
    {
        "record.locked",
        "record.lock.required",
        "record.lock.ownership",
        "record.lock.release.denied",
    };

    /// <summary>
    /// The duplicate check that stopped a name create or edit (issue #128), with what the UI's possible-matches panel
    /// shows: the candidates, best first, each with the evidence and what the user may do about it (<c>action</c>:
    /// 1 confirm, 2 confirm with a reason, 3 blocked). The candidates carry no SSN or licence number. Nothing was saved.
    /// </summary>
    private static IResult PossibleDuplicate(PossibleDuplicateNameException duplicate) =>
        Problem(StatusCodes.Status409Conflict,
            duplicate.IsBlocked ? NameDuplicateBlockedCode : NamePossibleDuplicateCode,
            duplicate.IsBlocked ? "Existing name has to be used" : "Possible duplicate name",
            duplicate.Message,
            new Dictionary<string, object?>
            {
                ["matches"] = duplicate.Matches,
                ["blocked"] = duplicate.IsBlocked,
                ["reasonRequired"] = duplicate.ReasonRequired,
                ["reasonMissing"] = duplicate.ReasonMissing,
            });

    /// <summary>
    /// The duplicate check that stopped a property item create (roadmap 1.10, D9): the strong candidates, best first,
    /// with the evidence. The candidates carry no serial or owner-applied number, only that they match. Send the
    /// create again naming every candidate in <c>reviewedMatchItemIds</c>, and with <c>notDuplicateReason</c> when
    /// <c>reasonRequired</c> (<c>reasonMissing</c>: every candidate was reviewed, the reason was not given). Nothing was saved.
    /// </summary>
    /// <param name="withheld">For a caller whose roles may add property but not read the index: no candidates at all.
    /// Such a caller cannot review a match, so cannot name it in <c>reviewedMatchItemIds</c> either; someone who may
    /// read the index adds the item.</param>
    public static IResult PossibleDuplicate(PossibleDuplicatePropertyException duplicate, bool withheld = false) =>
        Problem(StatusCodes.Status409Conflict, PropertyPossibleDuplicateCode, "Possible duplicate property item",
            withheld
                ? "This item may already be in the property index. Your roles may not read the index, so someone who can must review the matches and add it."
                : duplicate.Message,
            new Dictionary<string, object?>
            {
                ["matches"] = withheld ? Array.Empty<PropertyMatchCandidateDto>() : duplicate.Matches,
                ["reasonRequired"] = duplicate.ReasonRequired,
                ["reasonMissing"] = duplicate.ReasonMissing,
            });

    /// <summary>
    /// The duplicate check that stopped a vehicle create, a save that set or changed the VIN, or a restore (roadmap 1.9,
    /// D10): the candidates, best first, with the evidence and no VIN, plate or owner-applied number. Send the request
    /// again naming every candidate in <c>reviewedMatchVehicleIds</c>, and with <c>notDuplicateReason</c> when
    /// <c>reasonRequired</c>. When <c>blocked</c>, the agency refuses a second vehicle with this VIN and no reason
    /// overrides it: use the vehicle offered. Nothing was saved.
    /// </summary>
    /// <param name="withheld">For a caller whose roles may write vehicles but not read the index: no candidates, and
    /// a message that names no record. Such a caller cannot review a match.</param>
    public static IResult PossibleDuplicate(PossibleDuplicateVehicleException duplicate, bool withheld = false) =>
        Problem(StatusCodes.Status409Conflict, VehiclePossibleDuplicateCode,
            duplicate.Blocked ? "Existing vehicle has to be used" : "Possible duplicate vehicle",
            withheld
                ? "This vehicle may already be in the vehicle index. Your roles may not read the index, so someone who can must review the matches."
                : duplicate.Message,
            new Dictionary<string, object?>
            {
                ["matches"] = withheld ? Array.Empty<VehicleMatchCandidateDto>() : duplicate.Matches,
                ["blocked"] = duplicate.Blocked,
                ["vinIndexed"] = duplicate.VinIndexed,
                ["reasonRequired"] = duplicate.ReasonRequired,
                ["reasonMissing"] = duplicate.ReasonMissing,
            });

    /// <summary>
    /// The duplicate check that stopped a location's create or changed address (roadmap 1.12, D12), asked for with <c>checkMatches</c>: the
    /// strong matches, best first, as the caller's screens show them. Send the request again naming every one in
    /// <c>confirmedDifferentFrom</c>, or use the location that is there. Nothing was saved.
    /// </summary>
    private static IResult PossibleDuplicate(PossibleDuplicateLocationException duplicate) =>
        Problem(StatusCodes.Status409Conflict, LocationPossibleDuplicateCode, "Possible duplicate location", duplicate.Message,
            new Dictionary<string, object?> { ["matches"] = duplicate.Matches });

    /// <summary>
    /// The duplicate questions that stopped the save of a whole new report (roadmap 4.13, entry by type, E21), all at once, each in
    /// the shape its own check answers with: <c>place.matches</c> as <c>location.possible-duplicate</c> lists them (answer by
    /// naming each in <c>place.new.confirmedDifferentFrom</c>); <c>people[]</c> by the page's <c>ref</c>, each with the
    /// <c>matches</c>, <c>blocked</c>, <c>reasonRequired</c> and <c>reasonMissing</c> of <c>name.possible-duplicate</c> (answer in
    /// that person's <c>new.reviewedMatchNameIds</c> and <c>new.notDuplicateReason</c>) and <c>sameAsEntries</c>, the other new
    /// entries of the request that may be the same person (answer in <c>differentFromRefs</c>); and <c>reports</c>, as
    /// <c>POST /incidents/possible-duplicates</c> lists them (answer in <c>notTheSameReportAs</c>); <c>property[]</c> and
    /// <c>vehicles[]</c> by the page's <c>ref</c>, each with what <c>property.possible-duplicate</c> and
    /// <c>vehicle.possible-duplicate</c> answer with (answer in that entry's <c>new.reviewedMatchItemIds</c> or
    /// <c>new.reviewedMatchVehicleIds</c> and <c>new.notDuplicateReason</c>), a vehicle's <c>vinWarnings</c> as codes (answer in
    /// <c>new.vinOverrideReason</c>) and <c>sameAsEntries</c> as for people. "Use this one" is the same
    /// request with the record's id in place of the new entry. Nothing was saved and no number was taken.
    /// </summary>
    private static IResult PossibleDuplicates(ReportPossibleDuplicatesException questions) =>
        Problem(StatusCodes.Status409Conflict, ReportPossibleDuplicatesCode, "Possible duplicates", questions.Message,
            new Dictionary<string, object?>
            {
                ["place"] = questions.Place is null ? null : new { matches = questions.Place },
                ["people"] = questions.People,
                ["reports"] = questions.Reports,
                ["property"] = questions.Property,
                ["vehicles"] = questions.Vehicles,
            });

    /// <summary>
    /// Names, on a problem, the part of the entry page a refusal of a whole new report came from (E20): <c>part</c> is
    /// <c>report</c>, <c>place</c>, <c>people[1]</c>, <c>charges</c>, <c>property[0]</c>, <c>vehicles[0]</c>, <c>offenses[0]</c>,
    /// <c>offenders[0]</c> (<c>offenders</c> for the unknown one), <c>victims[0]</c>, <c>familyViolence</c>, <c>filledAnswers[0]</c>
    /// or <c>narrative</c>. Any other problem is left as it is.
    /// </summary>
    public static IResult WithPart(IResult problem, Exception exception)
    {
        if (StartReportParts.Of(exception) is { } part && problem is Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult details)
            details.ProblemDetails.Extensions["part"] = part;
        return problem;
    }

    public static IResult ServerError() => Problem(StatusCodes.Status500InternalServerError, ServerErrorCode,
        "Something went wrong", "The request failed on the server. Quote the trace id if you report it.");

    /// <summary>
    /// A handler's "Location record not found." about a record other than the one the route addresses (a place or
    /// owner named in the body, the item to link, or the item a report's copy is refreshed from), once the endpoint
    /// has made sure the route's own record is there: a 422, so a client does not take that record for gone. Null for
    /// any other exception.
    /// </summary>
    public static IResult? ForReferencedRecord(Exception exception) =>
        exception is InvalidOperationException && IsOurs(exception) && IsNotFound(exception)
            ? Problem(StatusCodes.Status422UnprocessableEntity, "refused", "Refused",
                $"{exception.Message} The record the route names is there; check the other records the request refers to.")
            : null;

    /// <summary>
    /// Handlers throw <see cref="InvalidOperationException"/> with a message written for the user (the UI shows it).
    /// Only those are passed on: one thrown by the framework (EF Core, the container) may name internals.
    /// </summary>
    private static bool IsOurs(Exception exception) => RequestExceptionClassifier.IsOurs(exception);

    /// <summary>
    /// The 404 for a handler's "Name record not found.": the record named, looked up in the caller's agency, or in
    /// the jurisdiction for the names, locations and property items its agencies share.
    /// </summary>
    private static IResult NotFoundFrom(string message)
    {
        var what = RequestExceptionClassifier.NotFoundRecordType(message);
        return NotFound(what, what is "name" or "location" or "property item" or "vehicle" or "plate" or "person link" or "nickname" ? "jurisdiction" : "agency");
    }

    /// <summary>"Incident not found.", "Incident record not found.", "Property item not found.", "Protection order not found.": the record is gone or out of reach.</summary>
    /// <remarks>Not "One or more charges were not found.", which is about the request, not the record addressed.</remarks>
    private static bool IsNotFound(Exception exception) => RequestExceptionClassifier.IsNotFound(exception.Message);
}

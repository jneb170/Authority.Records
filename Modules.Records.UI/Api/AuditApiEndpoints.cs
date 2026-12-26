using MediatR;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Commands.AcknowledgeAuditAlert;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Commands.VerifyAuditIntegrity;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The audit log, its integrity and the agency's audit settings over HTTP (roadmap 1.4 PR 6a and 6b;
/// <c>Documents/specs/1.4-complete-audit.md</c>, "Reading the audit log" and "Alerting"): searching the log, the status with
/// the open alerts, an on-demand verification, acknowledging an alert (and the break it is about) with a reason, and reading
/// and changing the audit settings. Each endpoint sends one MediatR request and decides nothing: who may see and do what (D20), what a reader
/// is shown of the logs the agency shares, the reason's rules, the throttle, and the audit row each call writes are the
/// requests'.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> <c>audit.read</c> (Command, the Auditor and the administrator by default) searches the log, reads the
/// status and verifies; the search lists entries about the audit log itself (its reads, its integrity, its settings) only
/// for <c>audit.manage</c>, in the query (D20);
/// <c>audit.manage</c> (the administrator alone by default, never Command) acknowledges an alert and reads and changes the
/// settings. A reader without <c>audit.manage</c> is told that a break or alert is there, not what was found nor who
/// acknowledged it and why (the owner's ruling of 8 December 2026 on PR 5e). The agency is the caller's own: nothing in a
/// route or body chooses another, and the logs the agency shares with others (its jurisdiction's change log, the system's
/// logs, the integrity records, the audit trail as a whole) are shown only as healthy or not, their alerts Super's to see
/// and acknowledge, which no route here does.</para>
/// <para><b>Errors.</b> A caller without the permission is a 403 before anything is read. An alert that is not there, is
/// another agency's, is on a shared log, or whose record does not check out (Super's to close) is a 404 that does not tell
/// them apart. A reason out of bounds, an alert already acknowledged or one whose break's record does not check out is a 400.
/// A read (the status, the settings) whose audit row cannot be written is a 503 <c>audit-unavailable</c> and shows nothing;
/// so is an acknowledgement whose own entry cannot be written, and nothing is acknowledged. A verification and a settings
/// change are commands, as the pipeline classifies them: their row failing is logged, and they answer as they would. An
/// identifier lookup past the agency's hourly limit for each user, or with the lookup switched off, is a 429
/// <c>audit-lookup-limit</c> (roadmap 1.4 PR 6b2), recorded like any other refusal.</para>
/// <para><b>Contracts.</b> The bodies live here, as the other areas added since 1.18 keep theirs. The reason travels only in a
/// body, and it is kept (in the trail and the accounts database) with an SSN- or phone-shaped number typed into it replaced
/// by its token; anything else typed into it is kept as typed. A search's identifier travels only in its body too, and is
/// kept only as its token; its message text is not kept at all.</para>
/// </remarks>
public static class AuditApiEndpoints
{
    public static RouteGroupBuilder MapAuditApi(this RouteGroupBuilder api)
    {
        var audit = api.MapGroup("/audit").WithTags("Audit");

        audit.MapGet("/status", (ISender sender, CancellationToken ct) => sender.Send(new GetAuditStatusQuery(), ct))
            .WithSummary("The audit trail's integrity as the agency's audit readers see it, with its open alerts")
            .WithDescription("Needs audit.read. logs holds the agency's own access log in full: how far it is sealed, verified and "
                + "trimmed by retention, its open and acknowledged breaks. sharedLogs names each log the agency shares with others "
                + "(its jurisdiction's change log, the system's change and access logs, the integrity records, the audit trail as a "
                + "whole) and says only whether it is healthy. alerts lists the open alerts on the agency's own access log, newest "
                + "first; acknowledgeable says the alert is the agency's to acknowledge, which needs audit.manage (POST "
                + "/audit/alerts/{id}/acknowledgements), and recordAltered that its record in the accounts database does not check "
                + "out, so only Super may close it. A break's "
                + "or an alert's detail, and who acknowledged a break and why, are null unless the caller holds audit.manage. "
                + "healthy is false while any log shown has an open break or alert. Audited as an audit read.");

        audit.MapPost("/verifications", (ISender sender, CancellationToken ct) => sender.Send(new VerifyAuditIntegrityCommand(), ct))
            .WithSummary("Verify the agency's audit logs now, then read the status")
            .WithDescription("Needs audit.read. Checks the entries added since the last trusted verification to the agency's "
                + "access log and its jurisdiction's change log, as the daily run would; the weekly check of every entry stays the "
                + "scheduled run's. At most once a minute for each agency: verified is false when the minute has not passed, or "
                + "another verification is running, and nextAllowedUtc says when to try again. status is the same answer as GET "
                + "/audit/status, after the verification. No body. Audited as an audit read.");

        audit.MapPost("/alerts/{id:guid}/acknowledgements", AcknowledgeAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acknowledge an open alert on the agency's own access log, with the reason")
            .WithDescription("Needs audit.manage. reason is 10 to 500 characters (errors.Reason); an SSN- or phone-shaped "
                + "number typed into it is kept only as its token, anything else as typed, so name no one in it. An alert about a break records the break as a known exception: the verifier keeps "
                + "checking every entry before and after it and reports it as acknowledged, and retention may remove the entries "
                + "after it once they are past the cutoff; the break's record and its BreakDetected entry stay. An alert already "
                + "acknowledged, or whose break's record does not check out, is a 400 under errors.AlertId. An alert that is not "
                + "there, is another agency's, is on a log the agency shares, or whose own record does not check out (recordAltered "
                + "in the status: only Super may close it) is a 404. The acknowledgement is written to the audit "
                + "log first: when it cannot be, the call is a 503 audit-unavailable and nothing is acknowledged. A verification "
                + "recording the same break further at that moment makes it a 409 concurrency: nothing is acknowledged, though its "
                + "entry stays in the audit log (written first), so read the status and try again.");

        audit.MapPost("/entries/search", (SearchAuditEntriesBody body, ISender sender, CancellationToken ct) =>
                sender.Send(body.ToQuery(), ct))
            .WithSummary("Search the agency's audit log")
            .WithDescription("Needs audit.read. The rows of the caller's agency, and the jurisdiction's rows that belong to no "
                + "agency (changes to the shared name and location index, system work), as the Logs page lists them, newest first "
                + "by default. Entries recording reads of the audit log itself (category AuditRead), what the trail's own "
                + "protection found (Integrity: verifications, breaks, alerts and their acknowledgements) and changes to the audit "
                + "settings are listed only for holders of audit.manage. A POST, so a session id, an address or a record number "
                + "never travels in a URL; it changes nothing, and is itself recorded as an audit read. Filters, each optional "
                + "and matched exactly: category (Change, Access for every row that is not a change, or one kind: View, Search, "
                + "List, Print, Export, Report, Admin, Reference, Command for a refused or failed change, Authentication, Account, "
                + "AuditRead, Integrity), outcome (Succeeded, Denied, Rejected, NotFound, Conflict, Cancelled, Failed), source "
                + "(Web, Api, System), severity, recordType and actionType (the row's own), userId, from and to (instants, with "
                + "their offset), sessionId (to follow a session from its sign-in), correlationId (one request: its access entry "
                + "and the changes its save wrote) and clientAddress. recordNumber finds the rows about a record: those naming it "
                + "and those listing it among the records a search returned, an export contained or a request named, so who "
                + "viewed, searched for, printed or exported it is one search. A record listed in a row is matched only when the "
                + "caller may see it in full, and an entry that only lists it is found only when its own message and payload are "
                + "not withheld from the caller, so no entry is found because it listed a restricted record, and none ties a "
                + "restricted record to the one asked for: a caller who may not see all of them can find fewer than there are. subjectRecordType "
                + "(given only with recordNumber: Incident, Arrest, Citation, Name, Location, PropertyItem, Vehicle, "
                + "ProtectionOrder, Warrant, or another type the log names) says which record the number is (an incident from "
                + "an arrest of the same number). messageContains is text the entry's message contains, in any letter case "
                + "(never its payload), and needs from and to at most " + AuditLogSearchRequestValidator.MaxTextSearchDays
                + " days apart, an hour more across a clock change (errors[\"Request.SearchText\"]). identifier with identifierKind (one of "
                + string.Join(", ", AuditIdentifierLookups.Kinds) + "; a date of birth as yyyy-MM-dd) finds the entries "
                + "holding that identifier's token: the searches that asked for it, the records' details that held it, the "
                + "reasons typed with it. For a caller from whom an entry's text can be withheld, the newest 500 matching "
                + "entries are checked, by text or identifier: narrow from and to to reach older ones. The identifier travels "
                + "only in this body; the entry this search writes holds its "
                + "token, never the value. Each user may look up " + ConfigurationKeys.DefaultAuditIdentifierLookupsPerHour
                + " different identifiers an hour by default (the agency's identifierLookupsPerHour, GET /audit/settings); the "
                + "same identifier again within its hour (the next page, another filter) is not counted again. Past the limit "
                + "the search is a 429 audit-lookup-limit with limit and retryAfterSeconds (and a Retry-After header), and is still "
                + "recorded. page is from 1 (past the "
                + "last, the last), pageSize from 1 to " + ListPaging.MaxPageSize + " (default " + ListPaging.DefaultPageSize
                + "), sort one of OccurredOnUtc, Severity, RecordType, ActionType, EventType, descending "
                + "true by default. A value no entry can hold is a 400 under errors[\"Request.<Field>\"]. Each item says how "
                + "the attempt ended (outcome), where it came from (source, clientAddress, sessionId) and its correlationId; a "
                + "change's accessOutcome is the outcome of the access entry its request wrote, so a print's or export's "
                + "\"prepared\" entry says whether the copy was handed over (Succeeded) or not. An entry about a record the caller "
                + "may not see (restricted, deleted, or tied to a victim's pseudonym they may not read) keeps who did what to which "
                + "record and when; its message and payload are withheld, and the flags say why. An entry of a search is withheld for "
                + "any record the search found, not only for the one it names (recordRestricted), and so is that of a change which says that it "
                + "showed records (the possible duplicates it was refused for, the report it answered with). An entry about a sealed record, of a "
                + "search that found one, or of somebody else's list or export that held one that was sealed by then (with every other entry of "
                + "that request) or read of this log by the number of one, says to anybody but a custodian of records only who, when, from where and the kind of act: its "
                + "recordType is \"Sealed record\", its actionType the category, it has no number, link or "
                + "correlationId, and no recordType, actionType, recordNumber or correlationId finds it (one that names the record in its "
                + "content alone is still found by the recordType and actionType it is filed under, and counts for the available* lists). Where a pseudonym is in force, a "
                + "caller who may not see every victim's name gets every entry about a name record (the name, a file, photo, merge, "
                + "possible duplicate or proposed update of it, protected or not), every change to a location, its lock's and the refused "
                + "ones filed under one included (a home can be named for who lives there), every list of orders, property, vehicles or warrants asked "
                + "for by a person, every party of an order moved to another name, and every search or list of names or locations with "
                + "nameDetailsWithheld true, its message, payload and correlationId withheld, and no searchText, correlationId or "
                + "identifier finds one; a name's recordNumber finds the entries that have it and none that lists it, a vehicle's, property item's or "
                + "protection order's none that lists it but those about one of these three, the "
                + "entry of a merge, a possible duplicate, a photo or a file does not say which name it is on, and a search or list of "
                + "names or locations shows no record and is found by no recordNumber. Entries only a protected name or its place gets are not listed to that "
                + "caller. Who marked a record Sensitive or Internal, when, and who is on its access list are not listed to a caller who took part in "
                + "the record and whose role does not open such records, but for a mark they applied or lifted themselves, and what those entries say is withheld from one who opens it only by its access list, its case or a task on the case "
                + "(recordRestricted). What an outside system says of the agency's own records (a jail, of an arrest) is not "
                + "listed to a caller who is not told of court orders, unless it waits for a person, is a test, or was refused as of a type the connection does not take. "
                + "How many reports the agency sent the state is told only to a caller with nibrs.report: to any other, an entry that says it (a change to a NIBRS "
                + "submission, its file or an answer taken out) has a message that says at most which month's submission it is about, an empty "
                + "payload and aggregateVersion 0, names no record but the submission, and no messageContains, identifier or number of a record in it finds it; the payload of a refused request about a submission or a report is empty; and the "
                + "entries written once for each report (what the state answered of it, how the state's copy stands to the record) or each page of a list of them are not "
                + "listed, since they could be counted, nor is a request for all of them that changed none. No caller but a custodian is given their own entry of having opened a record since sealed or sealed then. The available* lists name the severities, record types and actions the caller's rows hold, for a picker, but no type or "
                + "action that only a sealed record's rows have.");

        audit.MapGet("/settings", (ISender sender, CancellationToken ct) => sender.Send(new GetAuditSettingsQuery(), ct))
            .WithSummary("The agency's audit settings, each with its range or choices, its default, the stored value and the value used")
            .WithDescription("Needs audit.manage: whether removing entries is suspended would tell someone being looked into that "
                + "they are. effective holds the values saved, which the application uses, except that retention applies a shorter "
                + "accessRetentionDays, or the end of a hold, only 30 days after it is saved; settings describes each as the agency settings view "
                + "does (kind, minimum, maximum, allowedValues, legalBasis, defaultValue, storedValue, effectiveValue, changedAtUtc). "
                + "These settings are changed only through PUT /audit/settings, never through /configuration/settings or an "
                + "import. Audited as an audit read.");

        audit.MapPut("/settings", SetSettingsAsync)
            .WithSummary("Change the agency's audit settings; answers the values saved")
            .WithDescription("Needs audit.manage. A field left out or null is kept as it is; at least one must be given "
                + "(errors.Settings). accessRetentionDays is a whole number of days from "
                + $"{ConfigurationKeys.MinAuditAccessRetentionDays} (one year, the CJIS minimum) to "
                + $"{ConfigurationKeys.MaxAuditAccessRetentionDays} (errors.AccessRetentionDays); a longer period applies at once, "
                + "a shorter one at least 30 days after it is "
                + "saved. purgeSuspended keeps every access entry while true (once false again, retention resumes 30 days later). "
                + "recordReferenceReads also records successful "
                + "reference reads. identifierLookupsPerHour is how many different identifiers each user may look up in an hour "
                + $"(POST /audit/entries/search with identifier), from {ConfigurationKeys.MinAuditIdentifierLookupsPerHour} (the "
                + $"lookup is off) to {ConfigurationKeys.MaxAuditIdentifierLookupsPerHour} (errors.IdentifierLookupsPerHour), "
                + "applied from the next lookup. Each change is recorded in the audit log, shown only to audit managers.");

        return audit;
    }

    private static async Task<IResult> AcknowledgeAsync(Guid id, AcknowledgeAuditAlertBody body, ISender sender, CancellationToken ct)
    {
        await sender.Send(new AcknowledgeAuditAlertCommand(id, body.Reason ?? string.Empty), ct);
        return Results.NoContent();
    }

    private static Task<AuditSettings> SetSettingsAsync(SetAuditSettingsBody body, ISender sender, CancellationToken ct) =>
        sender.Send(new SetAuditSettingsCommand(body.AccessRetentionDays, body.PurgeSuspended, body.RecordReferenceReads,
            body.IdentifierLookupsPerHour), ct);
}

/// <summary>
/// The body of <c>POST /audit/entries/search</c> (roadmap 1.4 PR 6b and 6b2): the Logs page's filters, each optional. It names
/// no jurisdiction or scope: the search reads the caller's own agency, as the page does. <c>MessageContains</c> is the page's
/// search box (the message only, within at most 31 days), and <c>Identifier</c> with <c>IdentifierKind</c> its identifier
/// lookup, which only a body carries.
/// </summary>
public sealed record SearchAuditEntriesBody(
    string? Category = null,
    string? Outcome = null,
    string? Source = null,
    string? Severity = null,
    string? RecordType = null,
    string? ActionType = null,
    long? RecordNumber = null,
    string? SubjectRecordType = null,
    Guid? UserId = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? SessionId = null,
    Guid? CorrelationId = null,
    string? ClientAddress = null,
    int? Page = null,
    int? PageSize = null,
    string? Sort = null,
    bool? Descending = null,
    string? MessageContains = null,
    string? IdentifierKind = null,
    string? Identifier = null)
{
    public GetJurisdictionAuditLogsQuery ToQuery() => new(new AuditLogSearchRequest(
        Severity: Severity,
        RecordType: RecordType,
        RecordNumber: RecordNumber,
        ActionType: ActionType,
        UserId: UserId,
        FromUtc: From?.UtcDateTime,
        ToUtc: To?.UtcDateTime,
        SortField: Sort ?? AuditLogSortFields.OccurredOnUtc,
        SortDescending: Descending ?? true,
        PageNumber: Page ?? 1,
        PageSize: PageSize ?? ListPaging.DefaultPageSize,
        Scope: AuditLogScopes.Jurisdiction,
        Category: Category,
        Outcome: Outcome,
        Source: Source,
        SubjectRecordType: SubjectRecordType,
        SessionId: SessionId,
        CorrelationId: CorrelationId,
        ClientAddress: ClientAddress,
        SearchText: MessageContains,
        IdentifierKind: IdentifierKind,
        Identifier: Identifier));
}

/// <summary>The body of <c>POST /audit/alerts/{id}/acknowledgements</c>: why the alert is acknowledged (10 to 500 characters).</summary>
public sealed record AcknowledgeAuditAlertBody(string? Reason);

/// <summary>The body of <c>PUT /audit/settings</c>: each setting to change; one left out or null is kept as it is.</summary>
/// <param name="AccessRetentionDays">How many days the agency's access entries are kept.</param>
/// <param name="PurgeSuspended">While true, none of the agency's access entries is removed.</param>
/// <param name="RecordReferenceReads">Whether successful reference reads are recorded as well.</param>
/// <param name="IdentifierLookupsPerHour">How many different identifiers each user may look up in an hour; 0 turns the lookup off.</param>
public sealed record SetAuditSettingsBody(
    int? AccessRetentionDays = null,
    bool? PurgeSuspended = null,
    bool? RecordReferenceReads = null,
    int? IdentifierLookupsPerHour = null);

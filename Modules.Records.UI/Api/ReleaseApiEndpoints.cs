using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Fees;
using Modules.Records.Application.Release.Letters;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// Records release over HTTP (roadmap 1.19 PR 4, <c>Documents/specs/1.19-records-release.md</c>, "API Changes"): the log of
/// public information requests and its queue, each request's statutory steps, the release copies prepared under a request
/// (the workbench, the clerk's decisions, issue and the stored PDF), the agency's records calendar, and the victim
/// pseudonyms on an incident. Each endpoint sends one MediatR request and decides nothing: who may log, prepare, issue and
/// read, the protections (juveniles, children, pseudonym victims), the separation of preparer and issuer, the Attorney
/// General ruling rules, the dates and the audit are the requests'.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> <c>release.read</c> reads the log, its requests and the calendar; <c>release.write</c> logs and works
/// requests, with what they cost; <c>release.prepare</c> starts, decides and discards copies; <c>release.issue</c> issues them, waives
/// a charge and reverses a payment. A request or
/// copy is found only by holders of <c>release.read</c>, so every change needs it too (404 without it). A copy is the
/// incident's content, so every read and write of one also needs <c>incident.read</c> and an incident the caller can see,
/// and reading the stored file each read permission its included parts need. Recording a pseudonym and its duties needs
/// <c>records.pseudonym</c> with <c>records.read</c> and <c>incident.read</c>; reading an incident's pseudonyms
/// <c>records.read</c> and <c>incident.read</c>. With the agency's <c>release</c> module switched off its routes answer 403
/// <c>module-switched-off</c>; the pseudonym routes are the core <c>records</c> module's and keep working.</para>
/// <para><b>Errors.</b> A request, copy, pseudonym, involvement or incident the route names that the caller cannot see is a
/// 404. A record the body names that is not there (an incident a request names, the copy to start from, the user to
/// assign) is a 422, so a client does not take the route's record for gone. A change sent with an older
/// <c>expectedVersion</c> is a 409 <c>concurrency</c>. A refusal is a 422 with the domain's code: for a copy
/// <c>release.juvenile</c> (a report concerning a juvenile offender is never released), <c>release.restricted</c> (a restriction on the
/// report or on a linked record allows no copy), <c>release.nondisclosed</c> (a court order restricts the report, and names nobody to
/// withhold), <c>release.protected</c>,
/// <c>release.review</c>, <c>release.confirmation-needed</c>, <c>release.unreadable</c>, <c>release.reason</c>,
/// <c>release.note</c>, <c>release.spans</c>; at issue <c>release.undecided</c>, <c>release.changed</c>,
/// <c>release.separation</c> (the preparer may not issue under the agency's default), <c>release.not-requested</c>,
/// <c>release.copy.not-draft</c>; for a download <c>release.unconfirmed</c>; while the request is closed
/// <c>release.closed</c>; when closing a request <c>release.ruling.needed</c> (withholding that needs an Attorney General
/// decision with none requested) and <c>release.disposition.withheld</c> (released in full, though a copy withheld
/// something).</para>
/// <para><b>Contracts.</b> Every code (statuses, kinds, dispositions, reasons) is a string. The request bodies live here,
/// not in <c>ApiContracts.cs</c>, as the other areas added since 1.18 keep theirs; each is named after the command it
/// builds, with <c>Body</c>, because the area's own records are "requests". The requester's details travel only in the
/// bodies of the log and the correction and in the request's read, never in a URL, and the audit trail omits them.</para>
/// </remarks>
public static class ReleaseApiEndpoints
{
    private const string Pdf = "application/pdf";
    private const string GetRequestRouteName = "api.v1.release-requests.get";
    private const string GetCopyRouteName = "api.v1.release-copies.get";
    private const string GetLetterRouteName = "api.v1.release-letters.get";

    public static RouteGroupBuilder MapReleaseApi(this RouteGroupBuilder api)
    {
        var requests = api.MapGroup("/release-requests").WithTags("Records release");

        requests.MapGet("/", ListAsync).Produces<PagedResult<ReleaseRequestListItemDto>>()
            .WithSummary("The records request queue: one page of the agency's requests, the earliest date first")
            .WithDescription($"Needs release.read. status may be given more than once ({List(ReleaseRequests.Statuses)}); left out, "
                + $"every request not closed. due is {List(ReleaseDueWindows.Values)} (All, the default; Attention is overdue or "
                + "due soon). assignedTo is a user id. Each item's nextDate is the earliest date still to be met (nextDateKind: Due, "
                + "Decision, RequesterNotice, RulingSubmission, ProductionPromised or ClarificationWithdrawal), worked out on today's "
                + "agency calendar and never later than the date stored; flag is Overdue, DueSoon or null. Requests with no date "
                + "still to meet (a closed one) come last. Requester details are not in the list. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. Audited as a List.");

        requests.MapPost("/", LogAsync).Produces<LoggedReleaseRequest>(StatusCodes.Status201Created)
            .WithSummary("Log a public information request; 201 with its id, number and due date")
            .WithDescription($"Needs release.write. requesterKind is one of {List(ReleaseRequests.RequesterKinds)} (for the agency's "
                + $"own reporting; it changes nothing about what is released); receivedVia one of {List(ReleaseRequests.ReceivedVia)}. receivedAt is when it arrived, with its offset (now when "
                + "left out); its date in the agency's zone is the day the clock counts from. postmarkedOn is only for a mailed "
                + "request whose receipt date cannot be established. incidentIds are incidents you can read; one you cannot is a "
                + "422. dueOn is a date you set by hand, never later than the law's. The statutory dates are worked out from the "
                + "agency's state and calendar and stored. The requester's details are omitted from the audit trail.");

        requests.MapGet("/{id:guid}", GetAsync).WithName(GetRequestRouteName).Produces<ReleaseRequestDto>()
            .WithSummary("One request with its dates, the provisions they come from, its steps and its copies")
            .WithDescription("Needs release.read. The law's dates (statutoryDueOn, productionDueOn, rulingSubmissionDueOn) are each "
                + "the earlier of the date stored and the same date worked out on today's calendar; the agency's target and the "
                + "date set by hand are as stored; dueOn is the earliest of them all. incidentIds and copies are null when your roles may not read incidents (never shown as none), and "
                + "list only the incidents you can see. rulingNeeded carries the warning that an issued copy withholds information "
                + "under an exception needing an Attorney General decision, until one is requested or a previous determination "
                + "is recorded. Audited as a view of the request.");

        requests.MapPut("/{id:guid}", UpdateAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Correct a request's requester, receipt, description, incidents and hand-set due date; 200 with the request")
            .WithDescription("Needs release.write. Replaces every field it carries: a field left out is cleared, and incidentIds "
                + "left out removes every incident you can see (those you cannot are kept as they are). A corrected postmark, or "
                + "received date for a request without one, works the dates out again; a new channel or time of day on the same "
                + "date moves nothing. expectedVersion is the version you read; a save over a newer one is a 409 (concurrency). "
                + "Changing a request needs release.read too: a request is found only by those who may read it.");

        requests.MapPost("/{id:guid}/steps", RecordStepAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record a dated step on the request; 200 with the request")
            .WithDescription($"Needs release.write. kind is {ReleaseRequests.ClarificationSent} (with method, one of "
                + $"{List(ReleaseRequests.ClarificationMethods)} to the requester's address, and consequenceStated: whether the written "
                + "request stated that it is withdrawn without an answer; both decide whether it can lapse for want of one), "
                + $"{ReleaseRequests.ClarificationAnswered} (restartClock counts the deadlines again from the answer's date, with a "
                + $"note saying why), {ReleaseRequests.RulingRequestedEntry}, or one the clerk records by hand: "
                + $"{List(ReleaseRequests.ClerkEntryKinds)} ({ReleaseRequests.PreviousDetermination}'s note names it; "
                + $"{ReleaseRequests.ProductionDateCertified}'s onDate is the date the information will be available). onDate is "
                + "the step's date on the agency's calendar.");

        requests.MapPost("/{id:guid}/close", CloseAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Close a request with its disposition and a summary of what was released; 200 with the request")
            .WithDescription($"Needs release.write. disposition is one of {List(ReleaseRequests.Dispositions)}. Where the state's law has a ruling step, a request whose issued copies withhold under an "
                + "exception needing an Attorney General decision closes only as Withdrawn until a ruling request or a previous "
                + "determination is recorded, and Withheld needs one on record (422 release.ruling.needed); a request whose "
                + "issued copies withheld anything is not ReleasedInFull (422 release.disposition.withheld).");

        requests.MapPost("/{id:guid}/reopen", ReopenAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Reopen a closed request, with the reason; 200 with the request");

        requests.MapPost("/{id:guid}/assign", AssignAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Assign the request to a user of the agency, or clear the assignment; 200 with the request")
            .WithDescription("Needs release.write. userId is required: a user of your agency, or null to clear the assignment. A user "
                + "who is not in the agency is a 422.");

        requests.MapPost("/{id:guid}/copies", CreateCopyAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Start a release copy of an incident the request names; 201 with the copy's id")
            .WithDescription($"Needs release.prepare and incident.read. kind is {ReleaseCopies.BasicInformation} (its basic elements "
                + $"start included, except the complainant's name and the description) or {ReleaseCopies.Report} (every element "
                + "undecided). fromCopyId starts from "
                + "an issued copy of the same incident: what changed since starts undecided. An incident the request does not "
                + "name, or one you cannot see, is a 422; a report concerning a juvenile in an offender role, arrested or cited, "
                + "is a 422 release.juvenile and never released, one held for a court order a 422 release.held, and one a restriction "
                + "keeps from the public altogether a 422 release.restricted or release.nondisclosed. Read the copy from "
                + "GET /release-copies/{id}.");

        // ----- Letters to the requester (roadmap 3.4, Documents/specs/3.4-letters-and-fees.md) -----

        requests.MapPost("/{id:guid}/letters", StartLetterAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Start a draft letter to the requester; 201 with the letter's id")
            .WithDescription($"Needs release.write, on an open request. kind is one of {List(ReleaseLetters.Kinds)}; "
                + $"{ReleaseLetters.RulingNotice} and {ReleaseLetters.PreviousDetermination} only where the agency's state has those "
                + "steps (422 release.letter.kind elsewhere). The draft is addressed from the request's requester and contact. "
                + "Nothing is recorded on the request until the letter is marked sent. Read it from "
                + "GET /release-requests/{id}/letters/{letterId}.");

        requests.MapGet("/{id:guid}/letters/{letterId:guid}", GetLetterAsync).WithName(GetLetterRouteName).Produces<ReleaseLetterDto>()
            .WithSummary("One letter: what was typed, the letter as it prints, what it still needs")
            .WithDescription("Needs release.read. preview holds every line of the letter in order; a paragraph's source is Opening or "
                + "Closing (the agency's wording), Required (a statement the system prints, never edited) or Typed. missing lists "
                + "what a draft needs before it can be made final. nameWarnings says where the typed text holds a name or a detail of "
                + "a victim who has a pseudonym on a linked report, only for reports you can open and whose protected names you may "
                + "see, and never the word; an empty list does not mean the text was checked against every report, or for anything "
                + "else that must be withheld. delivery says how the letter has to go out for what it says to hold, where the law "
                + "sets a way. unconfirmed is a final letter whose making final must be repeated before it is opened or marked sent. "
                + "A letter of another request is a 404. Audited as a view of the request.");

        requests.MapPut("/{id:guid}/letters/{letterId:guid}", SaveLetterAsync).Produces<ReleaseLetterDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save what was typed on a draft letter; 200 with the letter")
            .WithDescription("Needs release.write. Every field of the draft (a field left out is cleared); expectedVersion is the "
                + "version you read (required). availableOn and availableAt (a wall-clock time in the agency's zone, HH:mm:ss) are "
                + $"for {ReleaseLetters.MoreTime} and {ReleaseLetters.InUseOrStorage}; unavailability ({List(ReleaseLetters.Unavailabilities)}) "
                + $"for {ReleaseLetters.InUseOrStorage}; determination for {ReleaseLetters.PreviousDetermination}; enclosureConfirmed for "
                + $"{ReleaseLetters.RulingNotice}. signerUserId is an active user of the agency (422 if not in it). "
                + "saveAddressToRequest also writes the address into the request's contact field, without the line of the "
                + "requester's organization above it (422 release.letter.address when nothing is under it). A final letter never changes "
                + "(422 release.letter.not-draft). The address, the line about the request and the paragraphs are left out of the "
                + "audit trail.");

        requests.MapPost("/{id:guid}/letters/{letterId:guid}/final", FinalizeLetterAsync).Produces<FinalReleaseLetterDto>()
            .WithSummary("Make a draft letter final: the PDF is drawn, numbered and stored, and never changes again")
            .WithDescription("Needs release.write. expectedVersion is required, and textChecked must be true: the clerk has read the "
                + "letter and it holds nothing the agency withholds (422 release.letter.unchecked). 422 release.letter.incomplete "
                + "while a fact a required statement needs is missing, release.letter.signer without a signer with a name and a "
                + "title, release.letter.date when the day or hour the information will be available has passed. textFingerprint is "
                + "required too, from the letter as you read it: 409 concurrency when it would now print something else, as after a "
                + "change of the agency's wording, and when somebody else makes it final at the same moment. The answer carries the "
                + "output number and the SHA-256 of the stored file; nothing is recorded as sent. Audited as a Print of the "
                + "request, with an output log row.");

        requests.MapPost("/{id:guid}/letters/{letterId:guid}/sent", MarkLetterSentAsync).Produces<ReleaseLetterDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that a final letter was sent; the request gets the entry for that step")
            .WithDescription($"Needs release.write. sentOn is the day it went out (required, not in the future and not before the "
                + $"letter's date); method is one of {List(ReleaseLetters.SentMethods)}; certifiedMailNumber is required for "
                + $"{ReleaseLetters.CertifiedMail}. The request's entry is written by the same rules as a step recorded by hand, with "
                + "the letter's number in its note: a clarification's method decides whether the request can count as withdrawn. "
                + "422 release.letter.not-final for a draft, a sent or a thrown-away letter, release.unconfirmed if its making "
                + "final was never confirmed in the audit trail, release.closed on a closed request, release.letter.state "
                + "when the agency's state is no longer the one the letter was made final for.");

        requests.MapPost("/{id:guid}/letters/{letterId:guid}/discard", DiscardLetterAsync).Produces<ReleaseLetterDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Throw away a draft, or a final letter that was never sent, with the reason; 200 with the letter")
            .WithDescription("Needs release.write. The row and, for a final letter, its file and output number stay. A sent letter "
                + "is never thrown away (422 release.letter.not-open).");

        requests.MapGet("/{id:guid}/letters/{letterId:guid}/file", GetLetterFileAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("The stored PDF of a final letter, byte for byte as it was drawn")
            .WithDescription("Needs release.read. A draft, or a letter thrown away, is a 404. 422 release.unconfirmed if its making "
                + "final was never confirmed in the audit trail: make it final again to confirm it. Audited as an Export of the "
                + "request.");

        // ----- What a request costs (roadmap 3.4, part "Fees") -----

        MapFees(requests);

        api.MapGroup("/release/payments").WithTags("Records release").MapPost("/export", ExportPaymentsAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), CsvExport.ContentType)
            .WithSummary("Export a month's payments on records requests as CSV, for the finance office (records.export and release.read)")
            .WithDescription("year and month say which payments: those whose day of payment is in it. One row an entry: the day, the request's number, "
                + "the kind, how it was paid, the receipt, the amount, and what it counts as (below zero for a refund, 0.00 once reversed). It holds "
                + "neither the requester, who paid, nor a note. More entries than the agency's ExportMaxRows is a 422 refused, and the refusal is "
                + "logged. The file ends with the agency's marking and the output number it is logged under. Audited as an Export of each request in it.");

        var wording = api.MapGroup("/release/letter-wording").WithTags("Records release");

        wording.MapGet("/", GetLetterWordingAsync).Produces<IReadOnlyList<ReleaseLetterWordingDto>>()
            .WithSummary("The agency's wording of each letter: its own opening and closing, the supplied text, the required statements")
            .WithDescription("Needs admin.config. One row for each letter the agency's state offers. opening and closing are null "
                + "where the agency uses the supplied text. requiredStatements are printed by the system between them and cannot be "
                + "changed. reviewed says whether the agency's attorney is recorded as having reviewed the wording as it reads now; "
                + "fingerprint names that wording, for a change or a review of it.");

        wording.MapPut("/{kind}", SetLetterWordingAsync).Produces<IReadOnlyList<ReleaseLetterWordingDto>>()
            .WithSummary("Set the agency's own opening and closing for a kind of letter; 200 with every kind's wording")
            .WithDescription($"Needs admin.config. opening and closing are each at most {ReleaseLetters.WordingMaxLength} characters; "
                + "blank, or the supplied text itself, goes back to the supplied text. A change takes the attorney's review mark off. "
                + "fingerprint is the wording's as you read it, and is required: 409 concurrency when somebody changed it since. "
                + "Letters already final keep the wording they were printed with.");

        wording.MapPost("/{kind}/review", MarkLetterWordingReviewedAsync).Produces<IReadOnlyList<ReleaseLetterWordingDto>>()
            .WithSummary("Record that the agency's attorney reviewed a kind's wording, or take the mark off")
            .WithDescription("Needs admin.config. reviewed is required, and with true the fingerprint of the wording that was reviewed, "
                + "as you read it (409 concurrency when it has changed since). The mark names who set it and when, and stands only while the "
                + "opening, the closing and the required statements stay as they were.");

        var copies = api.MapGroup("/release-copies").WithTags("Records release");

        copies.MapGet("/{id:guid}", GetCopyAsync).WithName(GetCopyRouteName).Produces<ReleaseCopyDto>()
            .WithSummary("The workbench: a copy's elements as they stand today, each with its protection and the decision on it")
            .WithDescription("Needs release.read and incident.read, on an incident you can see. The values are read with your "
                + "permissions: an element the law withholds, or one you cannot read, has none (protection Withheld or "
                + "Unreadable), and is decided by someone who can. Free text is the record's own, for review, with the spans the "
                + "copy will withhold whatever you decide (mandatorySpans, and the pseudonym that replaces a victim's name): show "
                + "it as the record, never as the copy. refusal is release.juvenile, release.restricted or "
                + "release.nondisclosed when no copy of the incident can be released, and refusalText says why. protectionPending marks "
                + "an item the law withholds that the copy's decisions do not withhold for that yet: save it again. "
                + "undecided counts what still blocks issue. Audited as a view of the copy naming the incident.");

        copies.MapPut("/{id:guid}/decisions", DecideAsync).Produces<ReleaseCopyDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record decisions and confirmations on a draft copy; 200 with the copy")
            .WithDescription("Needs release.prepare and incident.read. Each decision is Included or Withheld with a reasonCode "
                + "(and a note where the reason needs one) for one element key; free text is included only with reviewed (\"I "
                + "have read this text and withheld what the law requires\") and may withhold spans (start and length in the text "
                + "as read, each with its reason). A protected element can only be withheld (422 release.protected). "
                + "confirmations are Age (for a person key listed in requiredConfirmations) or Location. Elements not sent keep "
                + "their decisions. expectedVersion is the version you read. Deciding makes you one of the copy's preparers. "
                + "Preparing needs release.read too: a copy is found only by those who may read it.");

        copies.MapPost("/{id:guid}/issue", IssueAsync).Produces<IssuedReleaseCopyDto>()
            .WithSummary("Issue a decided copy: the PDF is drawn and stored as issued, and it cannot be recalled")
            .WithDescription("Needs release.issue, incident.read and the read permission of every part the copy includes. "
                + "expectedVersion is required: the version you read. The elements are built again with your permissions and "
                + "the protections read again: 422 release.undecided, release.changed (decide again), release.unreadable, "
                + "release.confirmation-needed, release.juvenile, release.restricted, release.nondisclosed or release.held; under the agency's default separation the copy's preparers "
                + "may not issue it (422 release.separation). The answer carries the output number, the SHA-256 of the stored "
                + "file and the included and withheld counts; download the file from GET /release-copies/{id}/file. Audited "
                + "as a Print of the copy, with an output log row naming the incident.");

        copies.MapPost("/{id:guid}/discard", DiscardAsync).Produces<ReleaseCopyDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Discard a draft copy, with the reason; 200 with the copy")
            .WithDescription("Needs release.prepare and incident.read. An issued copy is never discarded (422 "
                + "release.copy.not-draft).");

        copies.MapGet("/{id:guid}/file", GetFileAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), Pdf)
            .WithSummary("The stored PDF of an issued copy, byte for byte as it was issued")
            .WithDescription("Needs release.read, incident.read and the read permission of each part the copy includes (people and "
                + "narratives records.read, arrests arrest.read, offenses and charges charge.read, the location location.read). "
                + "A copy not issued is a 404. 422 release.unconfirmed if its issue was never confirmed in the audit trail: issue "
                + "it again to confirm it. Audited as an Export naming the incident and the copy.");

        api.MapGet("/release/calendar", GetCalendarAsync).WithTags("Records release")
            .Produces<IReadOnlyList<ReleaseNonBusinessDayDto>>()
            .WithSummary("The agency's nonbusiness weekdays between two dates, with why each is one")
            .WithDescription("Needs release.read. from and to are calendar dates, to on or after from, at most 400 days apart. "
                + "Weekends are not listed. The state's statutory holidays where the system holds the state's law (Texas), and "
                + "the days the agency observes or designates (its settings), each with why it is not a business day.");

        api.MapGet("/incidents/{id:guid}/pseudonyms", GetPseudonymsAsync).WithTags("Victim pseudonyms")
            .Produces<IReadOnlyList<VictimPseudonymDto>>()
            .WithSummary("The victim pseudonyms in force on an incident's persons, with their outstanding duties")
            .WithDescription("Needs records.read and incident.read. involvementId names the person on the incident; show the "
                + "pseudonym beside the true name wherever that person appears on the incident and its linked arrests and "
                + "citations, marked for use on anything that leaves the agency (spec D26). outstandingDuties are the duties "
                + "the pseudonym's basis brings with no entry yet. An incident you cannot see is a 404. Audited as a view of "
                + "the incident.");

        api.MapPost("/involvements/{involvementId:guid}/pseudonym", RecordPseudonymAsync).WithTags("Victim pseudonyms")
            .Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record the pseudonym a victim chose for a person on an incident; 201 with its id")
            .WithDescription("Needs records.pseudonym, records.read and incident.read. The person must be on an incident you can "
                + $"read, in a role that is not an offender's ({List(VictimPseudonyms.NonOffenderRoles.Order(StringComparer.Ordinal))}); "
                + "another role, or one the agency defined, is a 422. pseudonym is 1 to 100 characters and may not be "
                + "or contain the person's recorded name, middle name or alias. basis is the law it rests on (Texas: "
                + $"{List(VictimPseudonyms.For(StateProfile.Texas))}; elsewhere {VictimPseudonyms.StateLaw} with basisCitation). "
                + "formReceivedOn (required) is the day the form arrived. One pseudonym in force per entry: a person entered "
                + "twice on the incident (in two roles) has a pseudonym on each entry that needs one.");

        var pseudonyms = api.MapGroup("/pseudonyms").WithTags("Victim pseudonyms");

        pseudonyms.MapPost("/{id:guid}/withdraw", WithdrawPseudonymAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a pseudonym recorded in error, with the reason (it is kept, marked withdrawn)")
            .WithDescription("Needs records.pseudonym, records.read and incident.read. expectedVersion is the version you read. "
                + "The pseudonym leaves the incident's list (GET /incidents/{id}/pseudonyms lists those in force).");

        pseudonyms.MapPost("/{id:guid}/duties", RecordDutyAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that a duty the pseudonym brings was done, and on which day")
            .WithDescription($"Needs records.pseudonym, records.read and incident.read. duty is one of {List(VictimPseudonyms.Duties)}; "
                + "the pseudonym's outstandingDuties say which its basis brings. onDate (required) is the day it was done, on or after "
                + "the day the form arrived and not later than today. expectedVersion is the version you read. The answer carries no "
                + "body: read GET /incidents/{id}/pseudonyms again for the pseudonym's new version before recording another duty.");

        return requests;
    }

    // ----- Requests -----------------------------------------------------------------------------------------------

    private static Task<PagedResult<ReleaseRequestListItemDto>> ListAsync(
        [AsParameters] ReleaseRequestListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetReleaseRequestsQuery(
            parameters.Status is { Length: > 0 } statuses ? statuses : null,
            string.IsNullOrWhiteSpace(parameters.Due) ? ReleaseDueWindows.All : parameters.Due,
            parameters.AssignedTo,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> LogAsync(
        LogReleaseRequestBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        LoggedReleaseRequest logged;
        try
        {
            logged = await sender.Send(body.ToCommand(), ct);
        }
        catch (InvalidOperationException ex)
            when (RequestExceptionClassifier.IsOurs(ex) && RequestExceptionClassifier.IsNotFound(ex.Message))
        {
            // An incident the body names that the clerk cannot see. The route names no record, so not ForReferencedRecord's
            // "the record the route names is there".
            return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, "refused", "Refused",
                $"{ex.Message} Check the incidents the request names.");
        }
        return TypedResults.Created(links.GetPathByName(http, GetRequestRouteName, new { id = logged.Id }), logged);
    }

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetReleaseRequestQuery(id), ct) is { } found ? TypedResults.Ok(found) : RequestNotFound();

    private static Task<IResult> UpdateAsync(Guid id, UpdateReleaseRequestBody body, ISender sender, CancellationToken ct) =>
        RequestChangeAsync(id, body.ToCommand(id), sender, ct);

    private static Task<IResult> RecordStepAsync(Guid id, RecordReleaseRequestStepBody body, ISender sender, CancellationToken ct) =>
        RequestChangeAsync(id, body.ToCommand(id), sender, ct);

    private static Task<IResult> CloseAsync(Guid id, CloseReleaseRequestBody body, ISender sender, CancellationToken ct) =>
        RequestChangeAsync(id, new CloseReleaseRequestCommand(id, body.ExpectedVersion, body.Disposition ?? string.Empty, body.Summary ?? string.Empty),
            sender, ct);

    private static Task<IResult> ReopenAsync(Guid id, ReopenReleaseRequestBody body, ISender sender, CancellationToken ct) =>
        RequestChangeAsync(id, new ReopenReleaseRequestCommand(id, body.ExpectedVersion, body.Reason ?? string.Empty), sender, ct);

    private static Task<IResult> AssignAsync(Guid id, AssignReleaseRequestBody body, ISender sender, CancellationToken ct) =>
        RequestChangeAsync(id, new AssignReleaseRequestCommand(id, body.ExpectedVersion, body.UserId), sender, ct);

    private static async Task<IResult> CreateCopyAsync(
        Guid id, CreateReleaseCopyBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        Guid copyId;
        try
        {
            copyId = await sender.Send(new CreateReleaseCopyCommand(id, body.IncidentId ?? Guid.Empty, body.Kind ?? string.Empty, body.FromCopyId), ct);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex, "request") is { } referenced)
        {
            return referenced; // the incident or the copy to start from, named in the body
        }
        return TypedResults.Created(links.GetPathByName(http, GetCopyRouteName, new { id = copyId }), new CreatedItemResponse(copyId));
    }

    /// <summary>
    /// A change to a request: 200 with the request read back (its dates and new version). The 204 is the API's answer for a
    /// change whose read-back is refused (<see cref="ApiRecordWrites.ReadBackAsync"/>); today a request is found only by
    /// holders of <c>release.read</c>, so a change without it is a 404 and the read-back is not refused. The route's request not found is the 404 <see cref="ApiProblems"/> gives it; a record
    /// the body names that is not there (an incident, the user to assign) is a 422.
    /// </summary>
    private static async Task<IResult> RequestChangeAsync(Guid id, IBaseRequest command, ISender sender, CancellationToken ct)
    {
        try
        {
            await sender.Send(command, ct);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex, "request") is { } referenced)
        {
            return referenced;
        }
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetReleaseRequestQuery(id), ct)) is { } changed
            ? TypedResults.Ok(changed)
            : TypedResults.NoContent();
    }

    // ----- Letters ------------------------------------------------------------------------------------------------

    private static async Task<IResult> StartLetterAsync(
        Guid id, StartReleaseLetterBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var letterId = await sender.Send(new StartReleaseLetterCommand(id, body.Kind ?? string.Empty), ct);
        return TypedResults.Created(links.GetPathByName(http, GetLetterRouteName, new { id, letterId }), new CreatedItemResponse(letterId));
    }

    private static async Task<IResult> GetLetterAsync(Guid id, Guid letterId, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetReleaseLetterQuery(id, letterId), ct) is { } letter ? TypedResults.Ok(letter) : LetterNotFound();

    private static Task<IResult> SaveLetterAsync(Guid id, Guid letterId, SaveReleaseLetterBody body, ISender sender, CancellationToken ct) =>
        LetterChangeAsync(id, letterId, body.ToCommand(id, letterId), sender, ct);

    private static async Task<IResult> FinalizeLetterAsync(Guid id, Guid letterId, FinalizeReleaseLetterBody body, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new FinalizeReleaseLetterCommand(id, letterId, body.ExpectedVersion, body.TextChecked, body.TextFingerprint), ct));

    private static Task<IResult> MarkLetterSentAsync(Guid id, Guid letterId, MarkReleaseLetterSentBody body, ISender sender, CancellationToken ct) =>
        // The command takes a date, so a missing one is named here rather than refused as a date before the letter's.
        body.SentOn is not { } sentOn
            ? Task.FromResult(ApiProblems.Invalid(nameof(MarkReleaseLetterSentCommand.SentOn), "Give the day the letter was sent (sentOn)."))
            : LetterChangeAsync(id, letterId,
                new MarkReleaseLetterSentCommand(id, letterId, body.ExpectedVersion, sentOn, body.Method ?? string.Empty, body.CertifiedMailNumber), sender, ct);

    private static Task<IResult> DiscardLetterAsync(Guid id, Guid letterId, DiscardReleaseLetterBody body, ISender sender, CancellationToken ct) =>
        LetterChangeAsync(id, letterId, new DiscardReleaseLetterCommand(id, letterId, body.ExpectedVersion, body.Reason ?? string.Empty), sender, ct);

    // A draft, a letter thrown away, or one the caller cannot see is the query's "Letter record not found.": a 404, audited as not found.
    private static async Task<IResult> GetLetterFileAsync(Guid id, Guid letterId, ISender sender, CancellationToken ct)
    {
        var file = await sender.Send(new GetReleaseLetterFileQuery(id, letterId), ct);
        return TypedResults.File(file.Content, Pdf, file.FileName);
    }

    /// <summary>
    /// A change to a letter: 200 with the letter read back (204 only if the read-back is refused, as for requests). The route's
    /// request or letter not found is the 404 <see cref="ApiProblems"/> gives it; a record the body names that is not there
    /// (the signer) is a 422.
    /// </summary>
    private static async Task<IResult> LetterChangeAsync(Guid id, Guid letterId, IBaseRequest command, ISender sender, CancellationToken ct)
    {
        try
        {
            await sender.Send(command, ct);
        }
        catch (InvalidOperationException ex)
            when (RequestExceptionClassifier.NotFoundRecordType(ex.Message) is not ("request" or "letter") && ApiProblems.ForReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetReleaseLetterQuery(id, letterId), ct)) is { } changed
            ? TypedResults.Ok(changed)
            : TypedResults.NoContent();
    }

    private static async Task<IResult> GetLetterWordingAsync(ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new GetReleaseLetterWordingsQuery(), ct));

    private static async Task<IResult> SetLetterWordingAsync(string kind, SetReleaseLetterWordingBody body, ISender sender, CancellationToken ct)
    {
        await sender.Send(new SetReleaseLetterWordingCommand(kind, body.Opening, body.Closing, body.Fingerprint), ct);
        return TypedResults.Ok(await sender.Send(new GetReleaseLetterWordingsQuery(), ct));
    }

    private static async Task<IResult> MarkLetterWordingReviewedAsync(string kind, MarkReleaseLetterWordingReviewedBody body, ISender sender, CancellationToken ct)
    {
        await sender.Send(new MarkReleaseLetterWordingReviewedCommand(kind, body.Reviewed, body.Fingerprint), ct);
        return TypedResults.Ok(await sender.Send(new GetReleaseLetterWordingsQuery(), ct));
    }

    // ----- Fees ---------------------------------------------------------------------------------------------------

    /// <summary>What the request costs: every step answers the request read back, whose <c>fees</c> says what is allowed next.</summary>
    private static void MapFees(RouteGroupBuilder requests)
    {
        var fees = requests.MapGroup("/{id:guid}/fees");

        fees.MapPost("/", StartFeeStatementAsync).Produces<ReleaseFeeStatementDto>(StatusCodes.Status201Created)
            .WithSummary("Start a draft estimate or final charge and work its lines out; 201 with the statement")
            .WithDescription($"Needs release.write, on an open request, and the agency's confirmed rates (422 release.fees.rates-unconfirmed). "
                + $"kind is {ReleaseFeeStatements.Estimate} or {ReleaseFeeStatements.FinalCharge}. Each line's kind is one of {List(ReleaseFees.LineKinds)}; "
                + "quantity is pages or items, quarter hours of labor or programming, or seconds of computer time; costCents is the amount of a line "
                + $"at cost or set by another law; purpose, for labor, is one of {List(ReleaseFees.LaborPurposes)}. Amounts are whole cents. The answer's "
                + "lines carry the amounts worked out at the agency's rates and, in rule, why the state's law changed a line. An estimate that goes out "
                + "after an itemized statement updates the last one sent, settled when its letter is started or it is told. A final charge above what the statements sent allow is refused, saying which "
                + "one sets the limit (422 release.fees.over-limit). combinedRequestIds are other requests of the same requester and day "
                + "(fees.combinable of the request; 422 release.fees.combined for any other). A text that looks like a card number is refused "
                + "(422 release.payment.card-number). Nobody is told anything yet.");

        fees.MapPut("/{statementId:guid}", SaveFeeStatementAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save a draft statement's lines and work them out again; 200 with the request")
            .WithDescription("Needs release.write. Replaces every line and field. expectedVersion is the statement's version as you read it (required). "
                + "422 release.fees.not-draft once the requester was told, release.fees.in-letter while a letter carries it, release.fees.waived once it "
                + "was waived or reduced (throw it away and start another).");

        fees.MapPost("/{statementId:guid}/discard", DiscardFeeStatementAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Throw away a draft statement nobody was told of; 200 with the request")
            .WithDescription("Needs release.write and expectedVersion. The row stays; the request no longer lists it.");

        fees.MapPost("/{statementId:guid}/told", TellFeeAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the requester was told a charge that needs no letter; 200 with the request")
            .WithDescription($"Needs release.write and expectedVersion. sentOn (required) is the day; method is one of {List(ReleaseFeeStatements.ToldMethods)}. "
                + "An estimate over the law's amount goes out only as its letter (422 release.fees.letter). Telling a final charge starts the "
                + "days the law gives to pay it, and takes the place of the final charge told before it: a request has one charge, not a sum.");

        fees.MapPost("/{statementId:guid}/letter", StartFeeLetterAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Start the letter that carries an estimate as the law's itemized statement; 201 with the letter's id")
            .WithDescription("Needs release.write and expectedVersion, and a state whose law has the statement (422 release.letter.kind elsewhere). Only for an "
                + "estimate over the law's amount (422 release.fees.letter). The letter is "
                + "read, made final and marked sent as every other (GET /release-requests/{id}/letters/{letterId}); the estimate cannot change until the "
                + "letter is thrown away, and marking the letter sent marks the estimate sent, with the last day for the written answer.");

        fees.MapPost("/{statementId:guid}/answer", RecordFeeAnswerAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record the requester's written answer to an itemized statement; 200 with the request")
            .WithDescription($"Needs release.write and expectedVersion. answer is one of {List(ReleaseFeeStatements.Answers)}; answeredOn (required) is the day it was mailed or sent, from which the law counts it. "
                + "An answer after the last day is still written down: the application closes no request.");

        fees.MapPost("/{statementId:guid}/deposit", AskDepositAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Ask for a deposit on an estimate whose statement letter was sent; 200 with the request")
            .WithDescription("Needs release.write and expectedVersion. amountCents is at most the estimate, less the deposits already made (depositMostCents); askedOn (required) is the day. 422 release.deposit.not-allowed "
                + "at or under the law's amount or with no statement sent, release.deposit.staff until the agency says whether it has more than 15 "
                + "full-time employees. Its arrival is written down as a payment of kind Deposit.");

        fees.MapPost("/earlier-unpaid", AskEarlierUnpaidAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Ask for a deposit for amounts left unpaid on earlier requests; 200 with the request")
            .WithDescription("Needs release.write and the request's expectedVersion. reason names the earlier requests; statementsAccepted must be true: the statements for them were sent and "
                + "accepted. 422 release.deposit.not-allowed without it, or at or under the law's amount.");

        fees.MapPost("/{statementId:guid}/waive", WaiveFeeAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Waive a final charge or reduce it, with the ground and the reason; 200 with the request")
            .WithDescription($"Needs release.issue and expectedVersion. ground is one of {List(ReleaseFeeStatements.WaiverGrounds)}; toCents is what is still owed, 0 to waive "
                + "all of it. Also on a closed request, and not on a charge another took the place of.");

        fees.MapPost("/{statementId:guid}/changed-request", LogChangedRequestAsync).Produces<LoggedReleaseRequest>(StatusCodes.Status201Created)
            .WithSummary("Log the requester's change, made in answer to a deposit request, as a separate request; 201 with it")
            .WithDescription("Needs release.write and the request's expectedVersion. Only while a deposit asked for on this statement, on the estimate or for earlier unpaid amounts, is unpaid, and once (422 release.fees.changed-request). The new request has the "
                + "same requester and the incidents you can read of the first, is received on the day the written change arrived (receivedAt, now when left "
                + "out), and each request's steps name the other. The first stays open for you to close as withdrawn.");

        requests.MapPost("/{id:guid}/payments", RecordPaymentAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Write down a payment, a deposit's arrival or a refund; 200 with the request")
            .WithDescription($"Needs release.write and the request's expectedVersion. The system takes no money. kind is one of {List(ReleasePayments.Kinds)}; a {ReleasePayments.Deposit} names in statementId the "
                + "statement it was asked on, is all of the amount asked, and restarts the request's clock as the state's law says. paidOn (required) is the "
                + $"day; method is one of {List(ReleasePayments.Methods)}. A text that looks like a card or account number is refused (422 "
                + "release.payment.card-number). The payer's name and the note are left out of the audit trail. Also on a closed request, but for a deposit.");

        requests.MapPost("/{id:guid}/payments/{paymentId:guid}/reverse", ReversePaymentAsync).Produces<ReleaseRequestDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Reverse a payment entry made by mistake, with the reason; 200 with the request")
            .WithDescription("Needs release.issue. The entry stays and counts as nothing. A deposit's arrival taken back moves the request's clock back, unless "
                + "something else moved it since.");
    }

    private static async Task<IResult> StartFeeStatementAsync(
        Guid id, StartReleaseFeeStatementBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct) =>
        // A statement is read with its request: there is no address of its own.
        TypedResults.Created(links.GetPathByName(http, GetRequestRouteName, new { id }), await sender.Send(new StartReleaseFeeStatementCommand(
            id, body.Kind ?? string.Empty, body.Lines ?? [], body.SeparateBuildingsOrRemoteStorage, body.LessCostlyWay, body.CombinedRequestIds), ct));

    private static Task<IResult> SaveFeeStatementAsync(Guid id, Guid statementId, SaveReleaseFeeStatementBody body, ISender sender, CancellationToken ct) =>
        FeeChangeAsync(id, new SaveReleaseFeeStatementCommand(id, statementId, body.ExpectedVersion, body.Lines ?? [], body.SeparateBuildingsOrRemoteStorage,
            body.LessCostlyWay, body.CombinedRequestIds), sender, ct);

    private static Task<IResult> DiscardFeeStatementAsync(Guid id, Guid statementId, ReleaseFeeVersionBody body, ISender sender, CancellationToken ct) =>
        FeeChangeAsync(id, new DiscardReleaseFeeStatementCommand(id, statementId, body.ExpectedVersion), sender, ct);

    // The commands take dates, so a missing one is named here rather than refused as a date before the request's.
    private static Task<IResult> TellFeeAsync(Guid id, Guid statementId, TellReleaseFeeBody body, ISender sender, CancellationToken ct) =>
        body.SentOn is not { } sentOn
            ? Missing(nameof(TellReleaseFeeCommand.SentOn), "Give the day the requester was told (sentOn).")
            : FeeChangeAsync(id, new TellReleaseFeeCommand(id, statementId, body.ExpectedVersion, sentOn, body.Method ?? string.Empty), sender, ct);

    private static async Task<IResult> StartFeeLetterAsync(
        Guid id, Guid statementId, ReleaseFeeVersionBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var letterId = await sender.Send(new StartReleaseFeeLetterCommand(id, statementId, body.ExpectedVersion), ct);
        return TypedResults.Created(links.GetPathByName(http, GetLetterRouteName, new { id, letterId }), new CreatedItemResponse(letterId));
    }

    private static Task<IResult> RecordFeeAnswerAsync(Guid id, Guid statementId, RecordReleaseFeeAnswerBody body, ISender sender, CancellationToken ct) =>
        body.AnsweredOn is not { } answeredOn
            ? Missing(nameof(RecordReleaseFeeAnswerCommand.AnsweredOn), "Give the day the answer was mailed or sent (answeredOn).")
            : FeeChangeAsync(id, new RecordReleaseFeeAnswerCommand(id, statementId, body.ExpectedVersion, body.Answer ?? string.Empty, answeredOn), sender, ct);

    private static Task<IResult> AskDepositAsync(Guid id, Guid statementId, AskReleaseDepositBody body, ISender sender, CancellationToken ct) =>
        body.AskedOn is not { } askedOn
            ? Missing(nameof(AskReleaseDepositCommand.AskedOn), "Give the day the deposit was asked for (askedOn).")
            : FeeChangeAsync(id, new AskReleaseDepositCommand(id, statementId, body.ExpectedVersion, body.AmountCents, askedOn), sender, ct);

    private static Task<IResult> AskEarlierUnpaidAsync(Guid id, AskReleaseEarlierUnpaidDepositBody body, ISender sender, CancellationToken ct) =>
        body.AskedOn is not { } askedOn
            ? Missing(nameof(AskReleaseEarlierUnpaidDepositCommand.AskedOn), "Give the day the deposit was asked for (askedOn).")
            : FeeChangeAsync(id, new AskReleaseEarlierUnpaidDepositCommand(id, body.AmountCents, body.Reason ?? string.Empty, body.StatementsAccepted, askedOn, body.ExpectedVersion), sender, ct);

    private static Task<IResult> WaiveFeeAsync(Guid id, Guid statementId, WaiveReleaseFeeBody body, ISender sender, CancellationToken ct) =>
        FeeChangeAsync(id, new WaiveReleaseFeeCommand(id, statementId, body.ExpectedVersion, body.Ground ?? string.Empty, body.ToCents, body.Reason ?? string.Empty), sender, ct);

    private static async Task<IResult> LogChangedRequestAsync(
        Guid id, Guid statementId, LogChangedReleaseRequestBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var logged = await sender.Send(new LogChangedReleaseRequestCommand(
            id, statementId, body.Description ?? string.Empty, body.ReceivedVia ?? string.Empty, body.ExpectedVersion, body.ReceivedAt?.UtcDateTime), ct);
        return TypedResults.Created(links.GetPathByName(http, GetRequestRouteName, new { id = logged.Id }), logged);
    }

    private static Task<IResult> RecordPaymentAsync(Guid id, RecordReleasePaymentBody body, ISender sender, CancellationToken ct) =>
        body.PaidOn is not { } paidOn
            ? Missing(nameof(RecordReleasePaymentCommand.PaidOn), "Give the day it was paid (paidOn).")
            // The statement a deposit was asked on is named in the body, so one that is not there is a 422 (the request is the route's).
            : RequestChangeAsync(id, new RecordReleasePaymentCommand(id, body.Kind ?? string.Empty, body.StatementId, body.AmountCents, paidOn,
                body.Method ?? string.Empty, body.ExpectedVersion, body.ReceiptNumber, body.PayerName, body.Note), sender, ct);

    private static Task<IResult> ReversePaymentAsync(Guid id, Guid paymentId, ReverseReleasePaymentBody body, ISender sender, CancellationToken ct) =>
        FeeChangeAsync(id, new ReverseReleasePaymentCommand(id, paymentId, body.Reason ?? string.Empty), sender, ct);

    private static async Task<IResult> ExportPaymentsAsync(ExportReleasePaymentsBody body, ISender sender, CancellationToken ct)
    {
        var export = await sender.Send(new ExportReleasePaymentsCommand(body.Year, body.Month), ct);
        return TypedResults.File(export.Content, CsvExport.ContentType, export.FileName);
    }

    /// <summary>
    /// A change to what a request costs, where the route names every record: 200 with the request read back (204 only if the
    /// read-back is refused). A request, statement or payment that is not there is the 404 <see cref="ApiProblems"/> gives it.
    /// </summary>
    private static async Task<IResult> FeeChangeAsync(Guid id, IBaseRequest command, ISender sender, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetReleaseRequestQuery(id), ct)) is { } changed
            ? TypedResults.Ok(changed)
            : TypedResults.NoContent();
    }

    private static Task<IResult> Missing(string field, string message) => Task.FromResult(ApiProblems.Invalid(field, message));

    // ----- Copies -------------------------------------------------------------------------------------------------

    private static async Task<IResult> GetCopyAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetReleaseCopyQuery(id), ct) is { } copy ? TypedResults.Ok(copy) : CopyNotFound();

    private static Task<IResult> DecideAsync(Guid id, SetReleaseCopyDecisionsBody body, ISender sender, CancellationToken ct) =>
        CopyChangeAsync(id, new SetReleaseCopyDecisionsCommand(id, body.ExpectedVersion, body.Decisions!, body.Confirmations), sender, ct);

    private static Task<IResult> DiscardAsync(Guid id, DiscardReleaseCopyBody body, ISender sender, CancellationToken ct) =>
        CopyChangeAsync(id, new DiscardReleaseCopyCommand(id, body.ExpectedVersion, body.Reason ?? string.Empty), sender, ct);

    private static async Task<IResult> IssueAsync(Guid id, IssueReleaseCopyBody body, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new IssueReleaseCopyCommand(id, body.ExpectedVersion), ct));

    // A copy not issued, or one the caller cannot see, is the query's "Copy record not found.": a 404, audited as not found.
    private static async Task<IResult> GetFileAsync(Guid id, ISender sender, CancellationToken ct)
    {
        var file = await sender.Send(new GetReleaseCopyFileQuery(id), ct);
        return TypedResults.File(file.Content, Pdf, file.FileName);
    }

    /// <summary>A change to a copy: 200 with the workbench read back (204 only if the read-back is refused, as for requests).</summary>
    private static async Task<IResult> CopyChangeAsync(Guid id, IBaseRequest command, ISender sender, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetReleaseCopyQuery(id), ct)) is { } changed
            ? TypedResults.Ok(changed)
            : TypedResults.NoContent();
    }

    // ----- Calendar and pseudonyms --------------------------------------------------------------------------------

    private static async Task<IResult> GetCalendarAsync([AsParameters] ReleaseCalendarParameters parameters, ISender sender, CancellationToken ct)
    {
        if (parameters.From is not { } from)
            return ApiProblems.Invalid(nameof(GetReleaseCalendarQuery.From), "Give the first date (from).");
        if (parameters.To is not { } to)
            return ApiProblems.Invalid(nameof(GetReleaseCalendarQuery.To), "Give the last date (to).");
        return TypedResults.Ok(await sender.Send(new GetReleaseCalendarQuery(from, to), ct));
    }

    private static async Task<IResult> GetPseudonymsAsync(Guid id, ISender sender, CancellationToken ct) =>
        TypedResults.Ok(await sender.Send(new GetIncidentPseudonymsQuery(id), ct));

    private static async Task<IResult> RecordPseudonymAsync(Guid involvementId, RecordVictimPseudonymBody body, ISender sender, CancellationToken ct)
    {
        // The command takes a date, so a missing one is named here rather than refused as a date before 2000.
        if (body.FormReceivedOn is not { } formReceivedOn)
            return ApiProblems.Invalid(nameof(RecordVictimPseudonymCommand.FormReceivedOn), "Give the day the form was received (formReceivedOn).");
        var id = await sender.Send(new RecordVictimPseudonymCommand(
            involvementId, body.Pseudonym ?? string.Empty, body.Basis ?? string.Empty, body.BasisCitation, formReceivedOn), ct);
        return TypedResults.Created((string?)null, new CreatedItemResponse(id));
    }

    private static async Task<IResult> WithdrawPseudonymAsync(Guid id, WithdrawVictimPseudonymBody body, ISender sender, CancellationToken ct)
    {
        await sender.Send(new WithdrawVictimPseudonymCommand(id, body.ExpectedVersion, body.Reason ?? string.Empty), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RecordDutyAsync(Guid id, RecordPseudonymDutyBody body, ISender sender, CancellationToken ct)
    {
        // The command takes a date, so a missing one is named here rather than refused as a date before the form arrived.
        if (body.OnDate is not { } onDate)
            return ApiProblems.Invalid(nameof(RecordPseudonymDutyCommand.OnDate), "Give the day the duty was done (onDate).");
        await sender.Send(new RecordPseudonymDutyCommand(id, body.ExpectedVersion, body.Duty ?? string.Empty, onDate, body.Note), ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// A record the body names that is not there: a 422, so a client does not take the route's record for gone. The
    /// route's own record not found (<paramref name="routeRecord"/>) stays the 404 <see cref="ApiProblems"/> gives it.
    /// </summary>
    private static IResult? ReferencedRecord(InvalidOperationException exception, string routeRecord) =>
        RequestExceptionClassifier.NotFoundRecordType(exception.Message) == routeRecord
            ? null
            : ApiProblems.ForReferencedRecord(exception);

    private static string List(IEnumerable<string> values) => string.Join(", ", values);

    // The handlers' own refusals say "Request record not found." and "Copy record not found.": the same words here.
    private static IResult RequestNotFound() => ApiProblems.NotFound("request");

    private static IResult CopyNotFound() => ApiProblems.NotFound("copy");

    private static IResult LetterNotFound() => ApiProblems.NotFound("letter");
}

/// <summary>The request queue's filters and page as query string values. Every one is optional; none carries typed text.</summary>
/// <param name="Status">Any of these statuses (Open, AwaitingClarification, RulingRequested, Closed); repeat the parameter for more than one. Left out: every status but Closed.</param>
/// <param name="Due">All (the default), Overdue, DueSoon or Attention.</param>
/// <param name="AssignedTo">Requests assigned to this user.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record ReleaseRequestListParameters(
    string[]? Status = null,
    string? Due = null,
    Guid? AssignedTo = null,
    int? Page = null,
    int? PageSize = null);

/// <summary>The calendar's range: both dates are required.</summary>
public sealed record ReleaseCalendarParameters(DateOnly? From = null, DateOnly? To = null);

/// <summary>The body of <c>POST /release-requests</c>.</summary>
/// <param name="ReceivedAt">When the request arrived, with its offset; now when left out.</param>
/// <param name="PostmarkedOn">Only for a mailed request whose receipt date cannot be established.</param>
/// <param name="IncidentIds">The incidents the request names, each one you can read.</param>
/// <param name="DueOn">A due date set by hand, never later than the law's.</param>
public sealed record LogReleaseRequestBody(
    string? RequesterName,
    string? RequesterKind,
    string? ReceivedVia,
    string? Description,
    string? RequesterOrganization = null,
    string? RequesterContact = null,
    DateTimeOffset? ReceivedAt = null,
    DateOnly? PostmarkedOn = null,
    IReadOnlyList<Guid>? IncidentIds = null,
    DateOnly? DueOn = null)
{
    public LogReleaseRequestCommand ToCommand() => new(
        RequesterName ?? string.Empty, RequesterOrganization, RequesterContact, RequesterKind ?? string.Empty,
        ReceivedVia ?? string.Empty, Description ?? string.Empty, ReceivedAt?.UtcDateTime, PostmarkedOn, IncidentIds, DueOn);
}

/// <summary>
/// The body of <c>PUT /release-requests/{id}</c>: every field of the request (a field left out is cleared), and the
/// version the correction began with.
/// </summary>
/// <param name="ReceivedAt">When the request arrived, with its offset. Required.</param>
public sealed record UpdateReleaseRequestBody(
    string? RequesterName,
    string? RequesterKind,
    string? ReceivedVia,
    string? Description,
    [property: JsonRequired] DateTimeOffset ReceivedAt,
    string? RequesterOrganization = null,
    string? RequesterContact = null,
    DateOnly? PostmarkedOn = null,
    IReadOnlyList<Guid>? IncidentIds = null,
    DateOnly? DueOn = null,
    Guid? ExpectedVersion = null)
{
    public UpdateReleaseRequestCommand ToCommand(Guid id) => new(
        id, ExpectedVersion, RequesterName ?? string.Empty, RequesterOrganization, RequesterContact, RequesterKind ?? string.Empty,
        ReceivedVia ?? string.Empty, Description ?? string.Empty, ReceivedAt.UtcDateTime, PostmarkedOn, IncidentIds, DueOn);
}

/// <summary>The body of <c>POST /release-requests/{id}/steps</c>.</summary>
/// <param name="Kind">The step (see the route's description).</param>
/// <param name="OnDate">The step's date on the agency's calendar.</param>
/// <param name="RestartClock">A clarification answer only: the deadlines count again from its date (a note says why).</param>
/// <param name="Method">A clarification sent only: how it was sent.</param>
/// <param name="ConsequenceStated">A clarification sent only: it stated that the request is withdrawn without an answer.</param>
public sealed record RecordReleaseRequestStepBody(
    string? Kind,
    DateOnly? OnDate = null,
    string? Note = null,
    bool RestartClock = false,
    string? Method = null,
    bool ConsequenceStated = false,
    Guid? ExpectedVersion = null)
{
    public RecordReleaseRequestStepCommand ToCommand(Guid id) =>
        new(id, ExpectedVersion, Kind ?? string.Empty, OnDate, Note, RestartClock, Method, ConsequenceStated);
}

/// <summary>The body of <c>POST /release-requests/{id}/close</c>.</summary>
public sealed record CloseReleaseRequestBody(string? Disposition, string? Summary, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/reopen</c>.</summary>
public sealed record ReopenReleaseRequestBody(string? Reason, Guid? ExpectedVersion = null);

/// <summary>
/// The body of <c>POST /release-requests/{id}/assign</c>. <paramref name="UserId"/> must be sent (null clears the
/// assignment), so a misspelt body is a 400 rather than an assignment cleared.
/// </summary>
public sealed record AssignReleaseRequestBody([property: JsonRequired] Guid? UserId, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/copies</c>.</summary>
/// <param name="Kind">BasicInformation or Report.</param>
/// <param name="FromCopyId">An issued copy of the same incident to start from.</param>
public sealed record CreateReleaseCopyBody(Guid? IncidentId, string? Kind, Guid? FromCopyId = null);

/// <summary>The body of <c>PUT /release-copies/{id}/decisions</c>.</summary>
/// <param name="Decisions">The decisions to record; elements not sent keep theirs.</param>
/// <param name="Confirmations">Age or Location confirmations to record.</param>
public sealed record SetReleaseCopyDecisionsBody(
    IReadOnlyList<ReleaseDecisionEntry>? Decisions,
    IReadOnlyList<ReleaseConfirmationEntry>? Confirmations = null,
    Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-copies/{id}/issue</c>: the version of the copy as you read it (required).</summary>
public sealed record IssueReleaseCopyBody(Guid? ExpectedVersion);

/// <summary>The body of <c>POST /release-copies/{id}/discard</c>.</summary>
public sealed record DiscardReleaseCopyBody(string? Reason, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/letters</c>.</summary>
/// <param name="Kind">The kind of letter (see the route's description).</param>
public sealed record StartReleaseLetterBody(string? Kind);

/// <summary>
/// The body of <c>PUT /release-requests/{id}/letters/{letterId}</c>: every field of the draft (a field left out is
/// cleared), and the version the change began with.
/// </summary>
/// <param name="Address">The requester's address as the letter prints it, a line each.</param>
/// <param name="About">A short line about what was asked, in the clerk's words.</param>
/// <param name="Body">The clerk's own paragraph; for a clarification, the question.</param>
/// <param name="AvailableAt">The hour the information will be available: a wall-clock time in the agency's zone.</param>
/// <param name="SaveAddressToRequest">Also write the address into the request's contact field.</param>
public sealed record SaveReleaseLetterBody(
    string? RecipientName,
    string? Address = null,
    string? About = null,
    string? Body = null,
    DateOnly? AvailableOn = null,
    TimeOnly? AvailableAt = null,
    string? Unavailability = null,
    string? Determination = null,
    bool EnclosureConfirmed = false,
    Guid? SignerUserId = null,
    bool SaveAddressToRequest = false,
    Guid? ExpectedVersion = null)
{
    public SaveReleaseLetterCommand ToCommand(Guid requestId, Guid letterId) => new(
        requestId, letterId, ExpectedVersion, RecipientName ?? string.Empty, Address, About, Body, AvailableOn, AvailableAt,
        Unavailability, Determination, EnclosureConfirmed, SignerUserId, SaveAddressToRequest);
}

/// <summary>The body of <c>POST /release-requests/{id}/letters/{letterId}/final</c>.</summary>
/// <param name="TextChecked">The clerk read the letter, and it holds nothing the agency withholds. Must be true.</param>
/// <param name="ExpectedVersion">The version of the letter as you read it (required).</param>
/// <param name="TextFingerprint">The letter's textFingerprint as you read it (required): a letter that would now print something else is refused as stale.</param>
public sealed record FinalizeReleaseLetterBody(bool TextChecked = false, Guid? ExpectedVersion = null, string? TextFingerprint = null);

/// <summary>The body of <c>POST /release-requests/{id}/letters/{letterId}/sent</c>.</summary>
/// <param name="SentOn">The day it was sent, on the agency's calendar. Required.</param>
/// <param name="Method">How it was sent (see the route's description).</param>
/// <param name="CertifiedMailNumber">Required for certified mail.</param>
public sealed record MarkReleaseLetterSentBody(DateOnly? SentOn, string? Method, string? CertifiedMailNumber = null, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/letters/{letterId}/discard</c>.</summary>
public sealed record DiscardReleaseLetterBody(string? Reason, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/fees</c>.</summary>
/// <param name="Kind">Estimate or FinalCharge.</param>
/// <param name="Lines">What the copies take, a line each (see the route's description).</param>
/// <param name="SeparateBuildingsOrRemoteStorage">The pages are in two or more buildings that are not connected, or in a remote storage facility.</param>
/// <param name="LessCostlyWay">A cheaper way to see the records, printed in the statement letter; left out when there is none.</param>
/// <param name="CombinedRequestIds">Other requests of the same requester and day counted with this one.</param>
public sealed record StartReleaseFeeStatementBody(
    string? Kind, IReadOnlyList<ReleaseFeeLineEntry>? Lines, bool SeparateBuildingsOrRemoteStorage = false, string? LessCostlyWay = null,
    IReadOnlyList<Guid>? CombinedRequestIds = null);

/// <summary>The body of <c>PUT /release-requests/{id}/fees/{statementId}</c>: every line and field, and the version the change began with (required).</summary>
public sealed record SaveReleaseFeeStatementBody(
    IReadOnlyList<ReleaseFeeLineEntry>? Lines, bool SeparateBuildingsOrRemoteStorage = false, string? LessCostlyWay = null,
    IReadOnlyList<Guid>? CombinedRequestIds = null, Guid? ExpectedVersion = null);

/// <summary>A step on a cost statement that takes its version alone (required).</summary>
public sealed record ReleaseFeeVersionBody(Guid? ExpectedVersion);

/// <summary>The body of <c>POST /release-requests/{id}/fees/{statementId}/told</c>.</summary>
public sealed record TellReleaseFeeBody(DateOnly? SentOn, string? Method, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/fees/{statementId}/answer</c>.</summary>
public sealed record RecordReleaseFeeAnswerBody(string? Answer, DateOnly? AnsweredOn, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/fees/{statementId}/deposit</c>.</summary>
public sealed record AskReleaseDepositBody(long AmountCents, DateOnly? AskedOn, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/fees/earlier-unpaid</c>.</summary>
/// <param name="StatementsAccepted">The itemized statements for the unpaid amounts were sent and the requester accepted them. Must be true.</param>
/// <param name="ExpectedVersion">The request's version as you read it (required).</param>
public sealed record AskReleaseEarlierUnpaidDepositBody(
    long AmountCents, string? Reason, DateOnly? AskedOn, bool StatementsAccepted = false, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/fees/{statementId}/waive</c>. <paramref name="ToCents"/> must be sent: 0 waives the whole charge.</summary>
public sealed record WaiveReleaseFeeBody(string? Ground, [property: JsonRequired] long ToCents, string? Reason, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/fees/{statementId}/changed-request</c>.</summary>
/// <param name="Description">What is asked for now.</param>
/// <param name="ReceivedAt">When the written change arrived, with its offset; now when left out.</param>
/// <param name="ExpectedVersion">The first request's version as you read it (required).</param>
public sealed record LogChangedReleaseRequestBody(
    string? Description, string? ReceivedVia, DateTimeOffset? ReceivedAt = null, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/payments</c>. No card or account number: there is no field for one.</summary>
/// <param name="StatementId">For a deposit: the statement it was asked on.</param>
/// <param name="PayerName">Who paid, when it was not the requester.</param>
/// <param name="ExpectedVersion">The request's version as you read it (required), so the same payment sent twice is not written down twice.</param>
public sealed record RecordReleasePaymentBody(
    string? Kind, long AmountCents, DateOnly? PaidOn, string? Method, Guid? StatementId = null, string? ReceiptNumber = null,
    string? PayerName = null, string? Note = null, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /release-requests/{id}/payments/{paymentId}/reverse</c>.</summary>
public sealed record ReverseReleasePaymentBody(string? Reason);

/// <summary>The body of <c>POST /release/payments/export</c>.</summary>
/// <param name="Month">1 to 12.</param>
public sealed record ExportReleasePaymentsBody(int Year, int Month);

/// <summary>The body of <c>PUT /release/letter-wording/{kind}</c>. Blank goes back to the supplied text.</summary>
/// <param name="Fingerprint">The fingerprint of the wording as you read it (required): one somebody changed since is refused as stale.</param>
public sealed record SetReleaseLetterWordingBody(string? Opening = null, string? Closing = null, string? Fingerprint = null);

/// <summary>The body of <c>POST /release/letter-wording/{kind}/review</c>. <paramref name="Reviewed"/> must be sent.</summary>
/// <param name="Fingerprint">The fingerprint of the wording that was reviewed, as it was read. Required to set the mark.</param>
public sealed record MarkReleaseLetterWordingReviewedBody([property: JsonRequired] bool Reviewed, string? Fingerprint = null);

/// <summary>The body of <c>POST /involvements/{involvementId}/pseudonym</c>.</summary>
/// <param name="Basis">The law the pseudonym rests on, as the agency's state offers it.</param>
/// <param name="BasisCitation">The law cited, for the StateLaw basis.</param>
/// <param name="FormReceivedOn">The day the victim's form arrived. Required.</param>
public sealed record RecordVictimPseudonymBody(string? Pseudonym, string? Basis, DateOnly? FormReceivedOn, string? BasisCitation = null);

/// <summary>The body of <c>POST /pseudonyms/{id}/withdraw</c>.</summary>
public sealed record WithdrawVictimPseudonymBody(string? Reason, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /pseudonyms/{id}/duties</c>.</summary>
/// <param name="OnDate">The day the duty was done. Required.</param>
public sealed record RecordPseudonymDutyBody(string? Duty, DateOnly? OnDate, string? Note = null, Guid? ExpectedVersion = null);

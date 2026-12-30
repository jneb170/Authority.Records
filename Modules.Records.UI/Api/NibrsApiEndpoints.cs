using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// NIBRS over HTTP (roadmap 1.2, PRs 6a, 6b and 6c, <c>Documents/specs/1.2-nibrs-completion.md</c>, "API changes"): an
/// incident's NIBRS view, its offense, victim and offender segments (#181), its own administrative answers (cargo
/// theft, exceptional clearance), the Texas DPS addendum (the family violence override and the Segment 9 sexual
/// assault lines), an arrest's and a citation's arrestee report (its details and whether each incident link reports
/// it), recording by hand that the state accepted or deleted a report, the agency's work queue, and the code lists and
/// field rules the segment editors follow (<c>GET /nibrs/code-lists</c>); and, from roadmap 1.10N PR 3, an offense's
/// property answer, the incident's drug choice and the re-check of the agency's accepted reports, and from its PR 5 the
/// Texas drug seizure data (Segment 8). Each endpoint
/// sends the MediatR request the classic pages sent (the incident's went in classic retirement B4), so permissions,
/// validation, the lock and lifecycle rules, the Texas gate and what each reader is shown are the server's. Another
/// agency's record is a 404.
/// </summary>
/// <remarks>
/// <para><b>Locks.</b> The segments and the segment answers (offenses, victims, offenders, cargo theft, family
/// violence, the drug seizure, the Segment 9 lines) follow the NIBRS segments' rules: free on a draft nobody holds, the caller's own
/// lock afterwards (409 <c>record.lock.required</c>, or the lock conflict naming the holder), refused once voided or
/// archived. An arrest's or a citation's NIBRS data, the link flag included, follows that record's edit rules: free
/// on a draft, the caller's lock afterwards, refused once the arrest is closed; the incident's lock is not needed. The exceptional clearance takes no lock
/// and is allowed on a closed incident, but not while another user holds the incident's lock (409
/// <c>record.locked</c>). Recording the state's acceptance or deletion writes the report's state, not the incident, so
/// it takes no lock either.</para>
/// <para><b>Texas only.</b> The <c>/texas</c> routes are a 404 (<c>nibrs.texas.unavailable</c>) for an agency whose
/// state has no DPS addendum, and the view's <c>texas</c> is null for it.</para>
/// <para><b>Who sees what.</b> The view answers what the query gives this reader: an arrestee's details only to a
/// reader who may open its arrests and citations, and the report's <c>currentFingerprint</c> (what an acceptance sends
/// back) only to a holder of <c>nibrs.report</c> who may open every record the report draws on.</para>
/// <para><b>The confirmation number.</b> An acceptance's <c>reference</c> travels in its body only. Its answer is a
/// 204 that does not echo it, and the audit trail scrubs it as typed text (#369): an SSN- or phone-shaped run is
/// replaced. The incident's view returns it as the record keeps it.</para>
/// <para><b>Children the route names.</b> An offense, victim, offender or Segment 9 line that is not on the incident,
/// and an incident that is not linked to the arrest or citation (or that the caller may not read), is a 404.</para>
/// <para><b>Names.</b> Linking a victim or an offender to a person of the name index, or moving the link, needs
/// name.read, as linking a name to an arrest does: the save copies the name record's age, sex, race and ethnicity.
/// Without it the answer is the one a name that does not exist gets (422), and a save that keeps the stored link
/// copies nothing from the name.</para>
/// <para>The NIBRS enumerations are strings over HTTP (<see cref="AddJsonConverters"/>): they reach the API first
/// here.</para>
/// <para>The request bodies live here, not in <c>ApiContracts.cs</c>, so this item does not edit the API track's
/// shared contracts file.</para>
/// </remarks>
public static class NibrsApiEndpoints
{
    private const string LastSubmission =
        "reportStatus.lastSubmission is the last submission sent to the state that carried the report (the month, the action, the outcome, and the state's errors and warnings on it), given only to a holder of nibrs.report whose scope reaches the record, null otherwise or when none did, and on the answers of POST .../acceptance and .../deletion; a result about an arrestee is withheld from a reader who may not open every arrest and citation the report was written from, one about property from a reader without property.read, each kind withheld named by one line in resultsWithheld.";

    public static RouteGroupBuilder MapNibrsApi(this RouteGroupBuilder api)
    {
        var incident = api.MapGroup("/incidents/{id:guid}/nibrs").WithTags("NIBRS");

        incident.MapGet("/", GetIncidentAsync)
            .WithSummary("The incident's NIBRS report: its segments, administrative answers, arrestees, Texas segments, report status and the check's findings")
            .WithDescription("Needs incident.read. An arrestee's details are given only to a reader who may open its arrests and citations; anyone "
                + "else sees its sequence number, DE 44 and a finding count. texas is null for an agency outside Texas. reportStatus is recomputed "
                + "now; its currentFingerprint is given only to a holder of nibrs.report who may open every arrestee and, when the report "
                + "draws on property items, holds property.read, and is what POST /nibrs/acceptance sends back as expectedFingerprint. "
                + "property (the Property Segments with their report items, and the drug order) needs property.read: without it "
                + "property.withheld is true and nothing else is given, never an empty list. Each offense's propertyLoss and "
                + "drugTypesNotSeized are the officer's answers; propertyLossDerived, the None reported without being asked, is null "
                + "without property.read. filledAnswers names the answers of this view that the entry page filled in and nobody has chosen since, or is "
                + "null where there are none: every row is one, whether or not it holds the value filled in. Its checkedAs is Checked where whoever "
                + "submitted the report for review is the one who started it, Submitted where they are not, and Opened where the agency reviews no reports "
                + "and somebody else opened it. " + LastSubmission);
        MapSegments(incident);
        incident.MapPut("/drug-priority", SetDrugPriorityAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Choose the drug types the incident reports first when more than three drug entries were seized (DE 20)")
            .WithDescription("Needs incident.write. The NIBRS segments' lock rules apply: free on a draft nobody holds, your lock afterwards "
                + $"(409). drugTypes is up to {NibrsDrugPriorities.MaxIncidentChoice} different codes, A to P or U, in the order they are "
                + "reported; empty or left out follows the agency's order (setting NibrsDrugPriority). It changes what is reported only past "
                + "three drug entries, but it is what the report says: refused while the report awaits review, and on an approved report it "
                + "needs your open amendment. The view's property.drugPriority shows the order and the two reported first.");
        incident.MapPut("/cargo-theft", SetCargoTheftAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Answer DE 2A Cargo Theft for the incident (null clears the answer)")
            .WithDescription("Needs incident.write. Free on a draft nobody holds; afterwards it needs your lock (409 otherwise).");
        incident.MapPut("/clearance", SetClearanceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Clear the incident by exceptional means (DE 4 and DE 5), or replace its exceptional clearance, with the reason")
            .WithDescription("Needs incident.clear, not the lock: allowed on a draft, open or closed incident, refused (409 record.locked) while "
                + "another user holds its lock. code is A to E, date the agency's date of the clearance (not after today), conditionsConfirmed "
                + "must be true and reason is required. An incident whose case is still open is cleared by closing the case (422 "
                + "nibrs.clearance.case-open); one already cleared by arrest on or before the date cannot be (422).");
        incident.MapPost("/clearance/removal", RemoveClearanceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove the incident's exceptional clearance (DE 4 back to N), with the reason")
            .WithDescription("Needs incident.clear. The same lock and lifecycle rules as setting it.");

        incident.MapPut("/texas/family-violence", SetTexasFamilyViolenceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Override the Texas family violence indicator (DPS T2); null returns to the value derived from the relationships")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules apply.");
        incident.MapPut("/texas/drug-seizure", SetTexasDrugSeizureAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace the incident's Texas drug seizure data (DPS Segment 8): marijuana fields and gardens, clandestine labs and precursor chemicals")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules "
                + "apply, and it is what the report says: refused while the report awaits review, and on an approved report it needs your "
                + "open amendment. marijuanaFieldType (T4, 1 to 4) and marijuanaFieldCount (T5, 1 to 9) go together; each lab count (T6) is "
                + "1 to 9 or blank; precursors (T8 and T9) is a list of up to six, each a whole quantity 1 to 9,999,999 with a measurement "
                + "GM, KG, OZ, LB, ML, LT, FO or GL, each measurement once (400 with field errors otherwise). An object with nothing "
                + "entered clears it. The drug overflow past three seized drugs is not entered here: the view's "
                + "property.drugPriority.texasOverflow shows it.");
        incident.MapPost("/texas/sexual-assault", AddTexasSexOffenseAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a Texas sexual assault (DPS Segment 9) line")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. 201 with the line's id. One line per "
                + "victim and offender (422 nibrs.texas.duplicate-line). extended is required with codes 03, 06 or 08, and its blank fields take "
                + "the matching NIBRS victim's and offender's values.");
        incident.MapPut("/texas/sexual-assault/{lineId:guid}", UpdateTexasSexOffenseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a Texas sexual assault line")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules "
                + "apply. Every field is replaced, except that blank extended fields take the matching NIBRS victim's and offender's values, as "
                + "on adding. A line that is not on the incident is a 404.");
        incident.MapDelete("/texas/sexual-assault/{lineId:guid}", RemoveTexasSexOffenseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a Texas sexual assault line")
            .WithDescription("Needs incident.write. Texas agencies only: 404 nibrs.texas.unavailable elsewhere. The NIBRS segments' lock rules "
                + "apply. A line that is not on the incident is a 404.");

        incident.MapPost("/acceptance", RecordAcceptanceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the state accepted the incident's report as shown")
            .WithDescription("Needs nibrs.report and the right to open every arrest and citation the report draws on, and property.read "
                + "when it reports property items (403 otherwise). expectedFingerprint is the reportStatus.currentFingerprint you were shown: a report changed since is a 409 concurrency, and nothing is recorded. acceptedOn "
                + "is not after today; reference, the state's confirmation number, is optional (at most 50 characters). A report not reported now "
                + "(a draft, voided, no Group A offense) is a 422, and so is a report waiting at the state in a NIBRS submission, or any while one "
                + "is being prepared (422 nibrs.report.pending-at-state: its outcome is recorded on the submission). Takes no lock. The answer "
                + "carries nothing: read GET /nibrs again.");
        incident.MapPost("/deletion", RecordDeletionAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the state deleted the incident's report")
            .WithDescription("Needs nibrs.report. For a report the state accepted (422 when it never did, or deleted it already); a deleted or voided "
                + "incident's report is the usual case. deletedOn is not after today. A report waiting at the state in a NIBRS submission, or any "
                + "while one is being prepared, is a 422 nibrs.report.pending-at-state. Takes no lock.");

        MapArrestee(api.MapGroup("/arrests/{id:guid}/nibrs").WithTags("NIBRS"), NibrsReportSourceKind.Arrest);
        MapArrestee(api.MapGroup("/citations/{id:guid}/nibrs").WithTags("NIBRS"), NibrsReportSourceKind.Citation);
        api.MapGet("/citations/nibrs/code-lists", CitationCodeListsAsync).WithTags("NIBRS")
            .WithSummary("The NIBRS code lists of a citation's arrestee fields (DE 43 to 52)")
            .WithDescription("Needs citation.read. The FBI's values of each arrestee element with their meanings, how many values "
                + "each takes and which stand alone, and the offenses DE 45 may take (Group A and Group B, none federal-only, not 09C): "
                + "the tables PUT /citations/{id}/nibrs and the NIBRS check apply, so a screen holds no NIBRS rule of its own. The "
                + "same for every agency.");

        api.MapGet("/arrests/nibrs/code-lists", ArrestCodeListsAsync).WithTags("NIBRS")
            .WithSummary("The NIBRS code lists of an arrest's arrestee fields (DE 43 to 52)")
            .WithDescription("Needs arrest.read. The same lists as GET /citations/nibrs/code-lists, for an arrest's NIBRS section: "
                + "the tables PUT /arrests/{id}/nibrs and the NIBRS check apply, so a screen holds no NIBRS rule of its own. The same "
                + "for every agency.");

        api.MapGet("/nibrs/code-lists", CodeListsAsync).WithTags("NIBRS")
            .WithSummary("The NIBRS code lists and the rules an incident's offense, victim and offender editors follow")
            .WithDescription("Needs incident.read. The FBI's values of each data element with their meanings (DE 4, 6 to 13, 25 to 35), "
                + "how many values each element takes and which stand alone, which fields each Group A offense uses, and the segment "
                + "limits (with the victim types that link a person or an organization, and the victim type suggested for each "
                + "organization type): the tables the saves and the NIBRS check apply, so a screen holds no NIBRS rule of its own. texas (the "
                + "Segment 9 sex offense codes, and Segment 8's field types, lab drug types and precursor measurements) is null for an "
                + "agency whose state has no Texas DPS addendum. The incident's findings "
                + "stay in GET /incidents/{id}/nibrs.");

        api.MapPost("/nibrs/reports/recheck", RecheckAsync).WithTags("NIBRS").Produces<NibrsReportsRecheckedDto>()
            .WithSummary("Re-evaluate the stored status of the agency's accepted NIBRS reports against their records now")
            .WithDescription("Needs nibrs.report. Re-checks the reports the work queue reaches for you (of your agency, whose record you may "
                + "read and your nibrs.report scope covers), deleted ones left out: each is rebuilt as the agency's report and its status "
                + "and change summary corrected, as an edit of its record would. Run it after a release that changes what is projected; "
                + "running it again changes nothing. checked counts the reports re-evaluated, changed those whose stored status or "
                + "summary was out of date, failed those that could not be rebuilt (logged, and left as they were). A report changed by "
                + "someone else meanwhile is a 409 concurrency: run it again.");

        api.MapGet("/nibrs/queue", QueueAsync).WithTags("NIBRS")
            .WithSummary("One page of the NIBRS work queue: accepted reports now changed (resubmit) or needing deletion, newest change first")
            .WithDescription("Needs nibrs.report. Lists, and counts, only reports whose record you may read (incident.read, arrest.read, "
                + "citation.read). status is ChangedSinceAcceptance or DeletionNeeded, or both when left out (any other is a 400). "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        api.MapGet("/nibrs/queue/submitted", SubmittedQueueAsync).WithTags("NIBRS")
            .WithSummary("One page of the NIBRS work queue's submission kinds: reports sent to the state awaiting its answer, or rejected by it")
            .WithDescription("Needs nibrs.report. kind is required: AwaitingResponse (written into a submission recorded as sent, no outcome "
                + "yet; newest submission first, then in the file's order), Rejected (the report's latest submission at the state rejected "
                + "it and the report is still the one sent, so sending it again gets the same error; one the clerk marked resolved stays, "
                + "outcome Resolved, until it is sent again) or RejectedAfterAcceptance (an error "
                + "the state passed on after accepting the report, not marked resolved); the two rejected kinds newest outcome first. "
                + "Lists, and counts, only reports whose record you may read and your nibrs.report scope reaches, as a submission's "
                + "items are listed; each row is that item with its submission's month, number and sent date. The state's results "
                + "about an arrestee are withheld from a reader who may not open every arrest and citation the report was written "
                + "from, those about property from a reader without property.read, each kind withheld named by one line in "
                + "item.resultsWithheld. The accepted reports changed since or needing deletion stay at GET /nibrs/queue. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        return incident;
    }

    /// <summary>The incident's offense, victim and offender segments (#181), as the incident page's NIBRS section edits them.</summary>
    private static void MapSegments(RouteGroupBuilder incident)
    {
        const string Locks = "The NIBRS segments' lock rules apply: free on a draft nobody holds, your lock afterwards (409).";

        incident.MapPost("/offenses", AddOffenseAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a NIBRS offense (Offense Segment) to the incident")
            .WithDescription("Needs incident.write. " + Locks + " 201 with the offense's id. offenseCode is a current Group A offense "
                + "(a Group B, federal-only or duplicate code is a 422); details may leave required fields blank, as the incident's check "
                + $"lists them. At most {IncidentOffense.MaxPerIncident} offenses.");
        incident.MapPost("/offenses/from-charges", AddOffensesFromChargesAsync).Produces<NibrsOffensesAddedResponse>()
            .WithSummary("Add an offense for each linked charge that maps to exactly one Group A code not reported yet")
            .WithDescription("Needs incident.write. " + Locks + " Every other field is left blank; a charge with several candidate codes, "
                + "a conditional mapping or no Group A code is left for you to classify. added lists the codes added, none when nothing "
                + "was.");
        incident.MapPut("/offenses/{offenseId:guid}", UpdateOffenseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a NIBRS offense; a different offenseCode reclassifies it")
            .WithDescription("Needs incident.write. " + Locks + " Every field is replaced. expectedVersion is the offense's incidentVersion as "
                + "you read it: a save over a newer version of the incident (one where an answer the entry page filled in followed a "
                + "later entry since, say) is a 409 concurrency; left out, it is not checked. An offense that is not on the incident "
                + "is a 404.");
        incident.MapDelete("/offenses/{offenseId:guid}", RemoveOffenseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a NIBRS offense, disconnecting its victims")
            .WithDescription("Needs incident.write. " + Locks + " An offense that is not on the incident is a 404.");
        incident.MapPut("/offenses/{offenseId:guid}/property-loss", SetPropertyLossAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Answer that the offense took no property (1 = None) or that it is not known (8 = Unknown), or clear the answer (DE 14)")
            .WithDescription("Needs incident.write. " + Locks + " For an offense that uses property when no report item covers it; stolen, "
                + "seized and the other losses come from the report's property. propertyLoss is 1, 8 or null (clears it, with the drug "
                + "types). drugTypesNotSeized, for a 35A answered 1 only, is up to three DE 20 codes, each once, X only with two others; "
                + "it replaces the stored ones. expectedVersion is the offense's incidentVersion, as for the offense's own save. A value the FBI could never accept is a 400 or a 422 (an answer on an offense that uses "
                + "no property, drug types on anything but a 35A answered None); whether the offense's DE 7 allows the answer is the "
                + "view's findings. Refused while the report awaits review, and on an approved report it needs your open amendment. An "
                + "offense that is not on the incident is a 404.");

        incident.MapPost("/victims", AddVictimAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a victim (Victim Segment) to the incident")
            .WithDescription("Needs incident.write. " + Locks + " 201 with the victim's id. victimType (DE 25) is required. offenseCodes "
                + "must be the incident's offenses and each relationship's offender one of its numbered offenders (422). nameId links a "
                + "person of the name index to an individual or officer victim (I, L): blank age, sex, race and ethnicity then take the name "
                + "record's values as of the incident date. It links an organization to a business, financial institution, government, "
                + "religious organization or other victim (B, F, G, R, O, the code lists' organizationVictimTypes), and nothing is "
                + "read from it; a society/public or unknown victim links no name. A name of the other kind is a 422. Linking a name "
                + "needs name.read; without it, or for a name not in the index, the answer is a 422.");
        incident.MapPut("/victims/{victimId:guid}", UpdateVictimAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace a victim")
            .WithDescription("Needs incident.write. " + Locks + " Every field is replaced, blank descriptors refilled from a linked person as "
                + "on adding, and the link must be of the kind the victim's type takes, as on adding (a new type with the link kept is "
                + "a 422 when the kinds differ). Moving the link to another name needs name.read (422); without it a save that keeps the link copies "
                + "nothing from the name. openedNameId is the nameId you were shown: a link moved to someone else since is a 422 "
                + "nibrs.name.changed. expectedVersion is the victim's incidentVersion as you read it: a save over a newer version of "
                + "the incident (one a victim's pseudonym was withdrawn from since, say) is a 409 concurrency; left out, it is not "
                + "checked. A victim that is not on the incident is a 404.");
        incident.MapDelete("/victims/{victimId:guid}", RemoveVictimAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a victim")
            .WithDescription("Needs incident.write. " + Locks + " A victim that is not on the incident is a 404.");

        incident.MapPost("/offenders", AddOffenderAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a numbered offender (Offender Segment) to the incident")
            .WithDescription("Needs incident.write. " + Locks + " 201 with the offender's id. nameId links a person of the name index, "
                + "as for a victim, with the same name.read rule. Refused (422) while the incident has offender 00, nothing known.");
        incident.MapPost("/offenders/unknown", AddUnknownOffenderAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Record that nothing is known about the offenders: the single offender 00")
            .WithDescription("Needs incident.write. " + Locks + " 201 with the offender's id. Refused (422) when the incident has offenders "
                + "already.");
        incident.MapPut("/offenders/{offenderId:guid}", UpdateOffenderAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Replace an offender")
            .WithDescription("Needs incident.write. " + Locks + " As for a victim: blank descriptors refilled from a linked name, the "
                + "name.read rule for moving the link, openedNameId and expectedVersion. An offender that is not on the incident is a "
                + "404.");
        incident.MapDelete("/offenders/{offenderId:guid}", RemoveOffenderAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove an offender and every victim's relationship to them")
            .WithDescription("Needs incident.write. " + Locks + " An offender that is not on the incident is a 404.");
    }

    /// <summary>An arrest's or a citation's arrestee report (roadmap 1.2), as the record's NIBRS section edits it.</summary>
    private static void MapArrestee(RouteGroupBuilder group, NibrsReportSourceKind kind)
    {
        var record = kind == NibrsReportSourceKind.Arrest ? "arrest" : "citation";
        var read = kind == NibrsReportSourceKind.Arrest ? "arrest.read" : "citation.read";
        var write = kind == NibrsReportSourceKind.Arrest ? "arrest.write" : "citation.write";
        var rules = kind == NibrsReportSourceKind.Arrest
            ? "The arrest's edit rules apply: free on a draft, your lock afterwards (409); a closed arrest's are not changed."
            : "The citation's edit rules apply: free on a draft, your lock afterwards (409); an issued citation can still be corrected.";

        group.MapGet("/", kind == NibrsReportSourceKind.Arrest ? GetArrestAsync : GetCitationAsync)
            .WithSummary($"The {record}'s NIBRS report: its arrestee details and suggestions, how it is reported, its apprehension and the findings")
            .WithDescription($"Needs {read}. suggestions' age, sex, race and ethnicity are given only to a reader of names. The "
                + "apprehension's transaction number, arrest date and primary record, and the findings, are given only to a reader who "
                + "may open every record of the apprehension. reportStatus is a Group B report's, recomputed now (null for an arrestee "
                + "reported on its incidents); its currentFingerprint goes only to a holder of nibrs.report, and is what POST "
                + "/nibrs/acceptance sends back. " + LastSubmission);
        group.MapPut("/", kind == NibrsReportSourceKind.Arrest ? UpdateArrestAsync : UpdateCitationAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Replace the {record}'s NIBRS arrestee details (DE {(kind == NibrsReportSourceKind.Arrest ? "43, " : "")}45 to 52)")
            .WithDescription($"Needs {write}. {rules} Blank fields take the {record}'s suggestions: without name.read nothing from "
                + $"the name index, only the {record}'s own record of the person (its age, sex and race, not its ethnicity). Required fields may stay blank, as the "
                + "check lists them. A value the FBI could never accept is a 400 or a 422."
                + (kind == NibrsReportSourceKind.Citation ? " typeOfArrest is always S for a citation and must be left blank." : ""));
        group.MapPut("/links/{incidentId:guid}", kind == NibrsReportSourceKind.Arrest ? SetArrestLinkAsync : SetCitationLinkAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Say whether the {record} is reported as the linked incident's arrestee, which clears the incident")
            .WithDescription($"Needs {write} and incident.read. {rules} reportAsArrestee is required. An incident that is not linked to the "
                + $"{record}, or that you may not read, is a 404; a voided or archived one is a 422 (incident.link.voided, "
                + "incident.link.archived, naming the incident), as its links are.");
        group.MapPost("/acceptance", kind == NibrsReportSourceKind.Arrest ? RecordArrestAcceptanceAsync : RecordCitationAcceptanceAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Record that the state accepted the Group B Arrest Report kept under this {record} as shown")
            .WithDescription("Needs nibrs.report and the right to open every record of the apprehension. The report is kept under the "
                + "apprehension's primary record: any other record, or one not reported as a Group B report now, is a 422. "
                + "expectedFingerprint is the reportStatus.currentFingerprint you were shown: a report changed since is a 409 "
                + "concurrency. acceptedOn is not after today; reference is optional (at most 50 characters). A report waiting at the state in a "
                + "NIBRS submission, or any while one is being prepared, is a 422 nibrs.report.pending-at-state. Takes no lock.");
        group.MapPost("/deletion", kind == NibrsReportSourceKind.Arrest ? RecordArrestDeletionAsync : RecordCitationDeletionAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Record that the state deleted the Group B Arrest Report kept under this {record}")
            .WithDescription("Needs nibrs.report. For a report the state accepted (422 when it never did, or deleted it already). "
                + "deletedOn is not after today. A report waiting at the state in a NIBRS submission, or any while one is being prepared, is a "
                + "422 nibrs.report.pending-at-state. Takes no lock.");
    }

    /// <summary>
    /// The NIBRS enumerations as strings over HTTP only (the API skill, "Enums"): they reach the API first here, and the
    /// audit trail and the outbox keep their numbers. <see cref="NibrsMappingKind"/> is not one: it reached the API
    /// earlier as a number (<c>ChargeDto</c>).
    /// </summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<NibrsReportStatus>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsReportSourceKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsReportType>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsFindingSeverity>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsArrestSourceKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsOffenseGroup>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsArrestReportKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmittedQueueKind>());
    }

    private static Task<IncidentNibrsDto> GetIncidentAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetIncidentNibrsQuery(id), ct);

    private static Task<IResult> AddOffenseAsync(
        Guid id, SaveIncidentOffenseRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        CreateAsync(id, "offenses", c => sender.Send(new SaveIncidentOffenseCommand(id, null, request.OffenseCode ?? string.Empty, request.Details!), c),
            sender, users, user, ct);

    private static Task<IResult> AddOffensesFromChargesAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SegmentWriteAsync(IncidentApiEndpoints.Locked(id, sender), async () =>
            TypedResults.Ok(new NibrsOffensesAddedResponse(await sender.Send(new AddOffensesFromChargesCommand(id), ct))), sender, users, user, ct);

    private static Task<IResult> UpdateOffenseAsync(
        Guid id, Guid offenseId, SaveIncidentOffenseRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, offenseId, c => sender.Send(new SaveIncidentOffenseCommand(id, offenseId, request.OffenseCode ?? string.Empty, request.Details!, request.ExpectedVersion), c),
            sender, users, user, ct);

    private static Task<IResult> RemoveOffenseAsync(Guid id, Guid offenseId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, offenseId, c => sender.Send(new RemoveIncidentOffenseCommand(id, offenseId), c), sender, users, user, ct);

    private static Task<IResult> SetPropertyLossAsync(
        Guid id, Guid offenseId, SetOffensePropertyLossRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, offenseId, c => sender.Send(new SetOffensePropertyLossCommand(id, offenseId, request.PropertyLoss, request.DrugTypesNotSeized, request.ExpectedVersion), c),
            sender, users, user, ct);

    private static Task<IResult> SetDrugPriorityAsync(
        Guid id, SetDrugPriorityRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetIncidentDrugPriorityCommand(id, request.DrugTypes), id, sender, users, user, ct);

    private static Task<NibrsReportsRecheckedDto> RecheckAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new RecheckNibrsReportsCommand(), ct);

    private static Task<IResult> AddVictimAsync(
        Guid id, IncidentVictimDetails details, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        CreateAsync(id, "victims", c => sender.Send(new SaveIncidentVictimCommand(id, null, details), c), sender, users, user, ct);

    private static Task<IResult> UpdateVictimAsync(
        Guid id, Guid victimId, SaveIncidentVictimRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, victimId, c => sender.Send(new SaveIncidentVictimCommand(id, victimId, request.Details!, request.OpenedNameId, request.ExpectedVersion), c),
            sender, users, user, ct);

    private static Task<IResult> RemoveVictimAsync(Guid id, Guid victimId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, victimId, c => sender.Send(new RemoveIncidentVictimCommand(id, victimId), c), sender, users, user, ct);

    private static Task<IResult> AddOffenderAsync(
        Guid id, IncidentOffenderDetails details, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        CreateAsync(id, "offenders", c => sender.Send(new SaveIncidentOffenderCommand(id, null, details), c), sender, users, user, ct);

    private static Task<IResult> AddUnknownOffenderAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        CreateAsync(id, "offenders", c => sender.Send(new AddUnknownOffenderCommand(id), c), sender, users, user, ct);

    private static Task<IResult> UpdateOffenderAsync(
        Guid id, Guid offenderId, SaveIncidentOffenderRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, offenderId, c => sender.Send(new SaveIncidentOffenderCommand(id, offenderId, request.Details!, request.OpenedNameId, request.ExpectedVersion), c),
            sender, users, user, ct);

    private static Task<IResult> RemoveOffenderAsync(Guid id, Guid offenderId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChildWriteAsync(id, offenderId, c => sender.Send(new RemoveIncidentOffenderCommand(id, offenderId), c), sender, users, user, ct);

    private static Task<NibrsArrestReportDto> GetArrestAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetArrestNibrsQuery(id), ct);

    private static Task<NibrsArrestReportDto> GetCitationAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetCitationNibrsQuery(id), ct);

    private static Task<IResult> UpdateArrestAsync(
        Guid id, NibrsArresteeDetails details, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SendAsync(new UpdateArrestNibrsCommand(id, details), ArrestApiEndpoints.Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> UpdateCitationAsync(
        Guid id, NibrsArresteeDetails details, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SendAsync(new UpdateCitationNibrsCommand(id, details), CitationApiEndpoints.Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> SetArrestLinkAsync(
        Guid id, Guid incidentId, SetLinkReportingRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        request.ReportAsArrestee is { } report
            ? SendAsync(new SetArrestLinkReportingCommand(id, incidentId, report), ArrestApiEndpoints.Locked(id, sender), sender, users, user, ct)
            : Task.FromResult(ReportAsArresteeRequired());

    private static Task<IResult> SetCitationLinkAsync(
        Guid id, Guid incidentId, SetLinkReportingRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        request.ReportAsArrestee is { } report
            ? SendAsync(new SetCitationLinkReportingCommand(id, incidentId, report), CitationApiEndpoints.Locked(id, sender), sender, users, user, ct)
            : Task.FromResult(ReportAsArresteeRequired());

    private static IResult ReportAsArresteeRequired() =>
        ApiProblems.Invalid("reportAsArrestee", "Say whether the record is reported as the incident's arrestee.");

    private static Task<IResult> RecordArrestAcceptanceAsync(Guid id, RecordNibrsAcceptanceRequest request, ISender sender, CancellationToken ct) =>
        AcceptAsync(NibrsReportSourceKind.Arrest, id, request, sender, ct);

    private static Task<IResult> RecordCitationAcceptanceAsync(Guid id, RecordNibrsAcceptanceRequest request, ISender sender, CancellationToken ct) =>
        AcceptAsync(NibrsReportSourceKind.Citation, id, request, sender, ct);

    private static Task<IResult> RecordArrestDeletionAsync(Guid id, RecordNibrsDeletionRequest request, ISender sender, CancellationToken ct) =>
        DeleteAsync(NibrsReportSourceKind.Arrest, id, request, sender, ct);

    private static Task<IResult> RecordCitationDeletionAsync(Guid id, RecordNibrsDeletionRequest request, ISender sender, CancellationToken ct) =>
        DeleteAsync(NibrsReportSourceKind.Citation, id, request, sender, ct);

    private static Task<IResult> SetCargoTheftAsync(
        Guid id, SetCargoTheftRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetIncidentCargoTheftCommand(id, request.CargoTheft), id, sender, users, user, ct);

    private static Task<IResult> SetClearanceAsync(
        Guid id, SetExceptionalClearanceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetExceptionalClearanceCommand(
            id, request.Code ?? string.Empty, request.Date ?? default, request.ConditionsConfirmed ?? false, request.Reason ?? string.Empty),
            id, sender, users, user, ct);

    private static Task<IResult> RemoveClearanceAsync(
        Guid id, ReasonRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new RemoveExceptionalClearanceCommand(id, request.Reason ?? string.Empty), id, sender, users, user, ct);

    private static Task<IResult> SetTexasFamilyViolenceAsync(
        Guid id, SetTexasFamilyViolenceRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetTexasFamilyViolenceCommand(id, request.Override), id, sender, users, user, ct);

    private static Task<IResult> SetTexasDrugSeizureAsync(
        Guid id, TexasDrugSeizure seizure, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new SetTexasDrugSeizureCommand(id, seizure), id, sender, users, user, ct);

    private static Task<IResult> AddTexasSexOffenseAsync(
        Guid id, TexasSexOffenseLine line, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SegmentWriteAsync(IncidentApiEndpoints.Locked(id, sender), async () =>
        {
            var lineId = await sender.Send(new AddTexasSexOffenseCommand(id, line), ct);
            return TypedResults.Created($"{ApiRoutes.V1}/incidents/{id}/nibrs/texas/sexual-assault/{lineId}", new CreatedItemResponse(lineId));
        }, sender, users, user, ct);

    private static Task<IResult> UpdateTexasSexOffenseAsync(
        Guid id, Guid lineId, TexasSexOffenseLine line, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new UpdateTexasSexOffenseCommand(id, lineId, line), id, sender, users, user, ct);

    private static Task<IResult> RemoveTexasSexOffenseAsync(
        Guid id, Guid lineId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        WriteAsync(new RemoveTexasSexOffenseCommand(id, lineId), id, sender, users, user, ct);

    // The source is the route's record; each page records acceptance and deletion of its own record's report only.
    private static Task<IResult> RecordAcceptanceAsync(Guid id, RecordNibrsAcceptanceRequest request, ISender sender, CancellationToken ct) =>
        AcceptAsync(NibrsReportSourceKind.Incident, id, request, sender, ct);

    private static Task<IResult> RecordDeletionAsync(Guid id, RecordNibrsDeletionRequest request, ISender sender, CancellationToken ct) =>
        DeleteAsync(NibrsReportSourceKind.Incident, id, request, sender, ct);

    private static async Task<IResult> AcceptAsync(
        NibrsReportSourceKind kind, Guid id, RecordNibrsAcceptanceRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsAcceptanceCommand(
            kind, id, request.ExpectedFingerprint ?? string.Empty, request.AcceptedOn ?? default, request.Reference), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> DeleteAsync(NibrsReportSourceKind kind, Guid id, RecordNibrsDeletionRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsDeletionCommand(kind, id, request.DeletedOn ?? default), ct);
        return TypedResults.NoContent();
    }

    private static Task<NibrsCodeListsDto> CodeListsAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsCodeListsQuery(), ct);

    private static Task<NibrsArresteeCodeListsDto> CitationCodeListsAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetCitationNibrsCodeListsQuery(), ct);

    private static Task<NibrsArresteeCodeListsDto> ArrestCodeListsAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetArrestNibrsCodeListsQuery(), ct);

    private static Task<PagedResult<NibrsWorkQueueItemDto>> QueueAsync([AsParameters] NibrsQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsWorkQueueQuery(parameters.Status, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<PagedResult<NibrsSubmittedQueueItemDto>> SubmittedQueueAsync(
        [AsParameters] NibrsSubmittedQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsSubmittedQueueQuery(parameters.Kind, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    /// <summary>A write to the incident's NIBRS segments that answers nothing: 204, or the refusal <see cref="SegmentWriteAsync"/> gives it.</summary>
    private static Task<IResult> WriteAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SendAsync(command, IncidentApiEndpoints.Locked(id, sender), sender, users, user, ct);

    /// <summary>A write to an arrest's, a citation's or an incident's NIBRS data that answers nothing.</summary>
    private static Task<IResult> SendAsync(IRequest command, LockedRecord record, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SegmentWriteAsync(record, async () =>
        {
            await sender.Send(command, ct);
            return TypedResults.NoContent();
        }, sender, users, user, ct);

    /// <summary>Adds an offense, victim or offender: 201 with its id, at the address its PUT and DELETE take.</summary>
    private static Task<IResult> CreateAsync(
        Guid id, string segment, Func<CancellationToken, Task<Guid>> add, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        SegmentWriteAsync(IncidentApiEndpoints.Locked(id, sender), async () =>
        {
            var childId = await add(ct);
            return TypedResults.Created($"{ApiRoutes.V1}/incidents/{id}/nibrs/{segment}/{childId}", new CreatedItemResponse(childId));
        }, sender, users, user, ct);

    /// <summary>
    /// Changes or removes the offense, victim or offender the route names. The empty id is no child's: the saves read it
    /// as "add", so it is answered as one not on the incident.
    /// </summary>
    private static Task<IResult> ChildWriteAsync(
        Guid id, Guid childId, Func<CancellationToken, Task> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        childId == Guid.Empty
            ? Task.FromResult(ChildNotFound("That record is not on this incident."))
            : SegmentWriteAsync(IncidentApiEndpoints.Locked(id, sender), async () =>
            {
                await send(ct);
                return TypedResults.NoContent();
            }, sender, users, user, ct);

    /// <summary>
    /// Sends a write to a record's NIBRS data: a lock refusal is the 409 naming the holder
    /// (<see cref="ApiRecordWrites.LockConflictAsync"/>), as for the record's own save, and a child the route names that
    /// is not there (an offense, victim, offender or Segment 9 line not on the incident, an incident not linked to the
    /// arrest or citation) a 404, as a child the route names under its parent is. Any other refusal is mapped by
    /// <see cref="ApiProblems"/>, the Texas gate included.
    /// </summary>
    private static async Task<IResult> SegmentWriteAsync(
        LockedRecord record, Func<Task<IResult>> send, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, record, sender, users, user, ct);
        }
        catch (DomainException ex) when (ChildNotFoundCodes.Contains(ex.Code))
        {
            return ChildNotFound(ex.Message);
        }
    }

    private static readonly HashSet<string> ChildNotFoundCodes =
    [
        Incident.TexasSexOffenseNotFoundCode,
        Incident.OffenseNotFoundCode,
        Incident.VictimNotFoundCode,
        Incident.OffenderNotFoundCode,
        NibrsArresteeErrors.LinkNotFoundCode,
    ];

    private static IResult ChildNotFound(string message) =>
        ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found", message);
}

/// <summary>An offense's property answer (DE 14), as <c>SetOffensePropertyLossCommand</c> takes it.</summary>
/// <param name="PropertyLoss">1 = None or 8 = Unknown; null clears the answer and the drug types.</param>
/// <param name="DrugTypesNotSeized">For a 35A answered 1 only: up to three DE 20 codes of drugs that were not seized (flushed, swallowed, used undercover). Replaces the stored ones; left out or empty, none.</param>
/// <param name="ExpectedVersion">
/// The offense's <c>incidentVersion</c> as you read it (optional). A save over a newer version of the incident is a 409
/// <c>concurrency</c>: reload the offense and make the change again.
/// </param>
public sealed record SetOffensePropertyLossRequest(string? PropertyLoss, IReadOnlyList<string>? DrugTypesNotSeized = null, Guid? ExpectedVersion = null);

/// <summary>The drug types an incident reports first past three drug entries.</summary>
/// <param name="DrugTypes">Up to two different DE 20 codes, A to P or U, in the order reported; left out or empty, the agency's order.</param>
public sealed record SetDrugPriorityRequest(IReadOnlyList<string>? DrugTypes);

/// <summary>NIBRS DE 2A Cargo Theft: true (Y), false (N), or null to clear the answer.</summary>
public sealed record SetCargoTheftRequest(bool? CargoTheft);

/// <summary>An exceptional clearance (DE 4 and DE 5), as <c>SetExceptionalClearanceCommand</c> takes it.</summary>
/// <param name="Code">DE 4: A Death of Offender, B Prosecution Declined, C In Custody of Other Jurisdiction, D Victim Refused to Cooperate, E Juvenile/No Custody.</param>
/// <param name="Date">DE 5, the agency's date the incident was cleared (<c>2026-11-20</c>), not after today.</param>
/// <param name="ConditionsConfirmed">The user confirmed the four conditions: the offender is identified, there is probable cause to arrest, charge and prosecute, the offender's location is known, and a reason outside the agency's control prevents the arrest. Must be true.</param>
/// <param name="Reason">What the conditions rest on, or why an earlier clearance is replaced; at most 500 characters.</param>
public sealed record SetExceptionalClearanceRequest(string? Code, DateOnly? Date, bool? ConditionsConfirmed, string? Reason);

/// <summary>The Texas family violence indicator (DPS T2) as the officer sets it, or null to use the value derived from the relationships.</summary>
public sealed record SetTexasFamilyViolenceRequest(bool? Override);

/// <summary>A NIBRS offense (the Offense Segment), as <c>SaveIncidentOffenseCommand</c> takes it.</summary>
/// <param name="OffenseCode">DE 6: a current Group A offense code (<c>120</c>, <c>13A</c>, <c>23H</c>). A different code on a PUT reclassifies the offense.</param>
/// <param name="Details">DE 7 to DE 13. Required fields may be left blank: the incident's NIBRS check lists them.</param>
/// <param name="ExpectedVersion">
/// On a PUT, the offense's <c>incidentVersion</c> as you read it (optional). A save over a newer version of the incident is a 409
/// <c>concurrency</c>: reload the offense and make the change again. An offense being added has none.
/// </param>
public sealed record SaveIncidentOffenseRequest(string? OffenseCode, IncidentOffenseDetails? Details, Guid? ExpectedVersion = null);

/// <summary>The offense codes added from the incident's linked charges, none when nothing was.</summary>
public sealed record NibrsOffensesAddedResponse(IReadOnlyList<string> Added);

/// <summary>A victim's replacement (the Victim Segment).</summary>
/// <param name="Details">Every field of the victim, as on adding.</param>
/// <param name="OpenedNameId">The <c>nameId</c> you were shown, optional: a link moved to another name since is refused (422 <c>nibrs.name.changed</c>).</param>
/// <param name="ExpectedVersion">
/// The victim's <c>incidentVersion</c>, as you read it (optional). A save over a newer version of the incident is a 409
/// <c>concurrency</c>, as after a victim's pseudonym is withdrawn: reload the victim and make the change again.
/// </param>
public sealed record SaveIncidentVictimRequest(IncidentVictimDetails? Details, Guid? OpenedNameId = null, Guid? ExpectedVersion = null);

/// <summary>An offender's replacement (the Offender Segment).</summary>
/// <param name="Details">Every field of the offender, as on adding.</param>
/// <param name="OpenedNameId">As for a victim.</param>
/// <param name="ExpectedVersion">As for a victim: the offender's <c>incidentVersion</c>.</param>
public sealed record SaveIncidentOffenderRequest(IncidentOffenderDetails? Details, Guid? OpenedNameId = null, Guid? ExpectedVersion = null);

/// <summary>Whether an arrest or a citation is reported as a linked incident's arrestee.</summary>
/// <param name="ReportAsArrestee">True reports it as the incident's arrestee, which clears the incident; false does not. Required.</param>
public sealed record SetLinkReportingRequest(bool? ReportAsArrestee);

/// <summary>That the state accepted the record's report as shown.</summary>
/// <param name="ExpectedFingerprint">The report's <c>currentFingerprint</c> as you were shown it.</param>
/// <param name="AcceptedOn">The date the state accepted it (<c>2026-11-20</c>), not after today.</param>
/// <param name="Reference">The state's confirmation number, optional, at most 50 characters.</param>
public sealed record RecordNibrsAcceptanceRequest(string? ExpectedFingerprint, DateOnly? AcceptedOn, string? Reference = null)
{
    /// <summary>Never prints the confirmation number, which the audit trail scrubs as typed text (#369).</summary>
    public override string ToString() =>
        $"{nameof(RecordNibrsAcceptanceRequest)} {{ AcceptedOn = {AcceptedOn:yyyy-MM-dd}, Reference = {(Reference is null ? "null" : "provided")} }}";
}

/// <summary>That the state deleted the record's report.</summary>
/// <param name="DeletedOn">The date the state deleted it (<c>2026-11-20</c>), not after today.</param>
public sealed record RecordNibrsDeletionRequest(DateOnly? DeletedOn);

/// <summary>The NIBRS work queue's filter and page as query string values. Every one is optional.</summary>
/// <param name="Status">ChangedSinceAcceptance or DeletionNeeded; both when left out.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NibrsQueueParameters(NibrsReportStatus? Status = null, int? Page = null, int? PageSize = null);

/// <summary>The NIBRS work queue's submission kinds, as query string values.</summary>
/// <param name="Kind">AwaitingResponse, Rejected or RejectedAfterAcceptance; required.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NibrsSubmittedQueueParameters(NibrsSubmittedQueueKind? Kind = null, int? Page = null, int? PageSize = null);

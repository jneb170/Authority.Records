using MediatR;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Api;

/// <summary>
/// The court order register over HTTP (roadmap 1.20 and 3.3, PR 3; <c>Documents/specs/3.3-sealing-and-expunction.md</c>,
/// "API Changes"): the queue, an order as received with its matters, the records the search proposes for it, the scope a
/// clerk declares and a second person confirms, holds, and closing without an effect. Each endpoint sends one MediatR
/// request and decides nothing: who may see and work the register, which records a caller may put on an order, the
/// two-person rules, the dates, and what the audit trail keeps are the requests'. Nothing here changes a record: carrying
/// an order out is a later slice.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> <c>court-order.read</c> reads the queue and an order; <c>court-order.write</c> logs, corrects, finds
/// candidates, scopes, holds and proposes a close; <c>court-order.confirm</c> confirms a scope or a close. All four are
/// restricted access (the Records role holds them by default; the administrator does not). An order is found only by
/// holders of <c>court-order.read</c>, so every change needs it too (404 without it). A record put on an order, set aside
/// from it, or shown among its candidates needs its type's read and the record in the caller's reach (1.3's restrictions);
/// the register's read does not open the records an order names: a line or a set-aside the caller cannot open is counted,
/// nothing of it shown. Once an order to seal is carried out only a custodian of records (<c>restricted.sealed</c>) finds it: a 404 for anyone else
/// (D21). The module is core and cannot be switched off.</para>
/// <para><b>Errors.</b> A caller without the permission a route needs is a 403 before anything is read. An order the
/// caller cannot see, in another agency, or a change sent without the register's read, is a 404. A record
/// the body names that the caller cannot open, or that is not there, is a 422 that does not tell the two apart. A change sent
/// with an older <c>expectedVersion</c> is a 409 <c>concurrency</c>. A refusal is a 422 with the domain's code:
/// <c>court-order.kind</c>, <c>court-order.date</c>, <c>court-order.status</c>, <c>court-order.hold</c>,
/// <c>court-order.disposition</c>, <c>court-order.note</c>, <c>court-order.instruction</c>, <c>court-order.person</c>, <c>court-order.record</c>,
/// <c>court-order.set-aside</c>, <c>court-order.matter</c>, <c>court-order.scope</c>, <c>court-order.scope.stale</c>,
/// <c>court-order.involvement</c>, <c>court-order.pseudonym</c>, <c>court-order.identity</c>, <c>court-order.substitute</c>, <c>court-order.rows</c>,
/// <c>court-order.scope.unreadable</c>, <c>court-order.second-person</c>, <c>court-order.candidates-undecided</c>, <c>court-order.case-alone</c>,
/// <c>court-order.retained-line</c>, <c>court-order.custodian</c>, <c>court-order.no-custodian</c>, <c>court-order.reduced</c>, and for a visitor of the public demo, whatever they ask to change,
/// <c>court-order.demo</c>. No
/// refusal names a person, a record number or a record type (D25).</para>
/// <para><b>Contracts.</b> Every code (kinds, statuses, senders, methods, dispositions, reasons) is a string. The bodies
/// live here, not in <c>ApiContracts.cs</c>, as the other areas added since 1.18 keep theirs, each named after the command it
/// builds. The subject's name and date of birth travel only in the bodies of the log and the correction and in an order's
/// read, never in a URL; the audit trail omits them, the court, the cause number, every note and every record an order
/// reaches (D21, D25).</para>
/// </remarks>
public static class CourtOrderApiEndpoints
{
    private const string GetRouteName = "api.v1.court-orders.get";

    public static RouteGroupBuilder MapCourtOrderApi(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/court-orders").WithTags("Court orders");

        orders.MapGet("/", ListAsync).Produces<PagedResult<CourtOrderListItemDto>>()
            .WithSummary("The court order queue: one page of the agency's orders, the soonest date first")
            .WithDescription($"Needs court-order.read. status may be given more than once ({List(CourtOrders.Statuses)}); left out, "
                + $"every order with work still to do ({List(CourtOrders.OpenStatuses)}, one closed as no records until the register has forgotten its person, and one closed as "
                + "cannot identify while a letter the law asks for is not recorded as sent). There is no kind filter: the trail names "
                + "every order a page listed, so a filtered page would tell it which orders share a kind (each item carries its "
                + "kindCode). Orders with a date come first, soonest first (dueIsStatutory says whether the law sets it or it is the "
                + "agency's target); a petition notice has none yet and follows, oldest first. The subject is not in the list. "
                + "needsCustodian marks an order that cannot go on until the agency has a custodian of records: it seals records or keeps one closed, or the "
                + "agency holds a sealed one, so that nobody can confirm its scope. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400. Audited as a List naming "
                + "the orders.");

        orders.MapGet("/kinds", KindsAsync).Produces<IReadOnlyList<CourtOrderKindDto>>()
            .WithSummary("The kinds of court order the agency's state offers, with the law each rests on and how its date is counted")
            .WithDescription("Needs court-order.read. A Texas agency is offered the Texas statutes' kinds and the generic ones; any "
                + "other agency only the generic ones, which cite no statute (the clerk types the authority the order cites: "
                + "needsAuthority). exemptHelp says what that law lets the agency leave out of the order, where it names any.");

        orders.MapPost("/", LogAsync).Produces<LoggedCourtOrder>(StatusCodes.Status201Created)
            .WithSummary("Log a court order, or a petition notice that came before one; 201 with its id, number and date")
            .WithDescription($"Needs court-order.write and court-order.read. kindCode is one GET /court-orders/kinds lists (another is "
                + "a 422 court-order.kind). subjectName is the person as the order states it; the driver licence and social "
                + "security numbers on the order are not stored (search the name index with them). receivedOn, receivedFrom "
                + $"({List(CourtOrders.Senders)}) and receivedBy ({List(CourtOrders.Methods)}) are given together; left out, the entry "
                + "is a petition notice (Noticed) with no date until the order arrives (POST /court-orders/{id}/receipt). court is "
                + "required unless the state repository sent the order's information on. returnOnly marks an order to destroy "
                + "records entered under a provision that does not allow obliteration. The date is worked out from the receipt "
                + "and stored with its basis. A refused entry takes no number.");

        orders.MapGet("/{id:guid}", GetAsync).WithName(GetRouteName).Produces<CourtOrderDto>()
            .WithSummary("One court order: as received, its matters, its scope, what was set aside, and where it stands")
            .WithDescription("Needs court-order.read. A scope line or a set-aside whose record you could not have put on the order "
                + "(its type's read, the record in your reach, and the read of name records where a line names a person), or that is on an "
                + "incident or a case (for mistaken identity an arrest too) with a victim whose name a pseudonym keeps from you, or on an arrest that lists somebody whose name is kept from you "
                + "or a record linked to such an arrest that you can open, or that puts somebody in a wrongly named "
                + "person's place whose name record is closed to you, or that is on a field contact that keeps something from you, "
                + "or, unless you may see every victim's name in the agency, a carried-out line that removed an incident or a case or took a person out of one (then a line or a set-aside on that incident's case too, and for mistaken identity on an arrest on it), "
                + "or, unless you are a custodian of records, that keeps or kept its record closed on an order to destroy that was carried out, "
                + "has readable false and nothing of it but its id (of a line, when and by whom it was added too). canBeConfirmedByCaller and "
                + "closeCanBeConfirmedByCaller say whether the second-person rule and what you can open let you confirm; they do "
                + "not say whether you hold court-order.confirm. confirmedByCustodian says that the scope, and a close as no records or cannot identify, is a "
                + "custodian of records' to confirm: the agency has one, or holds a sealed record, which nobody else's search shows, or the order, not carried out yet, keeps a record closed. needsCustodian says that the agency "
                + "has none and the order waits for one. An order to seal that was carried out is a 404 for anyone but a custodian. "
                + $"letters are those recorded as sent, possibleLetters the kinds ({List(CourtOrders.LetterKinds)}) that fit how the order ended (one can still have to wait, as verificationWaitsFor says), lettersOwed those of them its law asks for and nobody "
                + $"recorded yet, and verificationWaitsFor what is still to happen before the order can be verified ({List(CourtOrders.VerificationWaits)}). isReduced says that the order has ended and the register "
                + "forgot whom it was about: subjectName is empty, the court, the cause number, the matters, the set-asides and every typed text are gone unless the agency keeps the court's reference, and a line has no record "
                + "but where the order lets the agency keep it. undecidedCandidates is also counted on a carried-out order, for what was entered since. Audited as a view of the order.");

        orders.MapGet("/{id:guid}/closes-with", ClosesWithAsync).Produces<CourtOrderClosesWithDto>()
            .WithSummary("For a custodian of records: what closes with each report an order seals or keeps closed")
            .WithDescription("Needs restricted.sealed, which only the Custodian of records role holds (403 for anyone else), and court-order.read (otherwise a 404). "
                + "For each incident with a Seal line, or a Retain line that keeps it closed: the other people on it, the arrests and citations on it that the order neither seals nor removes and that lose their "
                + "report, its case with who works it and its filings to the prosecutor, the items of evidence taken in from it and the warrants entered from it. "
                + "What you cannot open is counted in notShown; otherPeople is null, and counted in otherPeopleNotShown, without name.read or where a victim on "
                + "the report has a pseudonym you may not see behind. filingsThatStay are the filings against the order's subject that name no arrest, on a "
                + "case the order leaves open. A filing that goes with a record the order removes is in neither. An order that seals nothing has nothing in it. Audited as a view of the order, which names no record; "
                + "each report shown that is restricted, and each victim shown by a name that a pseudonym keeps from others, is audited as when the report is opened.");

        orders.MapPut("/{id:guid}", UpdateAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Correct an order's details as received; 200 with the order")
            .WithDescription("Needs court-order.write. Replaces every field it carries: a field left out is cleared. The kind never "
                + "changes. A correction to what the order says (the person, the court and cause, the county, the day signed, "
                + "the law cited, return-only) takes a declared or confirmed scope back to Received; the day it became final and "
                + "a hearing date do not. expectedVersion is the version you read.");

        orders.MapPost("/{id:guid}/receipt", ReceiptAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record when and how the order arrived, or correct it; 200 with the order")
            .WithDescription("Needs court-order.write. After a petition notice, or after the court was told the order could not be "
                + "matched (CannotIdentify), this records the order's arrival and the order is Received; otherwise it corrects the "
                + "receipt. The dates are worked out again from it; a date set by hand is kept only while it still fits.");

        orders.MapPost("/{id:guid}/due-date", DueDateAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Set the date the order is worked to by hand; 200 with the order")
            .WithDescription("Needs court-order.write. An agency target moves to any date from the day of receipt, with a note "
                + "saying why; a date the law sets can only be brought forward (422 court-order.date).");

        orders.MapPost("/{id:guid}/matters", AddMatterAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Add a matter the order lists; 201 with its id")
            .WithDescription("Needs court-order.write. A matter is what is charged or alleged, its arrest or conduct date and offense "
                + "date, the case or cause number, the arresting agency as written and the state tracking number. It opens a "
                + "declared or confirmed scope again. Read the order for its new version.");

        orders.MapDelete("/{id:guid}/matters/{matterId:guid}", RemoveMatterAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a matter off the order; 200 with the order")
            .WithDescription("Needs court-order.write. expectedVersion (query) is the version you read. A matter that is not on the "
                + "order is a 422 court-order.matter.");

        orders.MapGet("/{id:guid}/candidates", CandidatesAsync).Produces<CourtOrderCandidatesDto>()
            .WithSummary("The records the search proposes for the order, each with why it matched and how it is decided")
            .WithDescription("Needs court-order.write and court-order.read. From the subject's name and date of birth and the "
                + "matters' dates: arrests and citations of the person (the name index's matches, merged names included, and the "
                + "name recorded at the time), of anyone born that day and of the matters' days; the incidents and cases linked to "
                + "them; and the reports the person is on in any role, or that name them as an offender or a victim in their crime data alone, or only as who drove or owned a vehicle or owned an item on them. Deleted records are proposed too. Beside them, otherRecords "
                + "lists the person's warrants, the protection orders naming them and the field contacts they are on (by name record, "
                + "or by the name recorded on the contact), which no scope line can carry (under an order to seal a field contact is among the candidates "
                + "instead, since a line can seal it): each is shown "
                + "to the readers of its own module (a sealed warrant only with warrant.confidential), dated unless it is deleted "
                + "and you may not see deleted ones, with its roles (Subject; Restrained, Protected; Contacted, Driver, "
                + "Passenger, Companion), and decided by a set-aside alone (HandledByHand where the order "
                + "reaches it and the agency deals with it outside the register). Each candidate has its reasons "
                + "(Name, RecordedName, DateOfBirth, MatterDate, Linked, PersonInvolved, CrimeData, Vehicle, Property), where the order's effect would start it "
                + "(suggestedDisposition: nothing is in the scope until you add it; null under an order to seal with suggestionNote saying why), and its decision (InScope, SetAside, "
                + "Undecided, or Sealed for a match another order sealed since this order to seal was carried out: it asks for no decision here). A record you cannot open is counted in hiddenCount, never shown, and so is an incident or a case (for mistaken identity an arrest too) with a victim "
                + "whose name a pseudonym keeps from you, an arrest that lists somebody whose name is kept from you, a field contact that keeps something from you "
                + "(someone on it, their vehicle, or their details in a text or on somebody else's copy), and an incident, a case or a field contact linked to such an arrest that you can open, whatever was decided on them, and so, unless you may see every victim's name in the agency, "
                + "is an incident that a carried-out line took a person out of, with its case (for mistaken identity its arrests too); a sealed record is shown to a custodian of records, with "
                + "isSealed, and neither shown to anyone else nor counted, unless a custodian decided on it on this order: it is then counted as any other you cannot open. undecidedCount counts every undecided candidate, hidden ones included: the scope cannot be "
                + "declared, nor the order closed as no records or cannot identify, while it is above nought. An order that is reduced (isReduced) finds nothing: nobody is left to search for. Without name.read "
                + "every candidate is counted and none shown: the list is a search of the name index. juvenile marks a record "
                + "whose line needs the adviser's instruction under juvenileNote; concernsOthers an incident or case whose "
                + "removal whole needs it under sharedReportNote, or someone else's arrest or citation whose removal needs it "
                + "under otherPersonsRecordNote; carriesOthersMatter an incident or case whose sealing needs it under othersMatterNote. Audited as a view of the order; the records are not named in the trail.");

        orders.MapPost("/{id:guid}/scope", AddScopeLineAsync).Produces<CreatedItemResponse>(StatusCodes.Status201Created)
            .WithSummary("Put a record in the order's scope with what is to happen to it; 201 with the line's id")
            .WithDescription($"Needs court-order.write. recordType is one of {List(CourtOrders.RecordTypes)}; the record must be one "
                + "you can read (deleted or not); another, or one that is not there, is a 422. disposition must be one the order's "
                + $"effect allows on the record ({List(CourtOrders.Dispositions)}; the candidates list each record's). "
                + "personNameId names the person for Obliterate, ReIdentify, and Restrict on an incident or case. note is "
                + "required for Retain (the clause), Exempt (why) and Obliterate (why removal is impracticable): 422 "
                + "court-order.note. instruction, the adviser's instruction, is required on any line that needs it whatever its "
                + "disposition, and a note does not stand for it (a known juvenile's record under a Texas expunction; removing "
                + "whole a report that concerns someone else; sealing one that carries somebody else's criminal matter; removing an arrest, a citation or a name record that is not the "
                + "person's): 422 court-order.instruction says which, and the scope is not declared or confirmed while a line "
                + "lacks one it needs. A FieldContact is put on an order to seal alone, and a "
                + "Case is closed with its incident: under Restrict or Seal, or a Retain that keeps it closed, only while its incident is on the order in the same way, and under Exempt, or a "
                + "Retain that leaves it in ordinary use, not while the order closes its incident (422 court-order.case-alone). For Obliterate on an incident involvementIds says which of the person's entries on the "
                + "report are taken off it: left out, those in an offender's role; given, it holds every one of those and only "
                + "the person's own (422 court-order.involvement). An empty list says that none of their entries goes: an arrest, a citation or "
                + "the crime data alone makes them an offender there, or only a vehicle or an item on it names them, as its driver or owner. On a case the person has to be on it or on its report. An incident or a case (for mistaken identity an arrest too) with "
                + "a victim whose name a pseudonym keeps from you, an arrest that lists somebody whose name is kept from you, or a record linked to such an arrest that you can open is not yours to decide on, whatever the disposition: 422 court-order.pseudonym. Taking out someone the name index does not match to the "
                + "order's subject needs the instruction too. retainClosed says whether a retained record is closed. "
                + $"ReIdentify (a mistaken identity: the record stays and the person is taken off it) needs identityBasis, one of {List(CourtOrders.IdentityBases)} "
                + "(422 court-order.identity), and on an arrest or a citation a person who is on it (422 court-order.person); an instruction for "
                + "someone the index does not match to the subject, and involvementIds on an incident, as for Obliterate. substituteNameId is who takes the "
                + "person's place, left out when nobody knows: a standing name record of another person that this order does not remove (422 "
                + "court-order.substitute; a name record added to the order later holds the scope instead). protectionOrderNamedWrongPerson, on an arrest, says that a protection order that arose from it named the "
                + "wrong person too. Then decide the details learned from the record (GET /court-orders/{id}/scope/{lineId}/rows). A record set aside before is taken "
                + "out of the set-asides. Read the order for its new version.");

        orders.MapPut("/{id:guid}/scope/{lineId:guid}", ChangeScopeLineAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Change what is to happen to a record in the scope; 200 with the order")
            .WithDescription("Needs court-order.write and a line the order shows you (otherwise a 422). "
                + "Replaces the line's disposition, person, note, instruction, retainClosed, involvementIds, identityBasis, substituteNameId and "
                + "protectionOrderNamedWrongPerson, which follow the rules of adding a line. What was decided about the details learned from the record is "
                + "kept while the person, identityBasis and substituteNameId stay the same, and is cleared otherwise.");

        orders.MapGet("/{id:guid}/scope/{lineId:guid}/rows", LineRowsAsync).Produces<CourtOrderLineRowsDto>()
            .WithSummary("The details learned from a record a wrongly named person is taken off, which are on somebody else's name record")
            .WithDescription("Needs court-order.read, and a line the order shows you (otherwise a 404). For a ReIdentify line: "
                + $"every alias, date of birth, number, address and other detail ({List(CourtOrderLineRowKinds.All)}) whose source is the line's "
                + "record and that is on a name record other than the wrongly named person's, one removed since among them. "
                + "What such a detail said before, by the same record, is in its words. PastValue is what the record said of a detail that has another source, or none, since: it "
                + "can be kept or deleted, and not moved. Each has the content in words, its digest, what "
                + "may be decided (allowedDecisions), a suggestion (Delete where it repeats, or repeated before, the person's name, date of birth or a number of theirs; "
                + "it decides nothing) and the decision, null while there is none or since the detail changed. goWithThePerson counts those on the person's own name records, which go with "
                + "the order, as what those records said before does, uncounted; one you decided to keep or move and that a merge has put there since is listed again, for Delete alone. nameRecordNumber and name are null for a deleted "
                + "name record (isNameDeleted) unless you may see deleted names. Those you cannot read (the name record, an address without location.read, a vehicle without "
                + "vehicle.read, what was said before where it came with another record or person you may not see) are counted in hidden. Any other line has none. Audited as a view of the order; the details are not "
                + "named in the trail.");

        orders.MapPost("/{id:guid}/scope/{lineId:guid}/rows", DecideLineRowsAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Decide details learned from the record: whether each is the wrongly named person's; 200 with the order")
            .WithDescription($"Needs court-order.write and a line the order shows you. rows are up to {CourtOrders.MaxLineRowsPerRequest}, each with rowId and digest as "
                + $"they were shown and a decision ({List(CourtOrders.RowDecisions)}): Keep leaves the detail on the name record it is on, Move takes it to "
                + "substituteNameId's, Delete deletes it as the wrongly named person's, all when the order is carried out. One that is not among those you were "
                + "shown, that changed since, or that cannot be moved is a 422 court-order.rows, and nothing is decided. expectedVersion is required, since the line can "
                + "name somebody else by now. It is a change to the scope: a declared or "
                + "confirmed scope is opened again.");

        orders.MapGet("/{id:guid}/scope/{lineId:guid}/name-fields", LineNameFieldsAsync).Produces<CourtOrderNameFieldsDto>()
            .WithSummary("What the names on a record that is to be sealed hold in their own fields, for a custodian of records to clear or keep")
            .WithDescription("Needs restricted.sealed, and court-order.read with a line the order shows you (otherwise a 404). For a Seal line, or a Retain line that keeps its record closed, of an order not carried out yet: each of "
                + $"{List(CourtOrders.NameFields)} that holds something on a name on the line's record, or held something that no report explains, with the name record's "
                + "number, the field's label, its value (null where it is empty now), what it held before (past, the newest first), its "
                + "digest and what was decided (clear: true to empty it when the order is carried out and close what it held before, false to keep both, null while there is no decision or since "
                + "the field changed, now or in the past). Past values that came from the record of somebody you cannot open are counted in pastNotShown, and the decision is about them too. "
                + "Fields on name records you cannot open are counted in hidden. Any other line, and a case, has none. Audited as a view of "
                + "the order, with rows of their own for the record and each name record shown.");

        orders.MapPost("/{id:guid}/scope/{lineId:guid}/name-fields", DecideLineNameFieldsAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Decide what the names on a record that is to be sealed keep; 200 with the order")
            .WithDescription($"Needs court-order.write and restricted.sealed (otherwise a 422 court-order.custodian, or court-order.no-custodian where the agency has no custodian of "
                + $"records), and a line the order shows you. fields are up to {CourtOrders.MaxLineNameFieldsPerRequest}, "
                + $"each with nameId, field ({List(CourtOrders.NameFields)}) and digest as they were shown, and clear. One that is not among those you were shown, or "
                + "that changed since, is a 422 court-order.name-fields, and nothing is decided. expectedVersion is required. It is a change to the scope: a declared "
                + "or confirmed scope is opened again. A scope with such a line is not declared, confirmed or carried out while a field is undecided (422 "
                + "court-order.name-fields). When the order is carried out each cleared field is emptied and what it held is kept on the line; what it "
                + "held before is closed in the name's history, for custodians alone.");

        orders.MapDelete("/{id:guid}/scope/{lineId:guid}", RemoveScopeLineAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a record out of the scope; 200 with the order")
            .WithDescription("Needs court-order.write and, unless the record no longer exists, a line the order shows you (otherwise a 422). "
                + "expectedVersion (query) is the version you read.");

        orders.MapPost("/{id:guid}/set-aside", SetAsideAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the order does not cover these candidates, or that they are handled by hand, with one reason; 200 with the order")
            .WithDescription($"Needs court-order.write. records are up to {CourtOrders.MaxSetAsidesPerRequest} candidates or other "
                + "records (recordType Arrest, Citation, Incident, Case, Warrant, ProtectionOrder or FieldContact, and recordId), each one the "
                + "search proposes for the order now (otherwise a 422 court-order.record) and one you can open (otherwise a 422). "
                + "reason is DifferentPerson, NotCoveredByOrder or Other, the last two with a note; or HandledByHand, for a "
                + "warrant, a protection order or, unless the order seals, a field contact only (otherwise a 422 court-order.set-aside), with a note saying how and by "
                + "whom it is dealt with outside the register. An incident or a case (for mistaken identity an arrest too) with a victim whose name a "
                + "pseudonym keeps from you, an arrest that lists somebody whose name is kept from you, a field contact that keeps something from you, or a record linked to such an arrest that you can open is not yours to decide on: 422 "
                + "court-order.pseudonym, whether or not the search proposes it. A record in the scope is refused until it is taken out. It opens "
                + "a declared or confirmed scope again, as a change to the scope does. Once the order is carried out it decides what the search finds since and leaves the scope as it is: what was set "
                + "aside before stays (422 court-order.set-aside), and a record the order does cover needs a further order, logged from the same paper.");

        orders.MapDelete("/{id:guid}/set-aside/{setAsideId:guid}", RemoveSetAsideAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take a set-aside back, so its record is undecided again; 200 with the order")
            .WithDescription("Needs court-order.write and, unless the record no longer exists, a set-aside the order shows you (otherwise a 422). "
                + "expectedVersion (query) is the version you read.");

        orders.MapPost("/{id:guid}/scope/complete", DeclareScopeCompleteAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Declare the scope complete; 200 with the order")
            .WithDescription("Needs court-order.write. The order is Received, has at least one line (or a warrant or protection "
                + "order set aside as HandledByHand) and one matter, and every "
                + "candidate is in the scope or set aside, those not shown to you included (422 court-order.candidates-undecided), "
                + "and no line lacks the adviser's instruction it needs now (422 court-order.instruction). Of a ReIdentify line the basis is said (422 "
                + "court-order.identity), the person is still on the arrest or the citation (422 court-order.person), the substitute's name record still stands (422 court-order.substitute) and every detail learned from the "
                + "record is decided, those you cannot read included (422 court-order.rows). Of a Retain line that keeps its record closed it is said what lifts the retention and when it is looked at "
                + "again (422 court-order.retained-line; no route says it yet), and no Case is under a line that its incident's makes untrue (422 court-order.case-alone). With no line, every "
                + "set-aside must be one the order shows you (422 court-order.scope.unreadable).");

        orders.MapPost("/{id:guid}/scope/reopen", ReopenScopeAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Open a scope that was declared complete or confirmed; 200 with the order");

        orders.MapPost("/{id:guid}/confirm", ConfirmScopeAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Confirm the scope as read: the second person; 200 with the order")
            .WithDescription("Needs court-order.confirm and court-order.read. scopeVersion (required) is the order's scopeVersion "
                + "as you read it; a scope changed since is a 422 court-order.scope.stale. Refused while the order is on hold, "
                + "for the person who declared it complete unless the agency allows the same user to confirm "
                + "(court-order.second-person), for anyone but a custodian of records where the order's confirmedByCustodian is true "
                + "(court-order.custodian, or court-order.no-custodian while the agency has none), when the scope holds a record that is not shown to you, in it or set aside, or decides a detail you cannot read "
                + "(court-order.scope.unreadable), and while a candidate or a detail entered since is undecided.");

        orders.MapPost("/{id:guid}/hold", HoldAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Put the order on hold: it cannot be confirmed or carried out, and its date keeps counting; 200 with the order")
            .WithDescription($"Needs court-order.write. reason is one of {List(CourtOrders.HoldReasons)}; Other needs a note.");

        orders.MapPost("/{id:guid}/release-hold", ReleaseHoldAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the order's hold; 200 with the order");

        orders.MapPost("/{id:guid}/close", ProposeCloseAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Propose closing the order without an effect; a second person confirms it; 200 with the order")
            .WithDescription($"Needs court-order.write. outcome is one of {List(CourtOrders.ClosingOutcomes)}. NoRecords and "
                + "CannotIdentify need a received order with no line in its scope and every candidate set aside "
                + "(court-order.candidates-undecided), each one the order shows you (court-order.scope.unreadable), none of them "
                + "HandledByHand (court-order.scope); Withdrawn needs a note and nothing carried out, and a petition notice that "
                + "never became an order is withdrawn at once.");

        orders.MapPost("/{id:guid}/close/confirm", ConfirmCloseAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Confirm the proposed close as read: the second person; 200 with the order")
            .WithDescription("Needs court-order.confirm and court-order.read. outcome is the proposed outcome as you read it and "
                + "version the order's version (both required): a proposal made again since is refused. Refused for the "
                + "proposer unless the agency allows it, when the order holds a record that is not shown to you, and while a candidate "
                + "entered since the proposal is undecided. NoRecords and CannotIdentify are confirmed by a custodian of records where the order's "
                + "confirmedByCustodian is true, as a scope is.");

        orders.MapPost("/{id:guid}/close/cancel", CancelCloseAsync).Produces<CourtOrderDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take back a proposed close; 200 with the order");

        return orders;
    }

    // ----- Reads ------------------------------------------------------------------------------------------------------

    private static Task<PagedResult<CourtOrderListItemDto>> ListAsync(
        [AsParameters] CourtOrderListParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetCourtOrdersQuery(
            parameters.Status is { Length: > 0 } statuses ? statuses : null,
            parameters.Page ?? 1,
            parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<IReadOnlyList<CourtOrderKindDto>> KindsAsync(ISender sender, CancellationToken ct) =>
        sender.Send(new GetCourtOrderKindsQuery(), ct);

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCourtOrderQuery(id), ct) is { } found ? TypedResults.Ok(found) : OrderNotFound();

    private static async Task<IResult> CandidatesAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCourtOrderCandidatesQuery(id), ct) is { } found ? TypedResults.Ok(found) : OrderNotFound();

    private static async Task<IResult> ClosesWithAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetCourtOrderClosesWithQuery(id), ct) is { } found ? TypedResults.Ok(found) : OrderNotFound();

    // ----- The order ----------------------------------------------------------------------------------------------------

    private static async Task<IResult> LogAsync(
        LogCourtOrderBody body, ISender sender, LinkGenerator links, HttpContext http, CancellationToken ct)
    {
        var logged = await sender.Send(body.ToCommand(), ct);
        return TypedResults.Created(links.GetPathByName(http, GetRouteName, new { id = logged.Id }), logged);
    }

    private static Task<IResult> UpdateAsync(Guid id, UpdateCourtOrderBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, body.ToCommand(id), sender, ct);

    private static Task<IResult> ReceiptAsync(Guid id, RecordCourtOrderReceiptBody body, ISender sender, CancellationToken ct)
    {
        // The command takes a date, so a missing one is named here rather than refused as a day that has not come.
        if (body.ReceivedOn is not { } receivedOn)
            return Task.FromResult(ApiProblems.Invalid(nameof(RecordCourtOrderReceiptCommand.ReceivedOn), "Give the day the order was received (receivedOn)."));
        return ChangeAsync(id, new RecordCourtOrderReceiptCommand(
            id, body.ExpectedVersion, receivedOn, body.ReceivedFrom ?? string.Empty, body.ReceivedBy ?? string.Empty), sender, ct);
    }

    private static Task<IResult> DueDateAsync(Guid id, SetCourtOrderDueDateBody body, ISender sender, CancellationToken ct)
    {
        if (body.DueOn is not { } dueOn)
            return Task.FromResult(ApiProblems.Invalid(nameof(SetCourtOrderDueDateCommand.DueOn), "Give the date (dueOn)."));
        return ChangeAsync(id, new SetCourtOrderDueDateCommand(id, body.ExpectedVersion, dueOn, body.Note), sender, ct);
    }

    private static async Task<IResult> AddMatterAsync(Guid id, AddCourtOrderMatterBody body, ISender sender, CancellationToken ct)
    {
        var matterId = await sender.Send(new AddCourtOrderMatterCommand(id, body.ExpectedVersion, body.ToInput()), ct);
        return TypedResults.Created((string?)null, new CreatedItemResponse(matterId));
    }

    private static Task<IResult> RemoveMatterAsync(Guid id, Guid matterId, Guid? expectedVersion, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new RemoveCourtOrderMatterCommand(id, expectedVersion, matterId), sender, ct);

    // ----- The scope ----------------------------------------------------------------------------------------------------

    private static async Task<IResult> AddScopeLineAsync(Guid id, AddCourtOrderScopeLineBody body, ISender sender, CancellationToken ct)
    {
        Guid lineId;
        try
        {
            lineId = await sender.Send(new AddCourtOrderScopeLineCommand(
                id, body.ExpectedVersion, body.RecordType ?? string.Empty, body.RecordId ?? Guid.Empty, body.Disposition ?? string.Empty,
                body.PersonNameId, body.Note, body.RetainClosed, body.Instruction, body.InvolvementIds, body.IdentityBasis, body.SubstituteNameId,
                body.ProtectionOrderNamedWrongPerson), ct);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is { } referenced)
        {
            return referenced; // the record or the person the body names
        }
        return TypedResults.Created((string?)null, new CreatedItemResponse(lineId));
    }

    private static Task<IResult> ChangeScopeLineAsync(Guid id, Guid lineId, ChangeCourtOrderScopeLineBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new ChangeCourtOrderScopeLineCommand(
            id, body.ExpectedVersion, lineId, body.Disposition ?? string.Empty, body.PersonNameId, body.Note, body.RetainClosed,
            body.Instruction, body.InvolvementIds, body.IdentityBasis, body.SubstituteNameId, body.ProtectionOrderNamedWrongPerson), sender, ct);

    private static async Task<IResult> LineRowsAsync(Guid id, Guid lineId, ISender sender, CancellationToken ct)
    {
        try
        {
            return await sender.Send(new GetCourtOrderLineRowsQuery(id, lineId), ct) is { } found ? TypedResults.Ok(found) : OrderNotFound();
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is not null)
        {
            return OrderNotFound(); // the line's record is not the caller's to open: the same answer as a line that is not there
        }
    }

    private static Task<IResult> DecideLineRowsAsync(Guid id, Guid lineId, DecideCourtOrderLineRowsBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new DecideCourtOrderLineRowsCommand(
            id, body.ExpectedVersion, lineId,
            (body.Rows ?? []).Select(r => new CourtOrderLineRowInput(r?.RowId ?? Guid.Empty, r?.Digest ?? string.Empty, r?.Decision ?? string.Empty)).ToList()), sender, ct);

    private static async Task<IResult> LineNameFieldsAsync(Guid id, Guid lineId, ISender sender, CancellationToken ct)
    {
        try
        {
            return await sender.Send(new GetCourtOrderNameFieldsQuery(id, lineId), ct) is { } found ? TypedResults.Ok(found) : OrderNotFound();
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is not null)
        {
            return OrderNotFound(); // the line's record is not the caller's to open: the same answer as a line that is not there
        }
    }

    private static Task<IResult> DecideLineNameFieldsAsync(Guid id, Guid lineId, DecideCourtOrderNameFieldsBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new DecideCourtOrderNameFieldsCommand(
            id, body.ExpectedVersion, lineId,
            (body.Fields ?? []).Select(f => new CourtOrderNameFieldInput(f?.NameId ?? Guid.Empty, f?.Field ?? string.Empty, f?.Digest ?? string.Empty, f?.Clear))
                .ToList()), sender, ct);

    private static Task<IResult> RemoveScopeLineAsync(Guid id, Guid lineId, Guid? expectedVersion, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new RemoveCourtOrderScopeLineCommand(id, expectedVersion, lineId), sender, ct);

    private static Task<IResult> SetAsideAsync(Guid id, SetAsideCourtOrderCandidatesBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new SetAsideCourtOrderCandidatesCommand(
            id, body.ExpectedVersion,
            (body.Records ?? []).Select(r => new CourtOrderCandidateRef(r?.RecordType ?? string.Empty, r?.RecordId ?? Guid.Empty)).ToList(),
            body.Reason ?? string.Empty, body.Note), sender, ct);

    private static Task<IResult> RemoveSetAsideAsync(Guid id, Guid setAsideId, Guid? expectedVersion, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new RemoveCourtOrderSetAsideCommand(id, expectedVersion, setAsideId), sender, ct);

    private static Task<IResult> DeclareScopeCompleteAsync(Guid id, CourtOrderVersionBody? body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new DeclareCourtOrderScopeCompleteCommand(id, body?.ExpectedVersion), sender, ct);

    private static Task<IResult> ReopenScopeAsync(Guid id, CourtOrderVersionBody? body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new ReopenCourtOrderScopeCommand(id, body?.ExpectedVersion), sender, ct);

    private static Task<IResult> ConfirmScopeAsync(Guid id, ConfirmCourtOrderScopeBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new ConfirmCourtOrderScopeCommand(id, body.ScopeVersion ?? Guid.Empty), sender, ct);

    // ----- Holds and closing --------------------------------------------------------------------------------------------

    private static Task<IResult> HoldAsync(Guid id, HoldCourtOrderBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new HoldCourtOrderCommand(id, body.ExpectedVersion, body.Reason ?? string.Empty, body.Note), sender, ct);

    private static Task<IResult> ReleaseHoldAsync(Guid id, CourtOrderVersionBody? body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new ReleaseCourtOrderHoldCommand(id, body?.ExpectedVersion), sender, ct);

    private static Task<IResult> ProposeCloseAsync(Guid id, ProposeCourtOrderCloseBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new ProposeCourtOrderCloseCommand(id, body.ExpectedVersion, body.Outcome ?? string.Empty, body.Note), sender, ct);

    private static Task<IResult> ConfirmCloseAsync(Guid id, ConfirmCourtOrderCloseBody body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new ConfirmCourtOrderCloseCommand(id, body.Outcome ?? string.Empty, body.Version ?? Guid.Empty), sender, ct);

    private static Task<IResult> CancelCloseAsync(Guid id, CourtOrderVersionBody? body, ISender sender, CancellationToken ct) =>
        ChangeAsync(id, new CancelCourtOrderCloseCommand(id, body?.ExpectedVersion), sender, ct);

    /// <summary>
    /// A change to an order: 200 with the order read back (its new version and status). The order is found only by holders
    /// of <c>court-order.read</c>, so a change without it is the 404 <see cref="ApiProblems"/> gives "Court order record not
    /// found."; a record the body names, or the record of the line or set-aside the route names, that the caller cannot open
    /// is a 422 (<see cref="ReferencedRecord"/>). The 204 is the API's answer for a read-back that is refused
    /// (<see cref="ApiRecordWrites.ReadBackAsync"/>).
    /// </summary>
    private static async Task<IResult> ChangeAsync(Guid id, IBaseRequest command, ISender sender, CancellationToken ct)
    {
        try
        {
            await sender.Send(command, ct);
        }
        catch (InvalidOperationException ex) when (ReferencedRecord(ex) is { } referenced)
        {
            return referenced;
        }
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetCourtOrderQuery(id), ct)) is { } changed
            ? TypedResults.Ok(changed)
            : TypedResults.NoContent();
    }

    /// <summary>
    /// A record other than the order that is not there or not the caller's to open ("Record not found."): a 422, so a client
    /// does not take the order for gone, and one answer for both, so the register cannot tell anyone that a record exists.
    /// The order's own not found stays the 404.
    /// </summary>
    private static IResult? ReferencedRecord(InvalidOperationException exception) =>
        RequestExceptionClassifier.NotFoundRecordType(exception.Message) == "court order"
            ? null
            : ApiProblems.ForReferencedRecord(exception);

    private static string List(IEnumerable<string> values) => string.Join(", ", values);

    // The handlers' own refusal says "Court order record not found.": the same words here.
    private static IResult OrderNotFound() => ApiProblems.NotFound("court order");
}

/// <summary>The queue's filters and page as query string values. Every one is optional; none carries typed text.</summary>
/// <param name="Status">Any of the statuses; repeat the parameter for more than one. Left out: every open status.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record CourtOrderListParameters(string[]? Status = null, int? Page = null, int? PageSize = null);

/// <summary>A matter as the order lists it, in a body.</summary>
public sealed record CourtOrderMatterBody(
    string? Description, DateOnly? ArrestOrConductOn = null, DateOnly? OffenseOn = null, string? CaseNumber = null,
    string? ArrestingAgency = null, string? StateTrackingNumber = null)
{
    public CourtOrderMatterInput ToInput() =>
        new(Description ?? string.Empty, ArrestOrConductOn, OffenseOn, CaseNumber, ArrestingAgency, StateTrackingNumber);
}

/// <summary>The body of <c>POST /court-orders</c>.</summary>
/// <param name="ReceivedOn">The agency calendar day the order arrived; left out with the two below for a petition notice.</param>
/// <param name="HearingOn">A petition notice's hearing date.</param>
public sealed record LogCourtOrderBody(
    string? KindCode,
    string? SubjectName,
    string? Court = null,
    string? CauseNumber = null,
    string? County = null,
    DateOnly? SignedOn = null,
    DateOnly? FinalOn = null,
    DateOnly? SubjectDateOfBirth = null,
    string? Authority = null,
    bool ReturnOnly = false,
    DateOnly? ReceivedOn = null,
    string? ReceivedFrom = null,
    string? ReceivedBy = null,
    DateOnly? HearingOn = null,
    IReadOnlyList<CourtOrderMatterBody>? Matters = null)
{
    // An order that removes a record kept closed (LogCourtOrderCommand.OfRetainedLineId, roadmap 1.20 PR 7b-4) is logged from that record's line: its route is PR 11's.
    public LogCourtOrderCommand ToCommand() => new(
        KindCode ?? string.Empty, Court, CauseNumber, County, SignedOn, FinalOn, SubjectName ?? string.Empty, SubjectDateOfBirth,
        Authority, ReturnOnly, ReceivedOn, ReceivedFrom, ReceivedBy, HearingOn,
        Matters?.Select(m => (m ?? new CourtOrderMatterBody(null)).ToInput()).ToList());
}

/// <summary>The body of <c>PUT /court-orders/{id}</c>: every detail (a field left out is cleared) and the version read.</summary>
public sealed record UpdateCourtOrderBody(
    string? SubjectName,
    string? Court = null,
    string? CauseNumber = null,
    string? County = null,
    DateOnly? SignedOn = null,
    DateOnly? FinalOn = null,
    DateOnly? SubjectDateOfBirth = null,
    string? Authority = null,
    bool ReturnOnly = false,
    DateOnly? HearingOn = null,
    Guid? ExpectedVersion = null)
{
    public UpdateCourtOrderCommand ToCommand(Guid id) => new(
        id, ExpectedVersion, Court, CauseNumber, County, SignedOn, FinalOn, SubjectName ?? string.Empty, SubjectDateOfBirth,
        Authority, ReturnOnly, HearingOn);
}

/// <summary>The body of <c>POST /court-orders/{id}/receipt</c>. <paramref name="ReceivedOn"/> is required.</summary>
public sealed record RecordCourtOrderReceiptBody(DateOnly? ReceivedOn, string? ReceivedFrom, string? ReceivedBy, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /court-orders/{id}/due-date</c>. <paramref name="DueOn"/> is required.</summary>
public sealed record SetCourtOrderDueDateBody(DateOnly? DueOn, string? Note = null, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /court-orders/{id}/matters</c>: the matter, and the version read.</summary>
public sealed record AddCourtOrderMatterBody(
    string? Description, DateOnly? ArrestOrConductOn = null, DateOnly? OffenseOn = null, string? CaseNumber = null,
    string? ArrestingAgency = null, string? StateTrackingNumber = null, Guid? ExpectedVersion = null)
{
    public CourtOrderMatterInput ToInput() =>
        new(Description ?? string.Empty, ArrestOrConductOn, OffenseOn, CaseNumber, ArrestingAgency, StateTrackingNumber);
}

/// <summary>The body of <c>POST /court-orders/{id}/scope</c>.</summary>
/// <param name="RecordType">Arrest, Citation, Incident, Case or Name.</param>
/// <param name="PersonNameId">The person, for Obliterate, ReIdentify, and Restrict on an incident or case.</param>
/// <param name="Note">For Retain the order's clause, for Exempt why, for Obliterate why removal is impracticable.</param>
/// <param name="RetainClosed">For Retain: true when the retained record is closed to ordinary use.</param>
/// <param name="Instruction">The adviser's instruction, where the line needs one whatever its disposition (the note does not stand for it).</param>
/// <param name="InvolvementIds">For Obliterate and ReIdentify on an incident: which of the person's entries on it are taken off. Left out, those in an offender's role; an empty list, none.</param>
/// <param name="IdentityBasis">For ReIdentify, required: GivenFalsely or ClericalError.</param>
/// <param name="SubstituteNameId">For ReIdentify: the name record of who takes the person's place; left out when nobody knows who it was.</param>
/// <param name="ProtectionOrderNamedWrongPerson">For ReIdentify on an arrest: true when a protection order that arose from it named the wrong person too.</param>
public sealed record AddCourtOrderScopeLineBody(
    string? RecordType, Guid? RecordId, string? Disposition, Guid? PersonNameId = null, string? Note = null, bool? RetainClosed = null,
    Guid? ExpectedVersion = null, string? Instruction = null, IReadOnlyList<Guid>? InvolvementIds = null, string? IdentityBasis = null,
    Guid? SubstituteNameId = null, bool? ProtectionOrderNamedWrongPerson = null);

/// <summary>The body of <c>PUT /court-orders/{id}/scope/{lineId}</c>: the line's decision, replaced whole.</summary>
/// <param name="Instruction">The adviser's instruction, as when adding the line.</param>
/// <param name="InvolvementIds">The person's entries taken off the report, as when adding the line.</param>
/// <param name="IdentityBasis">As when adding the line.</param>
/// <param name="SubstituteNameId">As when adding the line.</param>
/// <param name="ProtectionOrderNamedWrongPerson">As when adding the line.</param>
public sealed record ChangeCourtOrderScopeLineBody(
    string? Disposition, Guid? PersonNameId = null, string? Note = null, bool? RetainClosed = null, Guid? ExpectedVersion = null,
    string? Instruction = null, IReadOnlyList<Guid>? InvolvementIds = null, string? IdentityBasis = null, Guid? SubstituteNameId = null,
    bool? ProtectionOrderNamedWrongPerson = null);

/// <summary>One detail learned from a line's record and what is decided of it, in a body.</summary>
/// <param name="Digest">The digest the detail was shown with.</param>
/// <param name="Decision">Keep, Move or Delete.</param>
public sealed record CourtOrderLineRowBody(Guid? RowId, string? Digest, string? Decision);

/// <summary>The body of <c>POST /court-orders/{id}/scope/{lineId}/rows</c>.</summary>
public sealed record DecideCourtOrderLineRowsBody(IReadOnlyList<CourtOrderLineRowBody?>? Rows, Guid? ExpectedVersion = null);

/// <summary>One field of a name on a record that is to be sealed and what is decided of it, in a body.</summary>
/// <param name="Field">FbiNumber, LocalNumber, FingerprintClassification or ModusOperandi.</param>
/// <param name="Digest">The digest the field was shown with.</param>
/// <param name="Clear">True to empty it when the order is carried out, false to keep it.</param>
public sealed record CourtOrderNameFieldBody(Guid? NameId, string? Field, string? Digest, bool? Clear);

/// <summary>The body of <c>POST /court-orders/{id}/scope/{lineId}/name-fields</c>.</summary>
public sealed record DecideCourtOrderNameFieldsBody(IReadOnlyList<CourtOrderNameFieldBody?>? Fields, Guid? ExpectedVersion = null);

/// <summary>A candidate or one of the person's other records, named in a body.</summary>
/// <param name="RecordType">Arrest, Citation, Incident, Case, Warrant, ProtectionOrder or FieldContact.</param>
public sealed record CourtOrderCandidateBody(string? RecordType, Guid? RecordId);

/// <summary>The body of <c>POST /court-orders/{id}/set-aside</c>.</summary>
/// <param name="Reason">DifferentPerson, NotCoveredByOrder, Other, or HandledByHand (a warrant, a protection order or a field contact only).</param>
public sealed record SetAsideCourtOrderCandidatesBody(
    IReadOnlyList<CourtOrderCandidateBody?>? Records, string? Reason, string? Note = null, Guid? ExpectedVersion = null);

/// <summary>The body of a step that takes nothing but the version read; it may be left out.</summary>
public sealed record CourtOrderVersionBody(Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /court-orders/{id}/confirm</c>: the scope version as read (required).</summary>
public sealed record ConfirmCourtOrderScopeBody(Guid? ScopeVersion);

/// <summary>The body of <c>POST /court-orders/{id}/hold</c>.</summary>
public sealed record HoldCourtOrderBody(string? Reason, string? Note = null, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /court-orders/{id}/close</c>.</summary>
/// <param name="Outcome">NoRecords, CannotIdentify or Withdrawn.</param>
public sealed record ProposeCourtOrderCloseBody(string? Outcome, string? Note = null, Guid? ExpectedVersion = null);

/// <summary>The body of <c>POST /court-orders/{id}/close/confirm</c>: the outcome and the order's version as read (both required).</summary>
public sealed record ConfirmCourtOrderCloseBody(string? Outcome, Guid? Version);

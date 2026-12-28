using System.Text.Json.Serialization;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Incidents.Commands.StartReport;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// A whole new draft report, saved at once or not at all (roadmap 4.13, entry by type): the report's fields as
/// <c>POST /incidents</c> and its follow-up save take them, its place, its people and organizations, its charges and its
/// narrative. Every part passes the permission, the field rules and the duplicate check its own request has.
/// </summary>
/// <param name="StartKey">
/// A UUID the entry page makes when it opens and sends with every try. The report keeps it: the same request sent again answers
/// 200 with the saved report and saves nothing; sent again with anything added or changed it is a 409
/// <c>report.already-started</c> naming the saved report, where the addition is then made. Required.
/// </param>
/// <param name="FromCallId">The call for service the report is started from, one you may see; its number fills a blank <c>cfsNum</c>.</param>
/// <param name="OccurredOn">When it occurred, with its UTC offset (ISO 8601); <c>occurredTo</c> the end of the time it occurred over.</param>
/// <param name="OccurredOnTimeZoneId">The IANA zone the report keeps for its times. Left out, the agency's zone.</param>
/// <param name="Officers">The officers of record, as the incident save takes them. Left out, you are the reporting officer.</param>
/// <param name="ChargeIds">The charges to put on the report (at most 50), each an active charge of the agency.</param>
/// <param name="NotTheSameReportAs">The answer to the report's own duplicate question: the ids of the reports a 409
/// <c>report.possible-duplicates</c> listed under <c>reports</c>, each confirmed as another event.</param>
/// <param name="Property">The property items on the report (at most 50), each one in the property index or a new one, in one role or more.</param>
/// <param name="Vehicles">The vehicles on the report (at most 20), each one in the vehicle index or a new one. A stolen or recovered
/// vehicle is a property item that names the vehicle by <c>vehicleRef</c>; such a vehicle needs no role of its own.</param>
/// <param name="Offenses">The NIBRS offenses, as <c>POST /incidents/{id}/nibrs/offenses</c> takes them, each with its property answer of None or Unknown.</param>
/// <param name="Offenders">The numbered offenders, as <c>POST /incidents/{id}/nibrs/offenders</c> takes them.</param>
/// <param name="UnknownOffender">True where nothing is known of any offender: the single offender 00, never beside <c>offenders</c>.</param>
/// <param name="Victims">The victims, as <c>POST /incidents/{id}/nibrs/victims</c> takes them; a relationship names its offender by <c>ref</c>.</param>
/// <param name="CargoTheft">The report's answer to cargo theft (data element 2A), as <c>PUT /incidents/{id}/nibrs/cargo-theft</c> takes it.</param>
/// <param name="FamilyViolence">The family violence section, as <c>PUT /incidents/{id}/family-violence</c> takes it. Nothing of it is ever filled in.</param>
/// <param name="FilledAnswers">The answers the entry page filled in, for the report's list of them (at most 200). Each is listed only
/// where the answer may be filled in at all and the saved report holds exactly that value; any other is a 422
/// <c>incident.filled-answer.not-fillable</c> or <c>incident.filled-answer.differs</c> and nothing is saved.</param>
public sealed record StartReportRequest(
    Guid? StartKey,
    string? IncidentNum = null,
    string? LocalNum = null,
    string? Description = null,
    string? CfsNum = null,
    DateTimeOffset? ReportedOn = null,
    Guid? EntryTypeId = null,
    Guid? FromCallId = null,
    DateTimeOffset? OccurredOn = null,
    string? OccurredOnTimeZoneId = null,
    DateTimeOffset? OccurredTo = null,
    IReadOnlyList<OfficerOfRecordRequest>? Officers = null,
    IReadOnlyList<Guid>? ChargeIds = null,
    StartReportPlaceRequest? Place = null,
    IReadOnlyList<StartReportPersonRequest?>? People = null,
    StartReportNarrativeRequest? Narrative = null,
    IReadOnlyList<Guid>? NotTheSameReportAs = null,
    IReadOnlyList<StartReportItemRequest?>? Property = null,
    IReadOnlyList<StartReportVehicleRequest?>? Vehicles = null,
    IReadOnlyList<StartReportOffenseRequest?>? Offenses = null,
    IReadOnlyList<StartReportOffenderRequest?>? Offenders = null,
    bool? UnknownOffender = null,
    IReadOnlyList<StartReportVictimRequest?>? Victims = null,
    bool? CargoTheft = null,
    StartReportFamilyViolenceRequest? FamilyViolence = null,
    IReadOnlyList<StartReportFilledAnswerRequest?>? FilledAnswers = null)
{
    public StartReportCommand ToCommand() => new(
        StartKey ?? Guid.Empty,
        new CreateIncidentRequest(IncidentNum, LocalNum, Description, CfsNum).ToDetails(),
        ReportedOn?.UtcDateTime,
        FromCallId,
        EntryTypeId,
        OccurredOn?.UtcDateTime,
        OccurredOnTimeZoneId,
        OccurredTo?.UtcDateTime,
        // An element sent as null stays one, here and in the people, for the validator to refuse on its field.
        Officers?.Select(o => o is null ? null! : new OfficerChoice(o.Role ?? string.Empty, o.UserId, o.Name, o.OtherAgency, o.BadgeNumber)).ToList(),
        ChargeIds,
        Place is null ? null : new StartReportPlace(Place.LocationId, Place.New?.ToCommand()),
        People?.Select(p => p is null
            ? null!
            : new StartReportPerson(
                p.Ref, p.NameId, p.New?.ToCommand(),
                p.Roles?.Select(r => r is null
                    ? null!
                    : new StartReportRole(r.RoleId ?? Guid.Empty, r.StatementTaken, r.EstimatedAgeLow, r.EstimatedAgeHigh, r.DescriptionAtTime)).ToList(),
                p.DifferentFromRefs)).ToList(),
        Narrative is null ? null : new StartReportNarrative(Narrative.Title ?? string.Empty, Narrative.Content ?? string.Empty, Narrative.KindId),
        NotTheSameReportAs,
        Property?.Select(p => p is null
            ? null!
            : new StartReportItem(
                p.Ref, p.PropertyItemId, p.New, p.VehicleRef,
                p.Roles?.Select(r => r is null ? null! : new StartReportItemRole(r.RoleId ?? Guid.Empty, r.InvolvedOn, r.Facts, r.OwnerRef)).ToList(),
                p.DifferentFromRefs)).ToList(),
        Vehicles?.Select(v => v is null
            ? null!
            : new StartReportVehicle(
                v.Ref, v.VehicleId, v.New?.ToCommand(),
                v.Roles?.Select(r => r is null ? null! : new StartReportVehicleRole(r.RoleId ?? Guid.Empty, r.InvolvedOn, r.Facts, r.OwnerRef, r.DriverRef)).ToList(),
                v.DifferentFromRefs)).ToList(),
        Offenses?.Select(o => o is null ? null! : new StartReportOffense(o.Ref, o.OffenseCode ?? string.Empty, o.Details, o.PropertyLoss, o.DrugTypesNotSeized)).ToList(),
        Offenders?.Select(o => o is null ? null! : new StartReportOffender(o.Ref, o.PersonRef, o.Details)).ToList(),
        UnknownOffender ?? false,
        Victims?.Select(v => v is null
            ? null!
            : new StartReportVictim(
                v.Ref, v.PersonRef, v.Details!,
                v.Relationships?.Select(r => r is null ? null! : new StartReportRelationship(r.OffenderRef ?? string.Empty, r.Code ?? string.Empty)).ToList())).ToList(),
        CargoTheft,
        FamilyViolence?.ToSection(),
        FilledAnswers?.Select(a => a is null
            ? null!
            : new StartReportFilledAnswer(
                a.Answer ?? string.Empty, a.Ref, a.Value,
                // A kind that is none of the three is refused by the request's own rules, with its field.
                Enum.TryParse<FilledAnswerKind>(a.Kind, out var kind) && Enum.IsDefined(kind) ? kind : (FilledAnswerKind)(-1),
                a.ChargeId)).ToList());

    /// <summary>The request holds typed text about people; keep it out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportRequest)} {{ StartKey = {StartKey} }}";
}

/// <summary>
/// The report's place: <c>locationId</c> for one in the Master Location Index, or <c>new</c> for a new one as
/// <c>POST /locations</c> takes it, never both. A new place is always checked for strong matches; answer them in
/// <c>new.confirmedDifferentFrom</c>.
/// </summary>
public sealed record StartReportPlaceRequest(Guid? LocationId = null, LocationRequest? New = null);

/// <summary>
/// A person or organization on the report: <c>nameId</c> for one in the Master Name Index, or <c>new</c> for a new one as
/// <c>POST /names</c> takes it (an unidentified person included), never both, with one role or more.
/// </summary>
/// <param name="Ref">A key the page makes up for the entry, unique in the request (at most 64 characters); required with <c>new</c>.
/// Questions, refusals and the answer name the entry by it.</param>
/// <param name="DifferentFromRefs">The <c>ref</c>s of other new entries of this request a 409 listed under <c>sameAsEntries</c>,
/// each confirmed as another person.</param>
public sealed record StartReportPersonRequest(
    string? Ref = null,
    Guid? NameId = null,
    CreateNameRequest? New = null,
    IReadOnlyList<StartReportRoleRequest?>? Roles = null,
    IReadOnlyList<string>? DifferentFromRefs = null);

/// <summary>One role of the person on the report (an item of the agency's involvement roles), with the report's own details of them in it.</summary>
public sealed record StartReportRoleRequest(
    Guid? RoleId,
    bool? StatementTaken = null,
    int? EstimatedAgeLow = null,
    int? EstimatedAgeHigh = null,
    string? DescriptionAtTime = null)
{
    /// <summary>The description is free text about a person; keep it out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportRoleRequest)} {{ RoleId = {RoleId} }}";
}

/// <summary>
/// A property item on the report: <c>propertyItemId</c> for one in the property index, or <c>new</c> for a new one as
/// <c>POST /property</c> takes it, never both, with one role or more.
/// </summary>
/// <param name="Ref">A key the page makes up for the entry, unique among the items (at most 64 characters); required with <c>new</c>.</param>
/// <param name="VehicleRef">With <c>new</c>: the <c>ref</c> of the vehicle of this request the item is (a stolen or recovered vehicle).
/// The item then takes that vehicle's record and is not identifiable, whatever <c>new</c> says of either.</param>
/// <param name="DifferentFromRefs">The <c>ref</c>s of other new items of this request a 409 listed under <c>sameAsEntries</c>,
/// each confirmed as another item.</param>
public sealed record StartReportItemRequest(
    string? Ref = null,
    Guid? PropertyItemId = null,
    CreatePropertyItemCommand? New = null,
    string? VehicleRef = null,
    IReadOnlyList<StartReportItemRoleRequest?>? Roles = null,
    IReadOnlyList<string>? DifferentFromRefs = null);

/// <summary>One role of the item on the report, with what the report says about it, as <c>POST /incidents/{id}/property</c> takes it.</summary>
/// <param name="OwnerRef">The <c>ref</c> of the person of this request who owns it, in place of <c>facts.ownerNameId</c>.</param>
public sealed record StartReportItemRoleRequest(
    Guid? RoleId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? InvolvedOn = null,
    ReportPropertyFactsInput? Facts = null,
    string? OwnerRef = null)
{
    // The remarks and value stay out of logs.
    public override string ToString() => $"{nameof(StartReportItemRoleRequest)} {{ RoleId = {RoleId} }}";
}

/// <summary>
/// A vehicle on the report: <c>vehicleId</c> for one in the vehicle index, or <c>new</c> for a new one as <c>POST /vehicles</c>
/// takes it (its <c>createdFrom</c> fields are left out: it is made for this report), never both. Its roles may be left out where
/// an item of the request names it by <c>vehicleRef</c>.
/// </summary>
/// <param name="Ref">A key the page makes up for the entry, unique among the vehicles; required with <c>new</c>, and for one an item names.</param>
/// <param name="DifferentFromRefs">The <c>ref</c>s of other new vehicles of this request a 409 listed under <c>sameAsEntries</c>,
/// each confirmed as another vehicle.</param>
public sealed record StartReportVehicleRequest(
    string? Ref = null,
    Guid? VehicleId = null,
    CreateVehicleRequest? New = null,
    IReadOnlyList<StartReportVehicleRoleRequest?>? Roles = null,
    IReadOnlyList<string>? DifferentFromRefs = null);

/// <summary>One role of the vehicle on the report, with what the report says about it, as <c>POST /incidents/{id}/vehicles</c> takes it.</summary>
/// <param name="OwnerRef">The <c>ref</c> of the person of this request who owns it, in place of <c>facts.ownerNameId</c>.</param>
/// <param name="DriverRef">The <c>ref</c> of the person of this request who drove it, in place of <c>facts.driverNameId</c>.</param>
public sealed record StartReportVehicleRoleRequest(
    Guid? RoleId,
    [property: JsonConverter(typeof(CalendarDateJsonConverter))] DateTime? InvolvedOn = null,
    ReportVehicleFactsInput? Facts = null,
    string? OwnerRef = null,
    string? DriverRef = null)
{
    // The damage and remarks stay out of logs.
    public override string ToString() => $"{nameof(StartReportVehicleRoleRequest)} {{ RoleId = {RoleId} }}";
}

/// <summary>A NIBRS offense of the report.</summary>
/// <param name="Ref">A key the page makes up for it; required where a filled-in answer names it.</param>
/// <param name="PropertyLoss">1 = None or 8 = Unknown (data element 14), where the offense has no property listed; left out for no answer.</param>
/// <param name="DrugTypesNotSeized">With a property answer of None on a drug offense: the suspected drug types (data element 20).</param>
public sealed record StartReportOffenseRequest(
    string? Ref = null,
    string? OffenseCode = null,
    IncidentOffenseDetails? Details = null,
    string? PropertyLoss = null,
    IReadOnlyList<string>? DrugTypesNotSeized = null);

/// <summary>A numbered offender of the report.</summary>
/// <param name="Ref">A key the page makes up for it; required where a victim's relationship names it.</param>
/// <param name="PersonRef">The <c>ref</c> of the person of this request the offender is, in place of <c>details.nameId</c>.</param>
public sealed record StartReportOffenderRequest(string? Ref = null, string? PersonRef = null, IncidentOffenderDetails? Details = null);

/// <summary>A victim of the report.</summary>
/// <param name="Ref">A key the page makes up for it; required where a filled-in answer names it.</param>
/// <param name="PersonRef">The <c>ref</c> of the person or organization of this request the victim is, in place of <c>details.nameId</c>.</param>
/// <param name="Details">The victim's fields; its <c>relationships</c> are left out, and given beside it.</param>
/// <param name="Relationships">The victim's relationship to each offender of the request (data element 35).</param>
public sealed record StartReportVictimRequest(
    string? Ref = null,
    string? PersonRef = null,
    IncidentVictimDetails? Details = null,
    IReadOnlyList<StartReportRelationshipRequest?>? Relationships = null);

/// <param name="OffenderRef">The <c>ref</c> of an offender of this request: the save gives the offender's number.</param>
/// <param name="Code">The relationship (data element 35).</param>
public sealed record StartReportRelationshipRequest(string? OffenderRef, string? Code);

/// <summary>The report's family violence section, with the fields of <c>PUT /incidents/{id}/family-violence</c>.</summary>
/// <param name="Victims">Each victim of the section: a person of this request, by <c>ref</c>, in one of the roles the request gives them.</param>
public sealed record StartReportFamilyViolenceRequest(
    string? Answer = null,
    bool? ChildrenPresent = null,
    bool? DeadlyWeapon = null,
    string? EarlierViolence = null,
    string? OrderRequestedBy = null,
    bool? FosterHome = null,
    CustodyTimeRequest? FosterHomeReportedAt = null,
    bool? SuspectMilitary = null,
    CustodyTimeRequest? MilitaryNoticeAt = null,
    IReadOnlyList<StartReportFamilyViolenceVictimRequest?>? Victims = null,
    string? EntryTimeZoneId = null)
{
    public StartReportFamilyViolence ToSection() => new(
        new(Answer, ChildrenPresent, DeadlyWeapon, EarlierViolence, OrderRequestedBy, FosterHome, FosterHomeReportedAt?.ToTime(), SuspectMilitary,
            MilitaryNoticeAt?.ToTime()),
        Victims?.Select(v => v is null
            ? null!
            : new StartReportFamilyViolenceVictim(
                v.PersonRef ?? string.Empty, v.RoleId ?? Guid.Empty,
                new(Guid.Empty, v.NoticeGivenAt?.ToTime(), v.NoticeNotGiven, v.BreathingImpeded, v.Injury, v.InjuriesPhotographed, v.Lethality))).ToList(),
        EntryTimeZoneId);

    /// <summary>It says whether the report is family violence; keep it out of logs.</summary>
    public override string ToString() => nameof(StartReportFamilyViolenceRequest);
}

/// <summary>A victim of the section, with the answers of <c>PUT /incidents/{id}/family-violence</c>'s victim.</summary>
public sealed record StartReportFamilyViolenceVictimRequest(
    string? PersonRef,
    Guid? RoleId,
    CustodyTimeRequest? NoticeGivenAt = null,
    string? NoticeNotGiven = null,
    bool? BreathingImpeded = null,
    string? Injury = null,
    bool? InjuriesPhotographed = null,
    string? Lethality = null)
{
    public override string ToString() => nameof(StartReportFamilyViolenceVictimRequest);
}

/// <summary>An answer the entry page filled in.</summary>
/// <param name="Answer">The NIBRS data element's number (7, 9, 11, 13, 14, 24, 25, 33, 35, 36, 8 or 2A), or <c>offense</c> or <c>charge</c>.</param>
/// <param name="Ref">The <c>ref</c> of the offense or victim the answer is on; left out for 2A, 36 and <c>charge</c>.</param>
/// <param name="Value">The value filled in: a code, or several joined with commas, in any order. For <c>charge</c>, left out or the same id as <c>chargeId</c>.</param>
/// <param name="Kind">FromType (it follows from the type), FromEntries (from what was entered) or Usual (one of the two usual answers).</param>
/// <param name="ChargeId">For <c>charge</c>: the charge of <c>chargeIds</c> the type put on.</param>
public sealed record StartReportFilledAnswerRequest(string? Answer, string? Ref = null, string? Value = null, string? Kind = null, Guid? ChargeId = null);

/// <summary>The report's narrative, as <c>POST /incidents/{id}/narratives</c> takes it; never a supplement.</summary>
public sealed record StartReportNarrativeRequest(string? Title, string? Content, Guid? KindId = null)
{
    /// <summary>The narrative is free text; keep it out of logs.</summary>
    public override string ToString() => $"{nameof(StartReportNarrativeRequest)} {{ KindId = {KindId} }}";
}

/// <summary>The report a start request ended on.</summary>
/// <param name="AlreadyStarted">True on a 200: the request had been saved before, and this is that report.</param>
/// <param name="Linked">New people the agency's automatic linking found in the index, by <c>ref</c>: the existing record was used,
/// and <c>detailsNotKept</c> names the typed fields it does not hold (they wait on it as a proposed update).
/// Always empty on a 200, whoever was linked when the report was saved.</param>
/// <param name="Incident">The report; null on a 200 for one that was deleted since, or that you can no longer open.</param>
public sealed record StartReportResponse(
    Guid IncidentId,
    long RecordNumber,
    bool AlreadyStarted,
    IReadOnlyList<StartReportLinked> Linked,
    IncidentDto? Incident);

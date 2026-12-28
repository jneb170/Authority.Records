using Modules.Records.Application.DTOs;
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
    IReadOnlyList<Guid>? NotTheSameReportAs = null)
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
        NotTheSameReportAs);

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

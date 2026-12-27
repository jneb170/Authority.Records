using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

/// <summary>Which suggestions the queue shows.</summary>
public enum SuggestionQueueView
{
    /// <summary>Those a person can answer now, the one waiting longest first.</summary>
    Open = 0,

    Accepted,
    Rejected,
    Undone,

    /// <summary>
    /// Those nobody has to answer any more: dispatch took back what they proposed, or the report was started from the call, deleted
    /// or voided another way.
    /// </summary>
    Settled,
}

/// <summary>
/// One suggestion in the review queue (roadmap 1G.0, D14): which call it is about, by dispatch's own number, type and time, and which
/// fields it proposes, never the caller or the remarks (D11). <paramref name="CanAnswer"/> says whether it still waits for one.
/// </summary>
/// <param name="IncidentId">For a change, the report it is for; for a new report, the report accepting it made.</param>
/// <param name="Revision">Which version of what it proposes this is, to send back with an accept.</param>
/// <param name="Fields">The call's fields it proposes, by the message type's own names.</param>
/// <param name="Overdue">True when it has waited longer than the agency's <c>InterfaceQueueFlagMinutes</c>.</param>
/// <param name="LastRefusal">Why the last accept of what it now proposes was refused, for who looks at it next (D15).</param>
/// <param name="NoDraft">
/// While it waits, why the engine did not answer it itself, where it was to (D17): made no draft, or did not change the report. <see cref="InterfaceNoDraftReason.ReportMayExist"/>
/// only for a reader who can see such a report; anyone else is told no more than that none was made.
/// </param>
/// <param name="AnsweredBy">Who accepted or rejected it. Null on an accepted one that the engine answered itself: nobody accepted it.</param>
/// <param name="DraftedFor">The officer the engine made the draft for; null when a person answered it, and for a change it made to a report.</param>
public sealed record SuggestionListItemDto(
    Guid Id,
    InterfaceSuggestionKind Kind,
    InterfaceSuggestionStatus Status,
    bool CanAnswer,
    int Revision,
    Guid ConnectionId,
    string ConnectionName,
    Guid CallId,
    string CallNumber,
    DateTime CallReceivedUtc,
    string CallType,
    string? CallAddress,
    Guid? IncidentId,
    long? RecordNumber,
    string? IncidentNum,
    IReadOnlyList<string> Fields,
    DateTime MadeUtc,
    DateTime? RefreshedUtc,
    bool Overdue,
    InterfaceSuggestionRefusal? LastRefusal,
    string? LastRefusedBy,
    DateTime? LastRefusedUtc,
    InterfaceSuggestionRejection? Rejection,
    string? AnsweredBy,
    DateTime? AnsweredUtc,
    string? UndoneBy,
    DateTime? UndoneUtc,
    InterfaceNoDraftReason? NoDraft = null,
    string? DraftedFor = null) : IAuditSubjects
{
    /// <summary>
    /// For the audit row of what showed it (roadmap 1.4): the suggestion, the call, whose number, type, time and address are shown,
    /// and the report it names. The suggestion's own id leads nowhere once it is gone with its call.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        yield return AuditSubject.ById(AuditSubjects.InterfaceSuggestion, Id);
        yield return AuditSubject.ById(AuditSubjects.CallForService, CallId);
        if (IncidentId is { } incidentId)
            yield return new AuditSubject(AuditSubjects.Incident, incidentId, RecordNumber);
    }
}

/// <summary>
/// One page of the review queue. <paramref name="Withheld"/> is how many of the agency's suggestions wait that the reader may not see
/// (D14), whatever the page's filters; it says nothing else of them.
/// </summary>
public sealed record SuggestionPageDto(IReadOnlyList<SuggestionListItemDto> Items, int TotalCount, int PageNumber, int PageSize, int Withheld) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.SelectMany(i => i.GetAuditSubjects());
}

/// <summary>How many suggestions wait: those the reader can answer, how many of them are overdue, and those they may not see.</summary>
public sealed record SuggestionCountsDto(int Open, int Overdue, int Withheld);

/// <summary>A value a suggestion proposes, in the call's own field; a time as <c>yyyy-MM-ddTHH:mm:ssZ</c>.</summary>
/// <param name="Earlier">For a change, what dispatch said when the report took it.</param>
public sealed record SuggestedValueDto(string Field, string? Value, string? Earlier);

/// <summary>The report a change is for, as it stands. <paramref name="Version"/> goes back with the accept.</summary>
public sealed record SuggestedReportDto(
    Guid IncidentId, long RecordNumber, string IncidentNum, string Status, string ReviewStatus, Guid Version, string CallNumber, DateTime? ReportedOnUtc,
    Guid? LocationId, string? Address);

/// <summary>A place of the location index that may be where the call was.</summary>
public sealed record SuggestedPlaceDto(Guid LocationId, long RecordNumber, string Address, string? CommonPlaceName);

/// <summary>
/// One suggestion as its reviewer opens it: what it proposes, the report a change is for, and what of the agency's own records may be
/// the same thing, found now, by the screens' own searches, as the reader (D14). No match is kept.
/// </summary>
/// <param name="PossibleReports">Reports with the call's number, as the new-report screen warns of them. Empty for who may not read reports.</param>
/// <param name="PossiblePlaces">Places at the call's address, as the place picker finds them. Empty for who may not read places.</param>
public sealed record SuggestionDto(
    SuggestionListItemDto Suggestion,
    IReadOnlyList<SuggestedValueDto> Values,
    SuggestedReportDto? Report,
    IReadOnlyList<InterfaceSuggestionRejection> RejectionReasons,
    IReadOnlyList<PossibleDuplicateIncidentDto> PossibleReports,
    IReadOnlyList<SuggestedPlaceDto> PossiblePlaces) : IAuditSubjects
{
    /// <summary>
    /// Every record shown: the suggestion's own, and the reports and places found. A search sent from inside a request leaves no row
    /// of its own (D4), so this one names what they found.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        foreach (var subject in Suggestion.GetAuditSubjects())
            yield return subject;
        foreach (var match in PossibleReports)
            yield return match.GetAuditSubject();
        foreach (var place in PossiblePlaces)
            yield return new AuditSubject(AuditSubjects.Location, place.LocationId, place.RecordNumber);
    }
}

/// <summary>What accepting a suggestion made or changed. <paramref name="RecordNumber"/> is null for who may not read the report.</summary>
public sealed record AcceptedSuggestionDto(Guid SuggestionId, InterfaceSuggestionKind Kind, Guid IncidentId, long? RecordNumber) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [new AuditSubject(AuditSubjects.Incident, IncidentId, RecordNumber)];
}

/// <summary>
/// The reviewer's own values for a report (D15, "edit then accept"), each null for the one suggested. Nothing of them is kept on the
/// suggestion: they go into the report with the accept, or nowhere.
/// </summary>
/// <param name="CallNumber">The report's call number.</param>
/// <param name="ReportedOn">When it was reported, a UTC instant.</param>
/// <param name="LocationId">The place of the location index for the call's address. A place is never chosen for the reviewer.</param>
/// <param name="KeepPlace">For a change of the address: the report's place stands.</param>
public sealed record SuggestedReportValues(string? CallNumber = null, DateTime? ReportedOn = null, Guid? LocationId = null, bool KeepPlace = false);

/// <summary>Where a report, or a change to one, came from (D15): the connection and the message, beside who accepted it.</summary>
/// <param name="MadeReport">True when the report was made from it; false for a change.</param>
/// <param name="Fields">What a change wrote.</param>
/// <param name="AcceptedBy">Who accepted it; null when nobody did, and the engine made the draft or the change (D17).</param>
/// <param name="AcceptedUtc">When it was accepted, or the draft was made.</param>
/// <param name="DraftedFor">The officer the engine made the draft for; null for what a person accepted, and for a change.</param>
public sealed record RecordSourceDto(
    Guid Id, bool MadeReport, IReadOnlyList<InterfaceReportField> Fields, Guid ConnectionId, string ConnectionName, Guid MessageId, Guid SuggestionId,
    string? AcceptedBy, DateTime AcceptedUtc, string? UndoneBy, DateTime? UndoneUtc, string? DraftedFor = null);

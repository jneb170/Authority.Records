using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Names.Commands.CreateName;

namespace Modules.Records.Application.Incidents.Commands.StartReport;

/// <summary>
/// Stops the save of a whole new report while a duplicate question is not answered (roadmap 4.13, entry by type, E21): every
/// question of the request at once, each in the shape its own check answers with, by the page's keys. Nothing was saved and no
/// number was taken. The message names no person, place or report.
/// </summary>
public sealed class ReportPossibleDuplicatesException(
    IReadOnlyList<LocationMatchDto>? place,
    IReadOnlyList<ReportPersonQuestion> people,
    IReadOnlyList<PossibleDuplicateIncidentDto> reports,
    IReadOnlyList<ReportItemQuestion>? property = null,
    IReadOnlyList<ReportVehicleQuestion>? vehicles = null)
    : Exception("Some of this report may already be on file. Answer each question, then save again."), IAuditSubjects
{
    /// <summary>A question per new property item that has one, in the request's order.</summary>
    public IReadOnlyList<ReportItemQuestion> Property { get; } = property ?? [];

    /// <summary>A question per new vehicle that has one, in the request's order: its possible duplicates, and its VIN's warnings.</summary>
    public IReadOnlyList<ReportVehicleQuestion> Vehicles { get; } = vehicles ?? [];

    /// <summary>The problem code of the HTTP answer.</summary>
    public const string Code = "report.possible-duplicates";

    /// <summary>The strong matches of the new place, as its own check lists them; null when the place asks nothing.</summary>
    public IReadOnlyList<LocationMatchDto>? Place { get; } = place;

    /// <summary>A question per new person or organization that has one, in the request's order.</summary>
    public IReadOnlyList<ReportPersonQuestion> People { get; } = people;

    /// <summary>The reports that may be of the same call, when one of them is not answered yet.</summary>
    public IReadOnlyList<PossibleDuplicateIncidentDto> Reports { get; } = reports;

    /// <summary>Every record the questions showed the caller, for the refused request's audit row, as the single checks name theirs.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        (Place ?? []).Select(m => m.GetAuditSubject())
            .Concat(People.SelectMany(p => p.Matches).Select(m => m.Candidate.GetAuditSubject()))
            .Concat(Reports.Select(r => r.GetAuditSubject()))
            .Concat(Property.SelectMany(p => p.Matches).Select(m => m.GetAuditSubject()))
            .Concat(Vehicles.SelectMany(v => v.Matches).Select(m => m.GetAuditSubject()));
}

/// <summary>The question about one new property item of the request, in the shape its own create's check answers with.</summary>
/// <param name="Matches">The index's strong candidates; answer them in <c>new.reviewedMatchItemIds</c>, or use one.</param>
/// <param name="ReasonRequired">Creating anyway needs <c>new.notDuplicateReason</c>.</param>
/// <param name="ReasonMissing">Every candidate was reviewed, and the reason was not given.</param>
/// <param name="SameAsEntries">Other new items of this request that may be the same item; answer them in <c>differentFromRefs</c>.</param>
public sealed record ReportItemQuestion(
    string? Ref,
    int Index,
    IReadOnlyList<PropertyMatchCandidateDto> Matches,
    bool ReasonRequired,
    bool ReasonMissing,
    IReadOnlyList<ReportSameEntry> SameAsEntries);

/// <summary>The question about one new vehicle of the request, in the shape its own create's check answers with.</summary>
/// <param name="Matches">The candidates to review (<c>new.reviewedMatchVehicleIds</c>); when <paramref name="Blocked"/>, the vehicles that have the VIN.</param>
/// <param name="VinIndexed">Another vehicle has the same conforming VIN.</param>
/// <param name="Blocked">The agency refuses a second vehicle with this VIN: use the one that exists.</param>
/// <param name="VinWarnings">The VIN's warnings, as codes, never the VIN: keep it as entered with <c>new.vinOverrideReason</c>.</param>
/// <param name="SameAsEntries">Other new vehicles of this request that may be the same vehicle; answer them in <c>differentFromRefs</c>.</param>
public sealed record ReportVehicleQuestion(
    string? Ref,
    int Index,
    IReadOnlyList<VehicleMatchCandidateDto> Matches,
    bool ReasonRequired,
    bool ReasonMissing,
    bool VinIndexed,
    bool Blocked,
    IReadOnlyList<string> VinWarnings,
    IReadOnlyList<ReportSameEntry> SameAsEntries);

/// <summary>The question about one new person or organization of the request.</summary>
/// <param name="Ref">The page's key of the entry.</param>
/// <param name="Index">Its place in the request's people.</param>
/// <param name="Matches">The index's candidates, as the name create's own check lists them (<c>action</c>: 1 confirm, 2 confirm with a reason, 3 blocked).</param>
/// <param name="Blocked">A candidate has to be used: no answer creates past it.</param>
/// <param name="ReasonRequired">Creating anyway needs a reason.</param>
/// <param name="ReasonMissing">Every candidate was confirmed, and the reason was not given.</param>
/// <param name="SameAsEntries">Other new entries of this request that may be the same person.</param>
public sealed record ReportPersonQuestion(
    string? Ref,
    int Index,
    IReadOnlyList<NameCreateMatch> Matches,
    bool Blocked,
    bool ReasonRequired,
    bool ReasonMissing,
    IReadOnlyList<ReportSameEntry> SameAsEntries);

/// <summary>Another new entry of the same request that may be the same person, item or vehicle, by the page's key, with the evidence as codes.</summary>
/// <param name="Action">1 confirm they are different, 2 confirm with a reason, 3 they have to be one entry.</param>
public sealed record ReportSameEntry(string? Ref, int Index, NameCreateMatchAction Action, IReadOnlyList<string> Evidence);

/// <summary>
/// The request's start key belongs to a report this user already saved from a request that differed (E22): something was added
/// or changed after a try that had in fact saved. Nothing is saved; the answer names the saved report, so the page opens it and
/// lists what it does not hold yet. An addition is never dropped in silence.
/// </summary>
public sealed class ReportAlreadyStartedException(Guid incidentId, long recordNumber)
    : Exception($"This report was already saved as draft No. {recordNumber}, before your last changes. Open it and add them there."), IAuditSubjects
{
    /// <summary>The problem code of the HTTP answer.</summary>
    public const string Code = "report.already-started";

    public Guid IncidentId { get; } = incidentId;

    public long RecordNumber { get; } = recordNumber;

    /// <summary>The saved report, the user's own, for the refused request's audit row.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [new AuditSubject(AuditSubjects.Incident, IncidentId, RecordNumber)];
}

/// <summary>The part of the entry page a refusal came from, carried on the exception so the answer can name it.</summary>
public static class StartReportParts
{
    /// <summary>The key of <see cref="Exception.Data"/> that holds the part.</summary>
    public const string DataKey = "report.part";

    public const string Report = "report";
    public const string Place = "place";
    public const string Charges = "charges";
    public const string Narrative = "narrative";

    public const string FamilyViolence = "familyViolence";

    /// <summary>The unknown offender (00), which is no entry of the list.</summary>
    public const string Offenders = "offenders";

    /// <summary>A person or organization, by its place in the request.</summary>
    public static string Person(int index) => $"people[{index}]";

    public static string Item(int index) => $"property[{index}]";
    public static string Vehicle(int index) => $"vehicles[{index}]";
    public static string Offense(int index) => $"offenses[{index}]";
    public static string Offender(int index) => $"offenders[{index}]";
    public static string Victim(int index) => $"victims[{index}]";
    public static string FilledAnswer(int index) => $"filledAnswers[{index}]";

    /// <summary>The part a refusal came from, or null for one that names none.</summary>
    public static string? Of(Exception exception) => exception.Data[DataKey] as string;
}

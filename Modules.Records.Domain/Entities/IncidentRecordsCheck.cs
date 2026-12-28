using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One step of Records' own check of an approved incident report (post-MVP item 14, <c>Documents/specs/records-review.md</c>):
/// Records checked it, Records sent it back to the officer with a note, or the officer answered. A row beside the report,
/// never a state of it: adding one moves nothing on the incident (its review state, lock, version, amendments and
/// contributors stay), and a row is never changed or removed, except by sealing and expunction (1.20), which must reach
/// <see cref="Note"/>.
/// </summary>
public sealed class IncidentRecordsCheck : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>
    /// Its place among the report's steps, 1 for the first: the order they were taken in, and what lets only one follow
    /// another (the number is unique on a report). Of two people who take a step at the same moment, the second is refused.
    /// </summary>
    public int StepNumber { get; private set; }

    /// <summary>One of <see cref="RecordsCheckOutcomes"/>.</summary>
    public string Outcome { get; private set; } = string.Empty;

    /// <summary>One of <see cref="RecordsCheckAnswers"/> on an <see cref="RecordsCheckOutcomes.Answered"/> row; null on the others.</summary>
    public string? Answer { get; private set; }

    public Guid ByUserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    /// <summary>What Records asks the officer to correct, or the officer's few words back. Typed text.</summary>
    public string? Note { get; private set; }

    /// <summary>
    /// How far the report's changes went when the person looked: the time of its latest change then (its approval, a
    /// supplement, a change saved in an amendment). A change later than this is new since the row, and brings the report
    /// back to Records.
    /// </summary>
    public DateTime BasisUtc { get; private set; }

    private IncidentRecordsCheck() { } // EF

    private IncidentRecordsCheck(
        Incident incident, IncidentRecordsCheck? previous, string outcome, string? answer, Guid byUserId, DateTime nowUtc,
        string? note, DateTime basisUtc)
    {
        Id             = Guid.NewGuid();
        JurisdictionId = incident.JurisdictionId;
        AgencyId       = incident.AgencyId;
        IncidentId     = incident.Id;
        StepNumber     = (previous?.StepNumber ?? 0) + 1;
        Outcome        = outcome;
        Answer         = answer;
        ByUserId       = byUserId;
        AtUtc          = nowUtc;
        Note           = note;
        BasisUtc       = basisUtc;
    }

    /// <summary>
    /// Records checked the report as it stood at <paramref name="basisUtc"/>. No note. <paramref name="previous"/> is the
    /// report's latest step, null for none, as for every step.
    /// </summary>
    public static IncidentRecordsCheck Checked(Incident incident, IncidentRecordsCheck? previous, Guid byUserId, DateTime nowUtc, DateTime basisUtc) =>
        new(incident, previous, RecordsCheckOutcomes.Checked, null, byUserId, nowUtc, null, basisUtc);

    /// <summary>Records sent the report back to its officer, saying what to correct.</summary>
    public static IncidentRecordsCheck SentBack(
        Incident incident, IncidentRecordsCheck? previous, Guid byUserId, DateTime nowUtc, DateTime basisUtc, string? note)
    {
        var text = note?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("records-review.note-required", "Say what the officer must correct.");
        EnsureFits(text);
        return new(incident, previous, RecordsCheckOutcomes.SentBack, null, byUserId, nowUtc, text, basisUtc);
    }

    /// <summary>The officer answered a report sent back: <paramref name="answer"/> is one of <see cref="RecordsCheckAnswers"/>, with a few words.</summary>
    public static IncidentRecordsCheck Answered(
        Incident incident, IncidentRecordsCheck? previous, Guid byUserId, DateTime nowUtc, DateTime basisUtc, string? answer, string? note)
    {
        if (answer is null || !RecordsCheckAnswers.All.Contains(answer))
            Refuse("records-review.answer", "Answer \"Nothing to change\" or \"Fixed\".");
        var text = note?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("records-review.note-required", "Add a few words for Records.");
        EnsureFits(text);
        return new(incident, previous, RecordsCheckOutcomes.Answered, answer, byUserId, nowUtc, text, basisUtc);
    }

    private static void EnsureFits(string text)
    {
        if (text.Length > RecordsCheckOutcomes.MaxNoteLength)
            Refuse("records-review.note-too-long", $"The note can't be longer than {RecordsCheckOutcomes.MaxNoteLength} characters.");
    }

    private static void Refuse(string code, string message) => throw new DomainException(code, message);
}

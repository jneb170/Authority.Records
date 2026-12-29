using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

// What dispatch corrects on a report by itself (roadmap 1G.0, D17; the owner's ruling of 26 December 2026 in
// Documents/rulings/1G.0.md): the call number and when it was reported, both taken from the call the report is linked to,
// on a connection whose agency chose that. Every other change to a report is a person's.
public sealed partial class Incident
{
    public const string ApprovedForDispatchCode = "incident.dispatch.approved";
    public const string FinishedForDispatchCode = "incident.dispatch.finished";

    /// <summary>
    /// Whether dispatch's correction may be written on the report now without a person: on a draft or an open report that was never
    /// approved, does not wait for its review, and that nobody is editing. A lock past its timeout counts as free, as it does for the next
    /// person to edit the report.
    /// </summary>
    public void EnsureDispatchMayCorrect(TimeSpan lockTimeout)
    {
        if (IsDeleted || Status is not (RecordStatus.Draft or RecordStatus.Open))
            Refuse(FinishedForDispatchCode, "This report is finished, so dispatch's correction waits for a person.");
        EnsureNotAwaitingReview("corrected from dispatch");
        // Approved once is enough, whatever became of it since: what a supervisor signed off is changed by a person who can answer for it.
        if (ApprovedAtUtc is not null || ReviewStatus is ReviewStatuses.Approved)
            Refuse(ApprovedForDispatchCode, "This report was approved, so dispatch's correction waits for a person.");
        EnsureNotLockedByAnother(Guid.Empty, lockTimeout, $"Incident {RecordNumber}");
    }

    /// <summary>
    /// Whether the report would take this correction as it stands, asked without writing any of it: <see cref="EnsureDispatchMayCorrect"/>,
    /// and the rules its own page keeps, the number's length and the order of the times. What acts by itself asks this before it counts
    /// its limits, and a trial, which writes nothing, asks it in place of the act, so both decide by what the act asks.
    /// </summary>
    public void EnsureDispatchCorrectionFits(string callNumber, DateTime? reportedOnUtc, TimeSpan lockTimeout)
    {
        EnsureDispatchMayCorrect(lockTimeout);
        (Details with { CFSNum = callNumber }).Validate();
        EnsureTimesInOrder(OccurredOn, OccurredToUtc, AsUtc(reportedOnUtc));
    }

    /// <summary>
    /// Writes dispatch's correction: <paramref name="callNumber"/> and <paramref name="reportedOnUtc"/>, each as it is to stand. Nobody made it,
    /// so the change names no user. The report's other fields stay as they are, and everything is asked before the first is written
    /// (<see cref="EnsureDispatchCorrectionFits"/>).
    /// </summary>
    public void CorrectFromDispatch(string callNumber, DateTime? reportedOnUtc, TimeZoneInfo agencyTimeZone, TimeSpan lockTimeout)
    {
        EnsureDispatchCorrectionFits(callNumber, reportedOnUtc, lockTimeout);

        CFSNum = callNumber;
        ReportedOnUtc = AsUtc(reportedOnUtc);
        RecordTimeOffsets(agencyTimeZone, occurredOnEntered: false);

        AddDomainEvent(new IncidentDetailsUpdatedDomainEvent(
            Id, Details, OccurredOn, LocationId, ModifiedBy: null, OccurredOnOffsetMinutes, TimeZoneId, CarriesRecordTime: true,
            OccurredToUtc, OccurredToOffsetMinutes, ReportedOnUtc, ReportedOnOffsetMinutes));
    }
}

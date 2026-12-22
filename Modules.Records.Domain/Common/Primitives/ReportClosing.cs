using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Common.Primitives;

/// <summary>
/// The time a report was last closed, kept by the reports evidence can come from (incidents, arrests and citations; roadmap 1.11, PR 4b).
/// Null on a report closed before the time was kept, whose evidence no count of days releases: nobody knows how long ago that was. Only a
/// closed incident can be reopened, and so closed again with the time; an arrest, a citation or an archived report never can.
/// </summary>
public static class ReportClosing
{
    /// <summary>The time to keep once a report is at <paramref name="status"/>: now for a close, none once it is reopened, and the last close's when it is archived.</summary>
    public static DateTime? TimeAfter(DateTime? closedAtUtc, RecordStatus status, IClock clock) => status switch
    {
        RecordStatus.Closed => clock.UtcNow,
        RecordStatus.Archived => closedAtUtc, // archiving is no second close
        _ => null,
    };
}

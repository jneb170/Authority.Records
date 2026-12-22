using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Factories;

/// <summary>
/// Captures all data required when constructing a new Incident.
/// Add new fields to <see cref="IncidentDetails"/> — this class never changes.
/// </summary>
public sealed class CreateIncidentRequest
{
    public required Guid            JurisdictionId { get; init; }
    public required Guid            AgencyId       { get; init; }
    public required IncidentDetails Details        { get; init; }

    /// <summary>
    /// The agency's zone at save time, which the incident keeps as its own (#134, #196 question 2). Optional: an
    /// incident created without it gets its zone from its first details save or the startup backfill.
    /// </summary>
    public TimeZoneInfo? TimeZone { get; init; }

    /// <summary>
    /// When the incident was reported (post-MVP item 2), in UTC: the time its writer gave, else the minute the report was
    /// started, which the creating handler works out. Null leaves it empty (a test that does not need it).
    /// </summary>
    public DateTime? ReportedOnUtc { get; init; }

    /// <summary>The report's place in the location index, when its writer chose one at once (an accepted suggestion, roadmap 1G.0, D15).</summary>
    public Guid? LocationId { get; init; }
}

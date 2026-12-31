namespace Modules.Records.Domain.DomainEvents;

/// <summary>Which NIBRS segment of an incident changed.</summary>
public static class IncidentNibrsSegments
{
    public const string Offense = "Offense";
    public const string Victim = "Victim";
    public const string Offender = "Offender";

    /// <summary>
    /// The Property Segments' own choices on the incident (roadmap 1.10N): the drug types reported first (D7). The property
    /// itself changes through the report's property entries, and the offenses' answers through the Offense segment.
    /// </summary>
    public const string Property = "Property";

    /// <summary>The Administrative Segment's own fields, such as DE 2A Cargo Theft.</summary>
    public const string Administrative = "Administrative";

    /// <summary>Texas DPS Segment 8's family violence indicator (T2), roadmap 1.2.</summary>
    public const string TexasFamilyViolence = "TexasFamilyViolence";

    /// <summary>A Texas DPS Segment 9 (sexual assault) line, roadmap 1.2.</summary>
    public const string TexasSexualAssault = "TexasSexualAssault";

    /// <summary>Texas DPS Segment 8's drug seizure data: fields and gardens, clandestine labs, precursor chemicals (roadmap 1.10N, D17).</summary>
    public const string TexasDrugSeizure = "TexasDrugSeizure";
}

/// <summary>How a NIBRS segment of an incident changed.</summary>
public static class IncidentNibrsChanges
{
    public const string Added = "Added";
    public const string Updated = "Updated";
    public const string Removed = "Removed";
}

/// <summary>
/// An offense, victim or offender on an incident was added, changed or removed. Carries the
/// segment, the item and its label ("13A", "Victim 001", "Offender 02") but no descriptors, so the
/// outbox holds no personal data; the audit entry has them among its old and new values (roadmap 1.4). A later NIBRS export reads these to mark an
/// accepted incident for resubmission.
/// </summary>
public sealed record IncidentNibrsSegmentChangedDomainEvent(
    Guid IncidentId,
    string Segment,
    Guid ItemId,
    string Change,
    string Label,
    Guid UserId)
    : DomainEvent;

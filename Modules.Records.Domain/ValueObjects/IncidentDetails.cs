using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.ValueObjects;

/// <summary>
/// Encapsulates all freely-editable data fields on an Incident.
/// To add a new field: add one property here (+ to <see cref="Validate"/> if constrained).
/// All commands, events, DTOs, and handlers thread this object through unchanged.
/// </summary>
public sealed record IncidentDetails
{
    /// <summary>
    /// Hard upper bound on the free-text Description. The DB column is unbounded
    /// (text on PostgreSQL and SQLite), so this is the only thing stopping a single edit from
    /// stuffing the narrative with megabytes. Generous enough for any real narrative;
    /// the create form applies a tighter limit of its own.
    /// </summary>
    public const int MaxDescriptionLength = 50_000;

    /// <summary>Upper bound on the CFS and local numbers: their columns hold 30 characters, as the pages' inputs allow.</summary>
    public const int MaxNumberLength = 30;

    /// <summary>
    /// Upper bound on the incident number: its column (indexed, so bounded). The agency's numbering format may produce
    /// a number longer than the CFS and local numbers' 30, so this is the column's width, not the page's input.
    /// </summary>
    public const int MaxIncidentNumLength = 450;

    public required string IncidentNum { get; init; }
    public required string LocalNum { get; init; }
    public          string Description { get; init; } = string.Empty;
    public          string CFSNum      { get; init; } = string.Empty;

    // C# records give structural equality for free — no GetEqualityComponents() needed.

    /// <summary>Validates business rules. Called by the entity before applying.</summary>
    public IncidentDetails Validate()
    {
        if (string.IsNullOrWhiteSpace(IncidentNum))
            throw new DomainException("incident.incidentnum.empty", "IncidentNum is required.");

        if (CFSNum.Length > MaxNumberLength)
            throw new DomainException("incident.cfsnum.length", $"CFSNum must not exceed {MaxNumberLength} characters.");

        if (Description.Length > MaxDescriptionLength)
            throw new DomainException(
                "incident.description.length",
                $"Description must not exceed {MaxDescriptionLength:N0} characters.");

        return this;
    }
}

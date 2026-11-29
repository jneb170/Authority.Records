using Modules.Records.Application.Abstractions.Audit;
namespace Modules.Records.Application.DTOs;

public sealed record LocationDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
    string? StreetNumber,
    Guid? PreDirectionId,
    string StreetAddress,
    Guid? StreetTypeId,
    Guid? PostDirectionId,
    string City,
    Guid? StateId,
    Guid? CountryId,
    string? Zip,
    string? AptSuite,
    string? Coordinates,
    string? CommonPlaceName,
    string? Comments,
    string? Address,
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc) : IAuditSubject
{
    /// <summary>The location, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Location, Id, RecordNumber);

    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is a version at which the record and this answer's content agreed: the read model's
    /// row carries the version it was copied with, and <c>RecordVersionBehavior</c> keeps it where it is still the
    /// record's, and gives one that matches nothing where a projection has left the row behind (so a save made from
    /// the older content is refused).
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// "4521 N Maple Ave": number, directions, street name and street type, with the picklist ids resolved
    /// (issue #135). Filled in by the location queries; format with
    /// <see cref="Locations.LocationAddressFormatter"/> rather than reading it directly.
    /// </summary>
    public string? StreetLine { get; init; }
}

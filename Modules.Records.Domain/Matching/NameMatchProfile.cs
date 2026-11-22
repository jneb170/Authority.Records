using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Matching;

/// <summary>
/// The values a name is matched on: the name being entered (the probe) or an existing
/// index entry (a candidate). A class rather than a record so that its default
/// <see cref="object.ToString"/> never prints the SSN into a log or exception message.
/// </summary>
public sealed class NameMatchProfile
{
    /// <summary>See <see cref="NameTypes"/>. Persons are never matched to businesses.</summary>
    public required string NameType { get; init; }
    public required string LastOrBusinessName { get; init; }
    public string? FirstName { get; init; }
    public DateTime? DateOfBirth { get; init; }
    public Guid? SexId { get; init; }
    public string? DriversLicenseNumber { get; init; }
    public Guid? DriversLicenseStateId { get; init; }
    public string? FbiNumber { get; init; }
    public string? SocialSecurityNumber { get; init; }
    public IReadOnlyCollection<string?> Phones { get; init; } = [];

    /// <summary>Master Location Index ids of the name's addresses.</summary>
    public IReadOnlyCollection<Guid> LocationIds { get; init; } = [];

    public override string ToString() => $"{nameof(NameMatchProfile)} ({NameType})";
}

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

    /// <summary>Master Location Index ids of the name's addresses: its primary and secondary location.</summary>
    public IReadOnlyCollection<Guid> LocationIds { get; init; } = [];

    /// <summary>
    /// An organization's current premises beyond <see cref="LocationIds"/> (roadmap 1.13, D7): the locations of its address
    /// rows of the premises type that have not ended. Its premises are these and <see cref="LocationIds"/>.
    /// </summary>
    public IReadOnlyCollection<Guid> PremisesLocationIds { get; init; } = [];

    /// <summary>An organization's identifiers of the four organization types (D8), by type code.</summary>
    public IReadOnlyCollection<NameMatchOrganizationIdentifier> OrganizationIdentifiers { get; init; } = [];

    /// <summary>
    /// The name stands for a person who has not been identified ("John Doe"). Its name is a
    /// placeholder, so it is matched on identifiers only and never on name or date of birth.
    /// </summary>
    public bool IsUnidentified { get; init; }

    /// <summary>Aliases and prior names (trade names for a business), matched with the same weight as the name itself.</summary>
    public IReadOnlyCollection<NameMatchAlias> Aliases { get; init; } = [];

    /// <summary>Other dates of birth the person has given, matched like the primary one.</summary>
    public IReadOnlyCollection<DateTime> AdditionalDatesOfBirth { get; init; } = [];

    /// <summary>State identification numbers (SID), fingerprint-backed like the FBI number.</summary>
    public IReadOnlyCollection<NameMatchStateId> StateIds { get; init; } = [];

    public override string ToString() => $"{nameof(NameMatchProfile)} ({NameType})";
}

/// <summary>An alias or prior name on a profile.</summary>
/// <param name="IsKey">
/// The name is a stored match key (letters only, already normalized), as a profile read from the index holds it: compared
/// as it is, never normalized again (<see cref="MatchNormalizer.OrganizationNameForms"/> is not idempotent).
/// </param>
public sealed record NameMatchAlias(string LastOrBusinessName, string? FirstName, bool IsKey = false);

/// <summary>
/// An organization's identifier (roadmap 1.13, D8): its type code (one of <see cref="Common.OrganizationIdentifierTypes.All"/>),
/// the number and who issued it, as entered or as a key holds them. Its <see cref="ToString"/> leaves the number out.
/// </summary>
public sealed record NameMatchOrganizationIdentifier(string TypeCode, string Number, string? IssuingAuthority)
{
    public override string ToString() => $"{nameof(NameMatchOrganizationIdentifier)} ({TypeCode})";
}

/// <summary>
/// A state identification number and who issued it (a state code or name, as entered). Its
/// <see cref="ToString"/> leaves the number out.
/// </summary>
public sealed record NameMatchStateId(string Number, string? IssuingAuthority)
{
    public override string ToString() => nameof(NameMatchStateId);
}

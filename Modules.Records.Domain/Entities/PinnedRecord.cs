using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A record a user pinned, to find it again from the React home page beside "My recent work" (roadmap 5.5). One row per
/// user, agency and record. It holds only the record's type and id and when it was pinned: a pin is a bookmark, never a
/// copy of the record, so what the home page shows of it is read through the same visibility rules as everything else
/// and a record the user may no longer see simply drops out of the list.
/// </summary>
public sealed class PinnedRecord : IMultiTenant, IAgencyOwned
{
    /// <summary>The most records a user pins in an agency.</summary>
    public const int MaxPerUser = 25;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency the user was working in when they pinned it: pins are read in the active agency only.</summary>
    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>See <see cref="PinnedRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The record's id (ids are unique across types).</summary>
    public Guid RecordId { get; private set; }

    public DateTime PinnedAtUtc { get; private set; }

    private PinnedRecord() { } // EF

    public PinnedRecord(Guid jurisdictionId, Guid agencyId, Guid userId, string recordType, Guid recordId, DateTime nowUtc)
    {
        if (!PinnedRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown record type for a pin: {recordType}.", nameof(recordType));
        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        UserId         = userId;
        RecordType     = recordType;
        RecordId       = recordId;
        PinnedAtUtc    = nowUtc;
    }
}

/// <summary>The record types a user may pin: the ones with a React page.</summary>
public static class PinnedRecordTypes
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string Case = "Case";
    public const string Name = "Name";
    public const string Location = "Location";
    public const string PropertyItem = "PropertyItem";
    public const string Vehicle = "Vehicle";
    public const string Warrant = "Warrant";

    public static readonly IReadOnlyList<string> All =
        [Incident, Arrest, Citation, Case, Name, Location, PropertyItem, Vehicle, Warrant];
}

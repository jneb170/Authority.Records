using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A record a user opened or used lately, to find it again from the Recent button (roadmap 5.1). One row per user, agency and
/// record. It holds only the record's type and id and when: never a name, a number, an address or a plate, and never which
/// report a person or a vehicle was reached from. What the list shows of a record is read through the rules its own page uses,
/// each time, so a record the user may no longer see simply drops out.
/// </summary>
public sealed class RecentRecord : IMultiTenant, IAgencyOwned
{
    /// <summary>The most records of one type kept for a user in an agency; the oldest goes when another is noted.</summary>
    public const int MaxPerType = 30;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency the user was working in: the list is read in the active agency only.</summary>
    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>One of <see cref="PinnedRecordTypes"/>: the types with a page of their own.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The record's id (ids are unique across types).</summary>
    public Guid RecordId { get; private set; }

    /// <summary>When the user last opened the record's page; null when they only used it.</summary>
    public DateTime? LastOpenedAtUtc { get; private set; }

    /// <summary>When the user last put the record into a form; null when they only opened it.</summary>
    public DateTime? LastUsedAtUtc { get; private set; }

    /// <summary>The later of the two: what the list is sorted by, and what its age is counted from.</summary>
    public DateTime LastAtUtc { get; private set; }

    private RecentRecord() { } // EF

    public RecentRecord(
        Guid jurisdictionId, Guid agencyId, Guid userId, string recordType, Guid recordId, RecentRecordAct act, DateTime nowUtc)
    {
        if (!PinnedRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown record type for the recent list: {recordType}.", nameof(recordType));
        Id              = Guid.NewGuid();
        JurisdictionId  = jurisdictionId;
        AgencyId        = agencyId;
        UserId          = userId;
        RecordType      = recordType;
        RecordId        = recordId;
        LastOpenedAtUtc = act == RecentRecordAct.Opened ? nowUtc : null;
        LastUsedAtUtc   = act == RecentRecordAct.Used ? nowUtc : null;
        LastAtUtc       = nowUtc;
    }
}

/// <summary>What the user did with a record that puts it on their recent list.</summary>
public enum RecentRecordAct
{
    /// <summary>Opened the record's own page.</summary>
    Opened,

    /// <summary>Put the record into a form.</summary>
    Used,
}

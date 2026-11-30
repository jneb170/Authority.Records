using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A record a user changed, and when they last did (roadmap 2.2, the home page's "My recent work"). The record's own
/// stamps name only its creator and its last modifier, so they forget a user's change once a colleague changes the record
/// after them; this keeps it. One row per user, agency and record, written at save time by the persistence layer when
/// the user's save is an edit of the record (the saves that make them its "modified by", but for the steps of a report's
/// review), updated in place, and pruned to the user's newest <see cref="KeptPerUser"/> in the agency. It says that the
/// user changed the record and when, and nothing about anyone else's change.
/// </summary>
public sealed class UserRecordChange : IMultiTenant, IAgencyOwned
{
    /// <summary>
    /// The most rows a user keeps in an agency. The home page shows 10 records a section, but some of a user's rows are
    /// for records it leaves out (their drafts, which have a section of their own, and records they can no longer see),
    /// so it keeps more than it shows. A single save that changes more records than this (a name merge relinking a
    /// person's many records) keeps a row for each of them until the user's next save that adds a row.
    /// </summary>
    public const int KeptPerUser = 100;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency the user was working in when they changed it: the home page reads the active agency's rows.</summary>
    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>See <see cref="UserRecordChangeTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The record's id (ids are unique across types).</summary>
    public Guid RecordId { get; private set; }

    public DateTime LastChangedAtUtc { get; private set; }

    private UserRecordChange() { } // EF

    public UserRecordChange(Guid jurisdictionId, Guid agencyId, Guid userId, string recordType, Guid recordId, DateTime nowUtc)
    {
        if (!UserRecordChangeTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown record type for a user's change: {recordType}.", nameof(recordType));
        Id               = Guid.NewGuid();
        JurisdictionId   = jurisdictionId;
        AgencyId         = agencyId;
        UserId           = userId;
        RecordType       = recordType;
        RecordId         = recordId;
        LastChangedAtUtc = nowUtc;
    }

    public void Touch(DateTime nowUtc)
    {
        if (nowUtc > LastChangedAtUtc)
            LastChangedAtUtc = nowUtc;
    }
}

/// <summary>The record types whose changes are kept per user: those the home page's "My recent work" lists.</summary>
public static class UserRecordChangeTypes
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string Name = "Name";

    public static readonly IReadOnlyList<string> All = [Incident, Arrest, Citation, Name];
}

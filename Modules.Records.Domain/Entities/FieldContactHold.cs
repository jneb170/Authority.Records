using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A person's decision to keep a field contact past its retention period (roadmap 1.17, D19): why, who, and until when. Placed and
/// released through the contact (<see cref="FieldContact.PlaceHold"/>, <see cref="FieldContact.ReleaseHold"/>), which records both.
/// </summary>
/// <remarks>
/// It stands from the moment it is placed through its review date on the agency's calendar. After that it holds nothing, whether
/// anybody looked at it or not, and the retention queue says so. A row of its own beside the contact, not part of it, so that the rule
/// of who sees a contact can ask for the holds in force.
/// </remarks>
public sealed class FieldContactHold : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid FieldContactId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>Why the contact is kept, as typed.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>The last day it holds, on the agency's calendar.</summary>
    public DateOnly ReviewOn { get; private set; }

    public DateTime PlacedAtUtc { get; private set; }
    public Guid PlacedByUserId { get; private set; }

    /// <summary>When somebody ended it; null while nobody has, its review date past or not.</summary>
    public DateTime? ReleasedAtUtc { get; private set; }
    public Guid? ReleasedByUserId { get; private set; }

    /// <summary>Why it was ended, as typed.</summary>
    public string? ReleaseReason { get; private set; }

    private FieldContactHold() { } // EF

    internal FieldContactHold(FieldContact contact, string reason, DateOnly reviewOn, DateTime nowUtc, Guid userId)
    {
        Id = Guid.NewGuid();
        FieldContactId = contact.Id;
        JurisdictionId = contact.JurisdictionId;
        AgencyId = contact.AgencyId;
        Reason = reason;
        ReviewOn = reviewOn;
        PlacedAtUtc = nowUtc;
        PlacedByUserId = userId;
    }

    /// <summary>Whether it keeps the contact on <paramref name="today"/>, the agency's day.</summary>
    public bool IsInForce(DateOnly today) => ReleasedAtUtc is null && ReviewOn >= today;

    internal void Release(string reason, DateTime nowUtc, Guid userId)
    {
        ReleaseReason = reason;
        ReleasedAtUtc = nowUtc;
        ReleasedByUserId = userId;
    }
}

/// <summary>
/// A field contact tied to an incident, arrest or citation that is not deleted, which keeps it past its retention period for as long as
/// both stand (roadmap 1.17, D19). Read straight from the tables, whoever asks: a report the reader may not see keeps the contact
/// too, so its expiry never tells them of one.
/// </summary>
public sealed class FieldContactLiveLink
{
    public Guid FieldContactId { get; private set; }

    private FieldContactLiveLink() { } // EF
}

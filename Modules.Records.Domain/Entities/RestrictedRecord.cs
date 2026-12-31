using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The restrictions an incident, arrest, citation or field contact carries now (roadmap 1.3, D11): one row per restricted record, none
/// for a record without restrictions. Written by the persistence layer in the transaction of the save that changed
/// them (D14), and read by the visibility rule with a correlated <c>EXISTS</c>, so the aggregates, their read models and
/// every child reached through them are hidden alike without each copy carrying the flags.
/// </summary>
public sealed class RestrictedRecord : IMultiTenant, IAgencyOwned
{
    /// <summary>The record's id: an incident, arrest, citation or field contact id (ids are unique across types).</summary>
    public Guid RecordId { get; private set; }

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The <see cref="RecordRestrictions"/> flags, as an integer so the query can test bits on every provider.</summary>
    public int Restrictions { get; private set; }

    public DateTime ChangedAtUtc { get; private set; }

    private RestrictedRecord() { } // EF

    /// <summary>
    /// A record held for a court order that carries nothing else (roadmap 1.20, D29): of any type an order can name, a case and
    /// a name record included. A case can carry no other mark, a name record only <see cref="NameStillClosed"/>'s.
    /// </summary>
    /// <param name="agencyId">The record's own agency. A name record is the jurisdiction's, and hidden from every agency, whichever entered it.</param>
    public static RestrictedRecord HeldForCourtOrder(Guid recordId, Guid jurisdictionId, Guid agencyId, string recordType, DateTime nowUtc)
    {
        if (!CourtOrders.RecordTypes.Contains(recordType))
            throw new ArgumentException($"Not a type of record an order can name: {recordType}.", nameof(recordType));
        return new RestrictedRecord
        {
            RecordId = recordId, JurisdictionId = jurisdictionId, AgencyId = agencyId, RecordType = recordType,
            Restrictions = (int)RecordRestrictions.HeldForCourtOrder, ChangedAtUtc = nowUtc,
        };
    }

    /// <summary>
    /// A name record that a field contact closed (roadmap 1.3, D15) which was disposed of since (roadmap 1.17, D20), or a record that a court order destroyed since
    /// (roadmap 1.20 PR 7b-4): the mark closes it as that record did, for good, and as with that record a live one that does not close the name opens it. It says
    /// for whom the name is closed, and not by what.
    /// </summary>
    /// <param name="agencyId">The agency whose record it was. The name is closed to every agency's users who do not qualify, as it was.</param>
    public static RestrictedRecord NameStillClosed(Guid nameId, Guid jurisdictionId, Guid agencyId, RecordRestrictions restrictions, DateTime nowUtc) => new()
    {
        RecordId = nameId, JurisdictionId = jurisdictionId, AgencyId = agencyId, RecordType = CourtOrders.NameRecord,
        Restrictions = (int)restrictions, ChangedAtUtc = nowUtc,
    };

    /// <summary>
    /// Closes a name that has a mark already for what another record that is gone closed it for as well. The mark is of the first agency whose sealed record it stands
    /// for: a custodian of that agency alone finds the name by it, and one of an agency whose record was not sealed never does (roadmap 1.20 PR 7b-4).
    /// </summary>
    public void KeepNameClosed(Guid agencyId, RecordRestrictions restrictions, DateTime nowUtc)
    {
        if (RecordType != CourtOrders.NameRecord)
            throw new InvalidOperationException("Only a name record stays closed by itself.");
        if (restrictions.HasFlag(RecordRestrictions.Sealed) && !Flags.HasFlag(RecordRestrictions.Sealed) && agencyId != AgencyId)
        {
            AgencyId     = agencyId;
            ChangedAtUtc = nowUtc;
        }
        Set(Flags | restrictions, nowUtc);
    }

    public RestrictedRecord(Guid recordId, Guid jurisdictionId, Guid agencyId, string recordType, RecordRestrictions restrictions, DateTime nowUtc)
    {
        if (!RestrictableRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown restrictable record type: {recordType}.", nameof(recordType));
        RecordId       = recordId;
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        RecordType     = recordType;
        Restrictions   = (int)restrictions;
        ChangedAtUtc   = nowUtc;
    }

    public RecordRestrictions Flags => (RecordRestrictions)Restrictions;

    public void Set(RecordRestrictions restrictions, DateTime nowUtc)
    {
        if ((int)restrictions == Restrictions)
            return;
        Restrictions = (int)restrictions;
        ChangedAtUtc = nowUtc;
    }
}

/// <summary>
/// A user who qualifies to see a restricted record through their part in it (roadmap 1.3, D20, D21): its author, a
/// contributor, the case's investigator or a task assignee. One row per record, user and reason, written in the same
/// transaction as the change that creates the part, and read by the visibility rule with a correlated <c>EXISTS</c>.
/// Written for every record whether or not it is restricted now, so a record that becomes restricted later stays
/// visible to those who took part. Author and contributor rows are never removed; investigator and task rows follow
/// the case.
/// </summary>
public sealed class RecordAccessGrant : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }
    public Guid UserId { get; private set; }
    public RecordAccessReason Reason { get; private set; }
    public DateTime GrantedAtUtc { get; private set; }

    private RecordAccessGrant() { } // EF

    public RecordAccessGrant(Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid userId, RecordAccessReason reason, DateTime nowUtc)
    {
        if (!RestrictableRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown restrictable record type: {recordType}.", nameof(recordType));
        if (userId == Guid.Empty)
            throw new ArgumentException("A grant needs a user.", nameof(userId));
        Id             = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        RecordType     = recordType;
        RecordId       = recordId;
        UserId         = userId;
        Reason         = reason;
        GrantedAtUtc   = nowUtc;
    }
}

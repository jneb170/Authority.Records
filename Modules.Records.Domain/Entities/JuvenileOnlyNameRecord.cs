using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A name of the shared index that is only a juvenile subject (roadmap 1.3, D15), and one record it is on: a row per such
/// name and per incident, arrest, citation or field contact the name appears on. A name is juvenile-only when it is a juvenile subject of
/// at least one record (a subject under the juvenile age on the conduct date, the person whose part made the record
/// Juvenile) and, on every record it is on that is not deleted, it is such a subject; so a name that is also a victim, a
/// witness or an adult subject anywhere has no row. A name retired by a merge follows the name it was merged into, with
/// that name's records. Written by the persistence layer in the transaction of the save that changed it (D14), and read
/// by the visibility rule: such a name is hidden from a user who does not qualify for Juvenile unless they can see one of
/// its records.
/// </summary>
/// <remarks>
/// The rows hold the records rather than a flag on the name, so the rule can ask "can the user see one of them" with the
/// same test as the records themselves, and so the row exists before the name's read-model row does (a name and its
/// juvenile's arrest created in one save). A name whose closing record was disposed of, or destroyed by a court order, has a row
/// on itself (<see cref="RestrictedRecord.NameStillClosed"/>, roadmap 1.17, D20; 1.20 PR 7b-4), which opens it to a custodian of records of the
/// agency where a court had sealed the record, and to nobody where it had not.
/// </remarks>
public sealed class JuvenileOnlyNameRecord : IMultiTenant, IAgencyOwned
{
    /// <summary>The name (or a name retired into it) that is only a juvenile subject.</summary>
    public Guid NameId { get; private set; }

    /// <summary>The incident, arrest, citation or field contact the name is on (ids are unique across types), or a name that stays closed by itself.</summary>
    public Guid RecordId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>; <see cref="CourtOrders.NameRecord"/> for a name that stays closed by itself.</summary>
    public string RecordType { get; private set; } = string.Empty;

    /// <summary>The record's jurisdiction.</summary>
    public Guid JurisdictionId { get; private set; }

    /// <summary>The record's agency: only a user of this agency can see the record. Of a name that stays closed by itself, its mark's.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>
    /// True when the record is deleted: only a user who may see that type's deleted records can see it (D30). Of a name that stays closed by itself, true when
    /// nobody finds the name by this row, and false when a custodian of records does.
    /// </summary>
    public bool RecordDeleted { get; private set; }

    public DateTime StampedAtUtc { get; private set; }

    private JuvenileOnlyNameRecord() { } // EF

    public JuvenileOnlyNameRecord(
        Guid nameId, Guid recordId, string recordType, Guid jurisdictionId, Guid agencyId, bool recordDeleted, DateTime nowUtc)
    {
        if (!RestrictableRecordTypes.All.Contains(recordType) && recordType != CourtOrders.NameRecord)
            throw new ArgumentException($"Unknown restrictable record type: {recordType}.", nameof(recordType));
        if (nameId == Guid.Empty || recordId == Guid.Empty)
            throw new ArgumentException("A juvenile-only name's row needs a name and a record.");
        NameId         = nameId;
        RecordId       = recordId;
        RecordType     = recordType;
        JurisdictionId = jurisdictionId;
        AgencyId       = agencyId;
        RecordDeleted  = recordDeleted;
        StampedAtUtc   = nowUtc;
    }

    /// <summary>Records whether the record is deleted now, and whose it is: a record's agency never changes, a name's own mark can go to another's.</summary>
    public void Set(Guid agencyId, bool deleted, DateTime nowUtc)
    {
        if (deleted == RecordDeleted && agencyId == AgencyId)
            return;
        AgencyId      = agencyId;
        RecordDeleted = deleted;
        StampedAtUtc  = nowUtc;
    }
}

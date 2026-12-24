using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One restriction a person applied to an incident, arrest, citation or field contact (roadmap 1.3, PR 4c): the ledger. Sensitive or
/// Internal, with who applied it, when and why, and, once lifted, who lifted it, when and why. A record carries a category
/// while it has an entry of that category that is not lifted; the persistence layer adds the ledger's active categories
/// to the computed Juvenile flag in <see cref="RestrictedRecord"/>, in the transaction of the save that changes the ledger.
/// Entries are never deleted: a lifted entry stays as the record's history, and applying the category again adds a new one.
/// </summary>
public sealed class RecordRestriction : IMultiTenant, IAgencyOwned
{
    public const string AlreadyAppliedCode = "record.restriction.applied";
    public const string NotAppliedCode = "record.restriction.not-applied";
    public const string NotByHandCode = "record.restriction.not-by-hand";

    /// <summary>The categories a person may apply and lift. Juvenile is computed (D12); Sealed is 1.20's, by court order.</summary>
    public static readonly IReadOnlyList<RecordRestrictions> ByHand = [RecordRestrictions.Sensitive, RecordRestrictions.Internal];

    public const int ReasonMaxLength = 500;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>One <see cref="RecordRestrictions"/> value, as an integer: <see cref="RecordRestrictions.Sensitive"/> or <see cref="RecordRestrictions.Internal"/>.</summary>
    public int Category { get; private set; }

    public string Reason { get; private set; } = string.Empty;
    public Guid AppliedBy { get; private set; }
    public DateTime AppliedAtUtc { get; private set; }

    public Guid? LiftedBy { get; private set; }
    public DateTime? LiftedAtUtc { get; private set; }
    public string? LiftReason { get; private set; }

    public bool IsActive => LiftedAtUtc is null;

    public RecordRestrictions Flag => (RecordRestrictions)Category;

    private RecordRestriction() { } // EF

    /// <summary>Applies <paramref name="category"/> to the record, with the reason.</summary>
    public static RecordRestriction Apply(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, RecordRestrictions category, string reason, Guid appliedBy, DateTime nowUtc)
    {
        if (!RestrictableRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown restrictable record type: {recordType}.", nameof(recordType));
        if (!ByHand.Contains(category))
            throw new DomainException(NotByHandCode, "Only Sensitive and Internal are applied by hand: Juvenile is worked out from the record, and Sealed follows a court order.");
        if (appliedBy == Guid.Empty)
            throw new ArgumentException("A restriction is applied by a user.", nameof(appliedBy));
        return new RecordRestriction
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            RecordType = recordType,
            RecordId = recordId,
            Category = (int)category,
            Reason = RequireReason(reason),
            AppliedBy = appliedBy,
            AppliedAtUtc = nowUtc,
        };
    }

    /// <summary>Lifts the restriction, with the reason. A lifted entry cannot be lifted again.</summary>
    public void Lift(string reason, Guid liftedBy, DateTime nowUtc)
    {
        if (!IsActive)
            throw new DomainException(NotAppliedCode, "This restriction was already lifted.");
        if (liftedBy == Guid.Empty)
            throw new ArgumentException("A restriction is lifted by a user.", nameof(liftedBy));
        LiftReason = RequireReason(reason);
        LiftedBy = liftedBy;
        LiftedAtUtc = nowUtc;
    }

    private static string RequireReason(string reason)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw new DomainException("record.restriction.reason", "Give the reason.");
        if (trimmed.Length > ReasonMaxLength)
            throw new DomainException("record.restriction.reason", $"Keep the reason to {ReasonMaxLength} characters.");
        return trimmed;
    }
}

/// <summary>
/// A user or a unit named on a restricted record's access list (roadmap 1.3, PR 4c, D20). A user on the list sees the
/// record whatever its restrictions (or see <see cref="LimitedTo"/>); a unit covers the users assigned to it, or to a unit beneath it, on the day they
/// look, past every restriction, or past only <see cref="LimitedTo"/> for an entry a unit's default restriction wrote or a copy brought. The persistence layer keeps an <see cref="RecordAccessReason.AccessList"/> grant for each user entry, so the
/// visibility rule reads users as it reads every other part in a record; units are read by the rule directly.
/// Exactly one of <see cref="UserId"/> and <see cref="UnitId"/> is set.
/// </summary>
public sealed class RecordAccessListEntry : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>See <see cref="RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }
    public Guid? UserId { get; private set; }
    public Guid? UnitId { get; private set; }
    public Guid AddedBy { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    /// <summary>
    /// The restriction categories (<see cref="RecordRestrictions"/> bits) the entry lets its unit's members past, when it
    /// lets them past only those: a unit's default restriction (PR 4c, third part) lists the unit for its own category, so
    /// a record that also carries another (a juvenile arrestee, a category a person adds later) stays hidden from members
    /// who do not qualify for that one. A field contact made from a restricted record lists its users and units for the
    /// categories that record carried (<see cref="CopyTo"/>); a user listed so has the list's grant only while the contact
    /// carries nothing else. Null for an entry a person put on the list, which lets its user or unit past every
    /// category the record carries, as the person who set it held them all (D37).
    /// </summary>
    public int? LimitedTo { get; private set; }

    private RecordAccessListEntry() { } // EF

    public static RecordAccessListEntry ForUser(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid userId, Guid addedBy, DateTime nowUtc) =>
        userId == Guid.Empty
            ? throw new ArgumentException("Name a user.", nameof(userId))
            : Create(jurisdictionId, agencyId, recordType, recordId, userId, null, addedBy, nowUtc);

    public static RecordAccessListEntry ForUnit(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid unitId, Guid addedBy, DateTime nowUtc) =>
        unitId == Guid.Empty
            ? throw new ArgumentException("Name a unit.", nameof(unitId))
            : Create(jurisdictionId, agencyId, recordType, recordId, null, unitId, addedBy, nowUtc);

    /// <summary>
    /// The owning unit on a record its default restriction marks at creation: its members see the record past
    /// <paramref name="category"/> only (<see cref="LimitedTo"/>), never past a category nobody chose to open to them.
    /// </summary>
    public static RecordAccessListEntry ForUnitDefault(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid unitId, RecordRestrictions category, Guid addedBy, DateTime nowUtc)
    {
        if (!RecordRestriction.ByHand.Contains(category))
            throw new ArgumentException("A unit's default is Sensitive or Internal.", nameof(category));
        var entry = ForUnit(jurisdictionId, agencyId, recordType, recordId, unitId, addedBy, nowUtc);
        entry.LimitedTo = (int)category;
        return entry;
    }

    /// <summary>
    /// The same user or unit on the list of <paramref name="recordId"/>, a record made from this one (roadmap 1.17, A9), let
    /// past only what the entry lets them past here: of <paramref name="carried"/>, the categories this record carries now.
    /// Whoever set the list decided about this record, so a category only the new one has (a juvenile passenger, its unit's
    /// default) stays closed to them. Null when that leaves nothing.
    /// </summary>
    public RecordAccessListEntry? CopyTo(string recordType, Guid recordId, RecordRestrictions carried, DateTime nowUtc)
    {
        var past = LimitedTo is { } limited ? (int)carried & limited : (int)carried;
        if (past == 0)
            return null;
        var copy = Create(JurisdictionId, AgencyId, recordType, recordId, UserId, UnitId, AddedBy, nowUtc);
        copy.LimitedTo = past;
        return copy;
    }

    /// <summary>Lets the entry's user or unit past <paramref name="category"/> as well; an entry that lets it past every category stays so.</summary>
    public void AlsoPast(RecordRestrictions category)
    {
        if (LimitedTo is { } limited)
            LimitedTo = limited | (int)category;
    }

    /// <summary>
    /// <paramref name="category"/> was lifted from the record: a limited entry no longer lets anybody past it, or its limit would
    /// go on naming a mark the record no longer carries, to readers who are not told of it, and open the record again if the
    /// category came back. Answers whether it still lets anybody past anything: false when it is to be taken off the list.
    /// </summary>
    public bool NoLongerPast(RecordRestrictions category)
    {
        if (LimitedTo is not { } limited)
            return true;
        LimitedTo = limited & ~(int)category;
        return LimitedTo != 0;
    }

    private static RecordAccessListEntry Create(
        Guid jurisdictionId, Guid agencyId, string recordType, Guid recordId, Guid? userId, Guid? unitId, Guid addedBy, DateTime nowUtc)
    {
        if (!RestrictableRecordTypes.All.Contains(recordType))
            throw new ArgumentException($"Unknown restrictable record type: {recordType}.", nameof(recordType));
        return new RecordAccessListEntry
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            RecordType = recordType,
            RecordId = recordId,
            UserId = userId,
            UnitId = unitId,
            AddedBy = addedBy,
            AddedAtUtc = nowUtc,
        };
    }
}

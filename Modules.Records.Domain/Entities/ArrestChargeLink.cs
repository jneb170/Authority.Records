using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One charge on an arrest, as the arrest made it: the catalog charge with its place in the list, its counts, the date of
/// the offense and whether it involves family violence (post-MVP item 5, <c>Documents/specs/arrest-to-court.md</c>). The same
/// catalog charge may stand on several lines when the offense date or the family violence answer differs; otherwise
/// <see cref="Counts"/> says how many. What the jail or the state's system numbers it is not here but on
/// <see cref="ArrestTracking"/>, because it comes after the report.
/// </summary>
public sealed class ArrestChargeLink : AggregateRoot, IMultiTenant
{
    /// <summary>The most counts of one line, as on a prosecutor filing.</summary>
    public const int MaxCounts = CaseFiling.MaxCounts;

    public const string CountsCode = "arrest.charge.counts";

    public Guid JurisdictionId { get; private set; }
    public Guid ArrestId { get; private set; }
    public Guid ChargeId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    /// <summary>
    /// The line's place on the arrest, from 1. Null on a line from before charges were ordered, which is listed after those
    /// that have a place; the next save that changes the arrest's charges gives every line one.
    /// </summary>
    public int? Sequence { get; private set; }

    public int Counts { get; private set; } = 1;

    /// <summary>When the offense happened; null when the arrest does not say.</summary>
    public DateOnly? OffenseDate { get; private set; }

    /// <summary>Whether the offense involves family violence; null when nobody answered.</summary>
    public bool? FamilyViolence { get; private set; }

    private ArrestChargeLink() { } // EF

    public ArrestChargeLink(Guid jurisdictionId, Guid arrestId, Guid chargeId, Guid linkedByUserId,
        int? sequence = null, int counts = 1, DateOnly? offenseDate = null, bool? familyViolence = null)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        ArrestId = arrestId;
        ChargeId = chargeId;
        LinkedAtUtc = DateTime.UtcNow;
        LinkedByUserId = linkedByUserId;
        Sequence = sequence;
        Counts = Checked(counts);
        OffenseDate = offenseDate;
        FamilyViolence = familyViolence;

        AddDomainEvent(new ArrestChargeLinkedDomainEvent(Id, ArrestId, ChargeId, JurisdictionId, LinkedByUserId, Counts, OffenseDate, FamilyViolence));
    }

    /// <summary>Changes what the arrest says of the charge. The caller holds the arrest's own edit rules.</summary>
    /// <returns>False when the line already says so.</returns>
    public bool Change(int counts, DateOnly? offenseDate, bool? familyViolence, Guid userId)
    {
        Checked(counts);
        if (Counts == counts && OffenseDate == offenseDate && FamilyViolence == familyViolence)
            return false;

        Counts = counts;
        OffenseDate = offenseDate;
        FamilyViolence = familyViolence;
        AddDomainEvent(new ArrestChargeChangedDomainEvent(Id, ArrestId, ChargeId, JurisdictionId, Counts, OffenseDate, FamilyViolence, userId));
        return true;
    }

    /// <summary>Gives the line its place on the arrest. The order alone raises no event: it says nothing new about the charge.</summary>
    /// <returns>False when it already stands there.</returns>
    public bool PlaceAt(int sequence)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        if (Sequence == sequence)
            return false;
        Sequence = sequence;
        return true;
    }

    public void Unlink(Guid unlinkedByUserId)
    {
        AddDomainEvent(new ArrestChargeUnlinkedDomainEvent(Id, ArrestId, ChargeId, JurisdictionId, unlinkedByUserId));
    }

    private static int Checked(int counts) => counts is >= 1 and <= MaxCounts
        ? counts
        : throw new DomainException(CountsCode, $"Each charge has from 1 to {MaxCounts} counts.");
}

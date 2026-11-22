using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Common.Primitives;

/// <summary>
/// The link between a master index entry and a report (LEITSC section 2: every index entry is
/// tied to the events it appears in). One row per (report, entry, role): a victim who is also
/// the reporting party has two. Each index gets a sealed subclass with its own table and its
/// own index-specific columns; this base holds what every involvement has.
/// <para>
/// The involvement belongs to the report's agency, not to the shared index entry, so another
/// agency in the jurisdiction cannot see that a person or place was involved in this agency's
/// report (issue #118).
/// </para>
/// <para>
/// Unlinking is a soft delete: the row stays, with who unlinked it and when, so the history of
/// what a report once said is kept and a later merge or relink can account for it.
/// </para>
/// </summary>
public abstract class InvolvementLink : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }

    /// <summary>The agency of the report, copied when the link is made.</summary>
    public Guid AgencyId { get; private set; }

    /// <summary>The report type. See <see cref="InvolvementOwnerTypes"/>.</summary>
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }

    /// <summary>Picklist item id from the index's role picklist (e.g. <see cref="PicklistTypes.NameInvolvementRole"/>).</summary>
    public Guid RoleId { get; private set; }

    /// <summary>When the entry was involved, when known (usually the report's occurred date).</summary>
    public DateTime? InvolvedOn { get; private set; }

    /// <summary>
    /// 1-based position among the report's involvements of this index and role ("Victim 2").
    /// Assigned once and not reused after an unlink or a role change, so numbers printed on
    /// paper stay valid.
    /// </summary>
    public int SequenceNumber { get; private set; }

    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }
    public DateTime? UnlinkedAtUtc { get; private set; }
    public Guid? UnlinkedByUserId { get; private set; }

    /// <summary>The index this involvement points at. See <see cref="MasterIndexTypes"/>.</summary>
    public abstract string IndexType { get; }

    /// <summary>The id of the index entry (the NameId, LocationId, ...).</summary>
    public abstract Guid IndexEntryId { get; }

    protected InvolvementLink()
    {
    }

    protected InvolvementLink(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        Guid linkedByUserId)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("The report's agency is required.", nameof(agencyId));
        if (!InvolvementOwnerTypes.IsSupported(ownerType))
            throw new InvalidOperationException($"Unsupported involvement owner type '{ownerType}'.");
        if (ownerId == Guid.Empty)
            throw new ArgumentException("Owner is required.", nameof(ownerId));
        if (roleId == Guid.Empty)
            throw new ArgumentException("Role is required.", nameof(roleId));
        if (sequenceNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(sequenceNumber), sequenceNumber, "Sequence numbers start at 1.");

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        OwnerType = ownerType;
        OwnerId = ownerId;
        RoleId = roleId;
        InvolvedOn = involvedOn;
        SequenceNumber = sequenceNumber;
        LinkedByUserId = linkedByUserId;
        LinkedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Raises the linked event. Called by the subclass constructor once its index entry id is
    /// set, because the event carries <see cref="IndexEntryId"/>.
    /// </summary>
    protected void RaiseLinked()
    {
        if (IndexEntryId == Guid.Empty)
            throw new InvalidOperationException("An involvement must point at an index entry.");

        AddDomainEvent(new InvolvementLinkedDomainEvent(
            Id,
            IndexType,
            IndexEntryId,
            JurisdictionId,
            AgencyId,
            OwnerType,
            OwnerId,
            RoleId,
            InvolvedOn,
            SequenceNumber,
            LinkedAtUtc,
            LinkedByUserId));
    }

    /// <summary>
    /// Moves the entry to another role on the same report. The role is part of what an
    /// involvement is, and its sequence number is per role, so this unlinks this involvement
    /// and returns a new one in the new role: the old row keeps its number in the old role, and
    /// that number ("Victim 2") is never handed to someone else. The caller adds the returned
    /// involvement and supplies the next sequence number for the new role.
    /// </summary>
    public InvolvementLink MoveToRole(Guid roleId, int sequenceNumber, DateTime? involvedOn, Guid userId)
    {
        EnsureLinked();
        if (roleId == Guid.Empty)
            throw new ArgumentException("Role is required.", nameof(roleId));
        if (roleId == RoleId)
            throw new InvalidOperationException("The involvement already has that role.");

        var moved = CreateInRole(roleId, involvedOn, sequenceNumber, userId);
        Unlink(userId);
        return moved;
    }

    /// <summary>A new involvement of the same index entry on the same report, in another role.</summary>
    protected abstract InvolvementLink CreateInRole(Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId);

    public void ChangeInvolvedOn(DateTime? involvedOn, Guid userId)
    {
        EnsureLinked();
        if (InvolvedOn == involvedOn)
            return;

        InvolvedOn = involvedOn;
        RaiseUpdated(userId);
    }

    public void Unlink(Guid userId)
    {
        if (IsDeleted)
            return;

        IsDeleted = true;
        UnlinkedAtUtc = DateTime.UtcNow;
        UnlinkedByUserId = userId;

        AddDomainEvent(new InvolvementUnlinkedDomainEvent(
            Id,
            IndexType,
            IndexEntryId,
            OwnerType,
            OwnerId,
            userId));
    }

    /// <summary>Soft delete is an unlink, so the event and the who-and-when are never skipped.</summary>
    public override void SoftDelete(Guid userId) => Unlink(userId);

    /// <summary>An unlinked involvement stays as history; linking again creates a new involvement.</summary>
    public override void Restore(Guid userId) =>
        throw new InvalidOperationException("An unlinked involvement cannot be restored. Link the entry to the report again.");

    private void EnsureLinked()
    {
        if (IsDeleted)
            throw new InvalidOperationException("The involvement has been unlinked.");
    }

    private void RaiseUpdated(Guid userId) =>
        AddDomainEvent(new InvolvementUpdatedDomainEvent(
            Id,
            IndexType,
            RoleId,
            InvolvedOn,
            SequenceNumber,
            userId));
}

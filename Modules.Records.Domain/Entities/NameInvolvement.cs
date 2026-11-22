using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A Master Name Index entry's involvement in a report: "Victim 1", "Suspect 2", "Witness".
/// Per-role data from the plan (age at the time, descriptor snapshot, injuries, statement
/// taken) is added here in phase 2.
/// </summary>
public sealed class NameInvolvement : InvolvementLink
{
    public Guid NameId { get; private set; }

    public override string IndexType => MasterIndexTypes.Name;
    public override Guid IndexEntryId => NameId;

    private NameInvolvement()
    {
    }

    public NameInvolvement(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        Guid nameId,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        Guid linkedByUserId)
        : base(jurisdictionId, agencyId, ownerType, ownerId, roleId, involvedOn, sequenceNumber, linkedByUserId)
    {
        NameId = nameId;
        RaiseLinked();
    }

    /// <summary>
    /// Points the involvement at another name: the report's "Victim 2" turns out to be someone
    /// else, or the name was merged. The role and sequence number stay, because they belong to the
    /// report. The caller makes sure the report does not already list that name in this role.
    /// </summary>
    public void MoveToName(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId)
    {
        if (IsDeleted)
            throw new InvalidOperationException("The involvement has been unlinked.");
        NameLinkRules.EnsureMove(NameId, fromNameId, toNameId, "involvement");

        NameId = toNameId;
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.Involvement, Id, fromNameId, toNameId, mergeId, reason, userId));
    }

    protected override InvolvementLink CreateInRole(Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId) =>
        new NameInvolvement(JurisdictionId, AgencyId, OwnerType, OwnerId, NameId, roleId, involvedOn, sequenceNumber, userId);
}

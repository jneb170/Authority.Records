using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A Master Name Index entry's involvement in a report: "Victim 1", "Suspect 2", "Witness".
/// Besides the role it holds what the report says about the person (rms-data-entry, persons
/// and roles): a <see cref="ReportPersonSnapshot"/> of the name record as it was when the
/// person was put on the report, whether a statement was taken, an estimated age when the date
/// of birth is not known, and the description and clothing as seen at the time.
/// </summary>
public sealed class NameInvolvement : InvolvementLink
{
    public const int DescriptionMaxLength = 2000;

    public Guid NameId { get; private set; }

    /// <summary>
    /// The person as described on the report. Null only for involvements linked before report
    /// snapshots existed; <see cref="RefreshSnapshot"/> fills it.
    /// </summary>
    public ReportPersonSnapshot? Snapshot { get; private set; }

    /// <summary>Whether a statement was taken from this person. Null when not recorded.</summary>
    public bool? StatementTaken { get; private set; }

    /// <summary>
    /// The estimated age range, for a person whose date of birth is not known ("unknown suspect,
    /// 20 to 30"). An exact estimate has the same low and high. Refused when the report's copy has
    /// a date of birth, and cleared when a refresh brings one.
    /// </summary>
    public int? EstimatedAgeLow { get; private set; }
    public int? EstimatedAgeHigh { get; private set; }

    /// <summary>Description and clothing as seen at the time. Free text, so never put in an event.</summary>
    public string? DescriptionAtTime { get; private set; }

    public override string IndexType => MasterIndexTypes.Name;
    public override Guid IndexEntryId => NameId;

    /// <summary>
    /// The age at the time, from the report's date of birth: on the involved date when one was
    /// given, otherwise on <paramref name="reportDate"/>, the report's own date on the agency's
    /// calendar (incident occurred, arrested, issued). Taking the report's date when asked, rather
    /// than copying it when linked, keeps the age right when that date is filled in or corrected
    /// later. Null when either date is unknown.
    /// </summary>
    public int? AgeOn(DateTime? reportDate) => PersonAge.On(Snapshot?.DateOfBirth, InvolvedOn ?? reportDate);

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
        Guid linkedByUserId,
        ReportPersonSnapshot? snapshot = null)
        : base(jurisdictionId, agencyId, ownerType, ownerId, roleId, involvedOn, sequenceNumber, linkedByUserId)
    {
        NameId = nameId;
        Snapshot = snapshot;
        RaiseLinked();
    }

    /// <summary>
    /// Points the involvement at another name: the report's "Victim 2" turns out to be someone
    /// else, or the name was merged. The role, sequence number and the report's copy of the
    /// person stay, because they belong to the report. The caller makes sure the report does not
    /// already list that name in this role.
    /// </summary>
    public void MoveToName(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId)
    {
        EnsureStillLinked();
        NameLinkRules.EnsureMove(NameId, fromNameId, toNameId, "involvement");

        NameId = toNameId;
        AddDomainEvent(new NameLinkMovedDomainEvent(NameLinkRecordTypes.Involvement, Id, fromNameId, toNameId, mergeId, reason, userId));
    }

    /// <summary>
    /// Records what the report says about the person. An estimate given as one number is an
    /// exact estimate. A business has no age. Nothing is raised when nothing changes.
    /// </summary>
    public void UpdatePersonDetails(
        bool? statementTaken,
        int? estimatedAgeLow,
        int? estimatedAgeHigh,
        string? descriptionAtTime,
        Guid userId)
    {
        EnsureStillLinked();

        var low = estimatedAgeLow ?? estimatedAgeHigh;
        var high = estimatedAgeHigh ?? estimatedAgeLow;
        if (low is not null)
        {
            if (Snapshot?.IsBusiness == true)
                throw new DomainException("report.person.age", "A business has no age.");
            if (Snapshot?.DateOfBirth is not null)
                throw new DomainException("report.person.age",
                    "The report has the person's date of birth, so the age is worked out from it; an estimate is for someone whose date of birth is not known.");
            if (low < 0 || high > PersonAge.Maximum)
                throw new DomainException("report.person.age", $"An estimated age must be between 0 and {PersonAge.Maximum}.");
            if (low > high)
                throw new DomainException("report.person.age", "The lower estimated age cannot be above the higher one.");
        }

        var description = string.IsNullOrWhiteSpace(descriptionAtTime) ? null : descriptionAtTime.Trim();
        if (description?.Length > DescriptionMaxLength)
            throw new DomainException("report.person.description",
                $"The description at the time cannot be longer than {DescriptionMaxLength} characters.");

        var descriptionChanged = !string.Equals(description, DescriptionAtTime, StringComparison.Ordinal);
        if (statementTaken == StatementTaken && low == EstimatedAgeLow && high == EstimatedAgeHigh && !descriptionChanged)
            return;

        StatementTaken = statementTaken;
        EstimatedAgeLow = low;
        EstimatedAgeHigh = high;
        DescriptionAtTime = description;

        AddDomainEvent(new ReportPersonDetailsUpdatedDomainEvent(
            Id, NameId, OwnerType, OwnerId, StatementTaken, EstimatedAgeLow, EstimatedAgeHigh, descriptionChanged, userId));
    }

    /// <summary>
    /// Replaces the report's copy of the person with the name record as it is now, for when the
    /// record was corrected while the report was still being written. The caller decides whether
    /// the report may still change; the name must be the one this involvement points at and must
    /// not be retired by a merge.
    /// </summary>
    public void RefreshSnapshot(Name name, string? address, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureStillLinked();
        if (name.Id != NameId)
            throw new DomainException("report.person.snapshot", "The name record is not the one on the report.");
        if (name.IsRetired)
            throw new DomainException("name.merged", "The name record was merged into another; refresh from that one.");

        var snapshot = ReportPersonSnapshot.Of(name, address, userId);
        // A business has no age, and a known date of birth replaces an estimate.
        if ((snapshot.IsBusiness || snapshot.DateOfBirth is not null) && EstimatedAgeLow is not null)
        {
            EstimatedAgeLow = null;
            EstimatedAgeHigh = null;
        }

        Snapshot = snapshot;
        AddDomainEvent(new ReportPersonSnapshotRefreshedDomainEvent(Id, NameId, OwnerType, OwnerId, userId));
    }

    protected override InvolvementLink CreateInRole(Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId)
    {
        // The same person in another role: what the report said about them goes with them.
        var moved = new NameInvolvement(JurisdictionId, AgencyId, OwnerType, OwnerId, NameId, roleId, involvedOn,
            sequenceNumber, userId, Snapshot?.Copy())
        {
            StatementTaken = StatementTaken,
            EstimatedAgeLow = EstimatedAgeLow,
            EstimatedAgeHigh = EstimatedAgeHigh,
            DescriptionAtTime = DescriptionAtTime
        };
        return moved;
    }

    private void EnsureStillLinked()
    {
        if (IsDeleted)
            throw new InvalidOperationException("The involvement has been unlinked.");
    }
}

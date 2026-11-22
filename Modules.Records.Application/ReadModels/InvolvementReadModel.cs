namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Current involvements of every master index in one table, keyed by <see cref="IndexType"/>,
/// so "every report this entry appears in" and "every entry on this report" are one query
/// whichever index is asked about. Holds ids only: report numbers and role labels are resolved
/// when queried, so a renumbered report or a relabelled role never leaves a stale copy here.
/// Unlinked involvements are removed; their history stays on the involvement aggregates.
/// </summary>
public sealed class InvolvementReadModel
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }

    /// <summary>The report's agency. Queries are limited to the reader's agency (issue #118).</summary>
    public Guid AgencyId { get; private set; }

    public string IndexType { get; private set; } = string.Empty;
    public Guid IndexEntryId { get; private set; }
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }
    public Guid RoleId { get; private set; }
    public DateTime? InvolvedOn { get; private set; }
    public int SequenceNumber { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    private InvolvementReadModel()
    {
    }

    public static InvolvementReadModel Create(
        Guid id,
        Guid jurisdictionId,
        Guid agencyId,
        string indexType,
        Guid indexEntryId,
        string ownerType,
        Guid ownerId,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        DateTime linkedAtUtc,
        Guid linkedByUserId) => new()
    {
        Id = id,
        JurisdictionId = jurisdictionId,
        AgencyId = agencyId,
        IndexType = indexType,
        IndexEntryId = indexEntryId,
        OwnerType = ownerType,
        OwnerId = ownerId,
        RoleId = roleId,
        InvolvedOn = involvedOn,
        SequenceNumber = sequenceNumber,
        LinkedAtUtc = linkedAtUtc,
        LinkedByUserId = linkedByUserId
    };

    /// <summary>The involvement now points at another index entry (a name merge, unmerge or relink).</summary>
    public void ApplyIndexEntryMoved(Guid indexEntryId) => IndexEntryId = indexEntryId;

    public void ApplyUpdated(Guid roleId, DateTime? involvedOn, int sequenceNumber)
    {
        RoleId = roleId;
        InvolvedOn = involvedOn;
        SequenceNumber = sequenceNumber;
    }
}

using Modules.Records.Domain.Common.Primitives;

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

    /// <summary>
    /// The row for <paramref name="involvement"/> as it stands now. This and <see cref="Refresh"/> are the one mapping
    /// from an involvement to its row: the projection (<c>InvolvementReadModelSync</c>) and the read-model rebuild
    /// both use it, so the two cannot drift.
    /// </summary>
    public static InvolvementReadModel From(InvolvementLink involvement)
    {
        var readModel = new InvolvementReadModel { Id = involvement.Id };
        readModel.Refresh(involvement);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="involvement"/> as it stands: the index entry it points at now (a name
    /// merge, an unmerge or a relink moves it), its role, date and sequence number. An unlinked involvement has no
    /// row; the caller removes it.
    /// </summary>
    public void Refresh(InvolvementLink involvement)
    {
        JurisdictionId = involvement.JurisdictionId;
        AgencyId = involvement.AgencyId;
        IndexType = involvement.IndexType;
        IndexEntryId = involvement.IndexEntryId;
        OwnerType = involvement.OwnerType;
        OwnerId = involvement.OwnerId;
        RoleId = involvement.RoleId;
        InvolvedOn = involvement.InvolvedOn;
        SequenceNumber = involvement.SequenceNumber;
        LinkedAtUtc = involvement.LinkedAtUtc;
        LinkedByUserId = involvement.LinkedByUserId;
    }
}

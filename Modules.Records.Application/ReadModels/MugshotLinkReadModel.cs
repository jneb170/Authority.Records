using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class MugshotLinkReadModel
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid MugshotId { get; private set; }
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }
    public bool IsPrimary { get; private set; }
    public int DisplayOrder { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }

    private MugshotLinkReadModel()
    {
    }

    public static MugshotLinkReadModel Create(
        Guid id,
        Guid jurisdictionId,
        Guid mugshotId,
        string ownerType,
        Guid ownerId,
        bool isPrimary,
        int displayOrder,
        DateTime linkedAtUtc)
    {
        return new MugshotLinkReadModel
        {
            Id = id,
            JurisdictionId = jurisdictionId,
            MugshotId = mugshotId,
            OwnerType = ownerType,
            OwnerId = ownerId,
            IsPrimary = isPrimary,
            DisplayOrder = displayOrder,
            LinkedAtUtc = linkedAtUtc
        };
    }

    /// <summary>
    /// The row for <paramref name="link"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from
    /// a photo's link to its row: the projection (<c>MugshotLinkReadModelSync</c>) and the read-model rebuild both
    /// use it, so the two cannot drift.
    /// </summary>
    public static MugshotLinkReadModel From(MugshotLink link)
    {
        var readModel = new MugshotLinkReadModel { Id = link.Id };
        readModel.Refresh(link);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="link"/> as it stands: its owner (a merge moves a photo to another
    /// name under the same link), whether it is the owner's primary photo, and its place in the order. A removed
    /// link has no row; the caller removes it.
    /// </summary>
    public void Refresh(MugshotLink link)
    {
        JurisdictionId = link.JurisdictionId;
        MugshotId = link.MugshotId;
        OwnerType = link.OwnerType;
        OwnerId = link.OwnerId;
        IsPrimary = link.IsPrimary;
        DisplayOrder = link.DisplayOrder;
        LinkedAtUtc = link.LinkedAtUtc;
    }
}

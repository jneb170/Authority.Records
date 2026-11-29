using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Read model for the polymorphic Narrative↔owner link. Lets a query list the
/// narratives attached to a given owner (e.g. an Incident) without touching the
/// aggregate tables.
/// </summary>
public sealed class NarrativeLinkReadModel
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid NarrativeId { get; private set; }
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }
    public int DisplayOrder { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }

    /// <summary>See <c>NarrativeLink.IsSupplement</c> (issue #123).</summary>
    public bool IsSupplement { get; private set; }

    private NarrativeLinkReadModel() { } // EF Core materialization

    public static NarrativeLinkReadModel Create(
        Guid id,
        Guid jurisdictionId,
        Guid narrativeId,
        string ownerType,
        Guid ownerId,
        int displayOrder,
        DateTime linkedAtUtc,
        bool isSupplement = false)
    {
        return new NarrativeLinkReadModel
        {
            Id             = id,
            JurisdictionId = jurisdictionId,
            NarrativeId    = narrativeId,
            OwnerType      = ownerType,
            OwnerId        = ownerId,
            DisplayOrder   = displayOrder,
            LinkedAtUtc    = linkedAtUtc,
            IsSupplement   = isSupplement,
        };
    }

    /// <summary>
    /// The row for <paramref name="link"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from
    /// a narrative's link to its row (<c>NarrativeLinkReadModelSync</c>).
    /// </summary>
    public static NarrativeLinkReadModel From(NarrativeLink link)
    {
        var readModel = new NarrativeLinkReadModel { Id = link.Id };
        readModel.Refresh(link);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="link"/> as it stands. A removed link, and the link of a deleted
    /// narrative, has no row; the caller removes it.
    /// </summary>
    public void Refresh(NarrativeLink link)
    {
        JurisdictionId = link.JurisdictionId;
        NarrativeId    = link.NarrativeId;
        OwnerType      = link.OwnerType;
        OwnerId        = link.OwnerId;
        DisplayOrder   = link.DisplayOrder;
        LinkedAtUtc    = link.LinkedAtUtc;
        IsSupplement   = link.IsSupplement;
    }
}

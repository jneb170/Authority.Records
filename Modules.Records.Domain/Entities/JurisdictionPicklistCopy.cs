using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// What a region's list last gave one item of an agency's picklist, and what the agency had of its own there that a lock put
/// aside (roadmap 3.11, D31). The first tells a label, place or on/off state the agency changed from one it was given, so the
/// next publish leaves the agency's own alone; the second brings the agency's own back when the lock is lifted. Kept beside
/// <see cref="PicklistItem"/>, whose rows and columns stay as they were, so the previous image reads the same lists.
/// </summary>
public sealed class JurisdictionPicklistCopy : AggregateRoot, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string PicklistType { get; private set; } = string.Empty;

    /// <summary>The agency's item. Items are never deleted.</summary>
    public Guid PicklistItemId { get; private set; }

    /// <summary>What the region last gave the item; all null for an item of the agency's own that only a lock touched.</summary>
    public string? GivenLabel { get; private set; }
    public int? GivenSortOrder { get; private set; }
    public bool? GivenIsActive { get; private set; }

    /// <summary>The agency's own, out of use while the region's lock stands; null where it has none.</summary>
    public string? OwnLabel { get; private set; }
    public int? OwnSortOrder { get; private set; }
    public bool? OwnIsActive { get; private set; }

    private JurisdictionPicklistCopy() { } // EF

    public JurisdictionPicklistCopy(Guid jurisdictionId, Guid agencyId, string picklistType, Guid picklistItemId, PicklistCopyState state)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        PicklistType = picklistType;
        PicklistItemId = picklistItemId;
        Set(state);
    }

    public PicklistCopyState State => new(GivenLabel, GivenSortOrder, GivenIsActive, OwnLabel, OwnSortOrder, OwnIsActive);

    public void Set(PicklistCopyState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        (GivenLabel, GivenSortOrder, GivenIsActive) = (state.GivenLabel, state.GivenSortOrder, state.GivenIsActive);
        (OwnLabel, OwnSortOrder, OwnIsActive) = (state.OwnLabel, state.OwnSortOrder, state.OwnIsActive);
    }
}

/// <summary>The values of a <see cref="JurisdictionPicklistCopy"/>.</summary>
public sealed record PicklistCopyState(
    string? GivenLabel, int? GivenSortOrder, bool? GivenIsActive, string? OwnLabel = null, int? OwnSortOrder = null, bool? OwnIsActive = null)
{
    public static readonly PicklistCopyState None = new(null, null, null);
}

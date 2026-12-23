using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A picklist a region publishes to its agencies (roadmap 3.11, D31): the list as last published, which is copied into each
/// agency's own <see cref="PicklistItem"/> rows. Records point at those rows and every reader reads them, so nothing but the
/// copying, the lock and a new agency's first list looks here. One row a jurisdiction and list; a region that stops
/// publishing soft-deletes it, and publishing again restores it.
/// <para>
/// It raises no event: the command that publishes writes the change row, with no agency, so that every agency of the region
/// sees it (D16).
/// </para>
/// </summary>
public sealed class JurisdictionPicklist : AggregateRoot, IMultiTenant
{
    /// <summary>The refusal of a list that leaves out an item it has published.</summary>
    public const string ItemLeftOutCode = "region-picklist.item-left-out";

    /// <summary>The refusal of a list without an item the application's rules read by its code.</summary>
    public const string RequiredItemCode = "region-picklist.required-item";

    private readonly List<JurisdictionPicklistItem> _items = [];

    public Guid JurisdictionId { get; private set; }

    /// <summary>The list's key. See <see cref="Common.PicklistTypes"/>.</summary>
    public string PicklistType { get; private set; } = string.Empty;

    /// <summary>Whether every agency's list has the region's items, as the region has them, and no other in use.</summary>
    public bool Locked { get; private set; }

    /// <summary>Counts the times the list was published or withdrawn: what a save names to show it saw the list as it is now.</summary>
    public int Edition { get; private set; }

    public DateTime PublishedAtUtc { get; private set; }

    public IReadOnlyList<JurisdictionPicklistItem> Items => _items;

    private JurisdictionPicklist() { } // EF

    public JurisdictionPicklist(Guid jurisdictionId, string picklistType)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        PicklistType = picklistType;
    }

    /// <summary>
    /// Makes <paramref name="items"/>, in their order, the list the region publishes, and says whether that changed anything.
    /// An item once published stays: it can be switched off, never left out, since agencies hold it and their records may
    /// name it. Items are matched by code in any letter case, and an item keeps the code it was first published with.
    /// </summary>
    public bool Publish(IReadOnlyList<RegionPicklistEntry> items, bool locked, Guid userId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(items);
        var codes = items.Select(i => i.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (codes.Count != items.Count)
            throw new DomainException("region-picklist.duplicate", "Two items of the list have the same code.");
        if (_items.FirstOrDefault(i => !codes.Contains(i.Value)) is { } leftOut)
            throw new DomainException(ItemLeftOutCode,
                $"\"{leftOut.Label}\" has been published, so it can't be taken out of the list. Switch it off instead.");
        if (items.FirstOrDefault(i => !i.IsActive && PicklistItem.IsAlwaysOn(PicklistType, i.Value)) is { } alwaysOn)
            throw new DomainException("picklist.locked", $"{PicklistItem.AlwaysOnKind(PicklistType)} cannot be switched off: \"{alwaysOn.Label}\". You can change its label.");
        // An agency set up later has only what the list names, and can't add to it under a lock; and the rules read these codes as they are written.
        if (PicklistItem.AlwaysOnValues(PicklistType).FirstOrDefault(code => !items.Any(i =>
                PicklistItem.IsAlwaysOn(PicklistType, i.Value) && string.Equals(i.Value.Trim(), code, StringComparison.OrdinalIgnoreCase))) is { } required)
            throw new DomainException(RequiredItemCode,
                $"{PicklistItem.AlwaysOnKind(PicklistType)} cannot be left out of the list: \"{required}\". Its code is written exactly so.");

        var changed = IsDeleted || Edition == 0 || Locked != locked;
        for (var place = 0; place < items.Count; place++)
        {
            var wanted = items[place];
            var held = _items.Find(i => string.Equals(i.Value, wanted.Value, StringComparison.OrdinalIgnoreCase));
            if (held is null)
            {
                _items.Add(new JurisdictionPicklistItem(Id, wanted.Value, wanted.Label, place, wanted.IsActive));
                changed = true;
            }
            else
            {
                changed |= held.Set(wanted.Label, place, wanted.IsActive);
            }
        }

        if (!changed)
            return false;
        if (IsDeleted)
            Restore(userId);
        Locked = locked;
        Edition++;
        PublishedAtUtc = nowUtc;
        return true;
    }

    /// <summary>The region stops publishing the list, and its lock goes with it. The items are kept, for publishing it again.</summary>
    public override void SoftDelete(Guid userId)
    {
        if (IsDeleted)
            return;
        base.SoftDelete(userId);
        Locked = false;
        Edition++;
    }
}

/// <summary>One item of a region's list as it is to be published; its place is its position in the list.</summary>
public sealed record RegionPicklistEntry(string Value, string Label, bool IsActive);

/// <summary>One item of a region's published list.</summary>
public sealed class JurisdictionPicklistItem : Entity
{
    public Guid JurisdictionPicklistId { get; private set; }
    public string Value { get; private set; } = string.Empty;
    public string Label { get; private set; } = string.Empty;
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }

    private JurisdictionPicklistItem() { } // EF

    internal JurisdictionPicklistItem(Guid listId, string value, string label, int sortOrder, bool isActive)
    {
        Id = Guid.NewGuid();
        JurisdictionPicklistId = listId;
        Value = value;
        Label = label;
        SortOrder = sortOrder;
        IsActive = isActive;
    }

    internal bool Set(string label, int sortOrder, bool isActive)
    {
        if (Label == label && SortOrder == sortOrder && IsActive == isActive)
            return false;
        (Label, SortOrder, IsActive) = (label, sortOrder, isActive);
        return true;
    }
}

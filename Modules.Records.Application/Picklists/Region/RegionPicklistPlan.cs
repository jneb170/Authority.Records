using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Picklists.Region;

/// <summary>A region's list as an agency is given it: its items in order, and whether it is locked. A list it withdrew has none.</summary>
internal sealed record RegionList(IReadOnlyList<RegionListItem> Items, bool Locked)
{
    /// <summary>No list: what each agency is left with is its own, and what a lock had put aside comes back.</summary>
    public static readonly RegionList None = new([], Locked: false);

    public static RegionList Of(JurisdictionPicklist? list) => list is null or { IsDeleted: true } ? None : LastOf(list);

    /// <summary>The list as the region last published it, one it has withdrawn since included.</summary>
    public static RegionList LastOf(JurisdictionPicklist? list) =>
        list is null
            ? None
            : new([.. list.Items.OrderBy(i => i.SortOrder).Select(i => new RegionListItem(i.Value, i.Label, i.SortOrder, i.IsActive))], list.Locked);
}

internal sealed record RegionListItem(string Value, string Label, int SortOrder, bool IsActive);

/// <summary>An agency's item as the plan reads it.</summary>
internal sealed record AgencyListItem(Guid Id, string Value, string Label, int SortOrder, bool IsActive, bool CannotBeSwitchedOff);

/// <summary>An item of the agency's the region's list changes, and what is then kept of what it was given and had of its own.</summary>
internal sealed record RegionPicklistChange(AgencyListItem Item, string Label, int SortOrder, bool IsActive, PicklistCopyState Copy)
{
    public bool ChangesItem => Label != Item.Label || SortOrder != Item.SortOrder || IsActive != Item.IsActive;
}

/// <summary>
/// What copying a region's list into one agency's own does (roadmap 3.11, D31), worked out and nothing changed: the copy
/// applies it, the preview counts it, and the region's page takes one that changes no item to mean the agency has the list.
/// <list type="bullet">
/// <item>An item the agency lacks is added, matched by code in any letter case; one the region has switched off is not.</item>
/// <item>A label or place the agency has not changed follows the region's. Changed means other than what the region last gave
/// it or, before it gave any, than the product's default.</item>
/// <item>Unlocked, an item the region switched off is left on where the agency has it on, and reported; one the agency
/// switched off itself stays off.</item>
/// <item>Locked, the agency's list is the region's: its labels, order and items, with the agency's own label, place and items
/// put aside, not lost. An item is switched off, never deleted, and one that can never be switched off stays on. When the
/// lock is lifted, what was put aside comes back.</item>
/// </list>
/// Applying a plan leaves nothing for the next one, so a publish that stopped half way is finished by publishing again.
/// </summary>
internal sealed class RegionPicklistPlan
{
    private RegionPicklistPlan(
        IReadOnlyList<RegionListItem> added, IReadOnlyList<RegionPicklistChange> changed, RegionPicklistEffect effect, bool ownStops, bool ownReturns)
    {
        Added = added;
        Changed = changed;
        Effect = effect;
        OwnStops = ownStops;
        OwnReturns = ownReturns;
    }

    /// <summary>The region's items the agency lacks.</summary>
    public IReadOnlyList<RegionListItem> Added { get; }

    /// <summary>The agency's items that change, or whose record of what the region gave them does.</summary>
    public IReadOnlyList<RegionPicklistChange> Changed { get; }

    public RegionPicklistEffect Effect { get; }

    /// <summary>
    /// The lock takes something of the agency's own out of use: a label it wrote, an item it switched off or one it added. A
    /// product's default it never changed is not its own, though the region's list may leave it out.
    /// </summary>
    public bool OwnStops { get; }

    /// <summary>
    /// Something <see cref="OwnStops"/> counts comes back. <see cref="RegionPicklistEffect.OwnResumes"/> counts more: also an
    /// item of the region's that the agency merely offered until the lock switched it off.
    /// </summary>
    public bool OwnReturns { get; }

    /// <summary>Nothing is left to do: the agency has the list, and the record of what it was given is up to date.</summary>
    public bool IsDone => Added.Count == 0 && Changed.Count == 0;

    /// <summary>
    /// Whether the agency's list itself changes, and not only the record of what it was given, which an agency's adding an
    /// item the region has switched off leaves to be written. Where none does, the agency has the region's list.
    /// </summary>
    public bool ChangesItems => Added.Count > 0 || Changed.Any(c => c.ChangesItem);

    /// <param name="isForItsState">Whether an agency of its state may be given the code: another state's never is (D9).</param>
    public static RegionPicklistPlan For(
        RegionList region, Func<string, bool> isForItsState, IReadOnlyList<(string Value, string Label)> defaults,
        IReadOnlyList<AgencyListItem> items, IReadOnlyDictionary<Guid, PicklistCopyState> copies)
    {
        var start = new Dictionary<string, PicklistCopyState>(StringComparer.OrdinalIgnoreCase);
        foreach (var (value, label) in defaults)
            start.TryAdd(value, new PicklistCopyState(label, start.Count, GivenIsActive: true));

        var added = new List<RegionListItem>();
        var changed = new List<RegionPicklistChange>();
        var effect = new EffectBuilder();
        var matched = new HashSet<Guid>();

        void Take(AgencyListItem item, RegionPicklistChange change)
        {
            if (change.ChangesItem || change.Copy != copies.GetValueOrDefault(item.Id, PicklistCopyState.None))
                changed.Add(change);
        }

        foreach (var given in region.Items.Where(i => isForItsState(i.Value)))
        {
            var item = items.FirstOrDefault(i => i.Value == given.Value && !matched.Contains(i.Id))
                ?? items.FirstOrDefault(i => string.Equals(i.Value, given.Value, StringComparison.OrdinalIgnoreCase) && !matched.Contains(i.Id));
            if (item is null)
            {
                if (!given.IsActive)
                    continue;
                added.Add(given);
                effect.Added.Add(given.Label);
                continue;
            }
            matched.Add(item.Id);
            var copy = copies.GetValueOrDefault(item.Id, PicklistCopyState.None);
            var change = Follow(item, given, copy, start.GetValueOrDefault(item.Value, PicklistCopyState.None), region.Locked);
            Take(item, change);
            effect.Matched(given, change, copy);
        }

        foreach (var item in items.Where(i => !matched.Contains(i.Id)))
        {
            var copy = copies.GetValueOrDefault(item.Id, PicklistCopyState.None);
            var change = region.Locked ? SetAside(item, copy) : GiveBack(item, copy);
            Take(item, change);
            var isOwn = !start.TryGetValue(item.Value, out var byDefault) || byDefault.GivenLabel != item.Label;
            effect.Unmatched(change, copy, isOwn, listed: region != RegionList.None, region.Locked);
        }

        effect.NotForItsState.AddRange(region.Items.Where(i => i.IsActive && !isForItsState(i.Value)).Select(i => i.Label));
        return new RegionPicklistPlan(
            added, changed, effect.Build(hasList: added.Count == 0 && !changed.Exists(c => c.ChangesItem)), effect.OwnStops, effect.OwnReturns);
    }

    /// <summary>An item both have.</summary>
    private static RegionPicklistChange Follow(
        AgencyListItem item, RegionListItem given, PicklistCopyState copy, PicklistCopyState start, bool locked)
    {
        var (label, ownLabel) = Field(item.Label, Held(copy.GivenLabel ?? start.GivenLabel), Held(copy.OwnLabel), given.Label, locked);
        var (place, ownPlace) = Field(item.SortOrder, Held(copy.GivenSortOrder ?? start.GivenSortOrder), Held(copy.OwnSortOrder), given.SortOrder, locked);
        // Unlocked, the region switching an item off leaves it as the agency has it.
        var active = Held(copy.GivenIsActive ?? start.GivenIsActive);
        var (on, ownOn) = Field(item.IsActive, active, Held(copy.OwnIsActive), locked || given.IsActive ? given.IsActive : item.IsActive, locked);
        // A lock that switches an item off puts aside that the agency offered it: unlocked, it would offer it still.
        if (locked && item.IsActive && !given.IsActive && !ownOn.Has)
            ownOn = Held(true);
        // One that can never be switched off may be found off from before that was so. Once on it stays: a lifted lock could not switch it off.
        if (item.CannotBeSwitchedOff)
            (on, ownOn) = (on || item.IsActive, default);
        return new RegionPicklistChange(item, label, place, on, new PicklistCopyState(
            given.Label, given.SortOrder, given.IsActive,
            ownLabel.Has ? ownLabel.Value : null, ownPlace.Has ? ownPlace.Value : null, ownOn.Has ? ownOn.Value : null));
    }

    /// <summary>Under a lock, an item of the agency's own is out of use; one that can never be switched off stays.</summary>
    private static RegionPicklistChange SetAside(AgencyListItem item, PicklistCopyState copy) =>
        item.IsActive && !item.CannotBeSwitchedOff
            ? new(item, item.Label, item.SortOrder, IsActive: false, copy with { GivenIsActive = false, OwnIsActive = true })
            : new(item, item.Label, item.SortOrder, item.IsActive, copy);

    /// <summary>With no lock over it, an item the region's list does not have is the agency's as it had it.</summary>
    private static RegionPicklistChange GiveBack(AgencyListItem item, PicklistCopyState copy)
    {
        var label = Resume(item.Label, Held(copy.GivenLabel), Held(copy.OwnLabel));
        var place = Resume(item.SortOrder, Held(copy.GivenSortOrder), Held(copy.OwnSortOrder));
        var on = Resume(item.IsActive, Held(copy.GivenIsActive), Held(copy.OwnIsActive));
        // What the region gave an item it once had is kept, for a list it publishes again; a lock alone gave this one nothing.
        var given = copy.GivenLabel is null ? PicklistCopyState.None : new PicklistCopyState(copy.GivenLabel, copy.GivenSortOrder, copy.GivenIsActive);
        return new RegionPicklistChange(item, label, place, on, given);
    }

    /// <summary>
    /// One value of an item: the agency's now, what the region last gave (nothing, when neither it nor the product did) and
    /// what a lock put aside. Returns the value it takes and what is then put aside.
    /// </summary>
    private static (T Now, Maybe<T> Own) Field<T>(T current, Maybe<T> given, Maybe<T> own, T region, bool locked)
    {
        var isOwn = !given.Is(current);
        if (locked)
            return (region, isOwn && !Held(current).Is(region) ? Held(current) : own);
        if (isOwn)
            return (current, default);
        return (own.Or(region), default);
    }

    private static T Resume<T>(T current, Maybe<T> given, Maybe<T> own) => given.Is(current) ? own.Or(current) : current;

    private static Maybe<string> Held(string? value) => value is null ? default : new(true, value);
    private static Maybe<T> Held<T>(T? value) where T : struct => value is { } held ? new(true, held) : default;
    private static Maybe<T> Held<T>(T value) => new(true, value);

    private readonly record struct Maybe<T>(bool Has, T Value)
    {
        public bool Is(T value) => Has && EqualityComparer<T>.Default.Equals(Value, value);
        public T Or(T other) => Has ? Value : other;
    }

    private sealed class EffectBuilder
    {
        public readonly List<string> Added = [];
        public readonly List<string> NotForItsState = [];
        private readonly List<string> _changed = [], _switchedOff = [], _keepsOwnLabel = [], _stillOffered = [], _keptOff = [], _ownStops = [];
        private int _ownItems, _ownItemsStop, _ownResumes;

        public bool OwnStops { get; private set; }
        public bool OwnReturns { get; private set; }

        public void Matched(RegionListItem given, RegionPicklistChange change, PicklistCopyState before)
        {
            var (item, copy) = (change.Item, change.Copy);
            // What comes back with the lock is the agency's again, whatever else of the item follows the region's.
            var labelResumes = copy.OwnLabel is null && before.OwnLabel is not null && change.Label != given.Label;
            var placeResumes = copy.OwnSortOrder is null && before.OwnSortOrder is not null && change.SortOrder != given.SortOrder;
            var onOrOffResumes = copy.OwnIsActive is null && before.OwnIsActive is not null && change.IsActive != given.IsActive;
            var resumes = labelResumes || placeResumes || onOrOffResumes;
            if (resumes)
                _ownResumes++;
            OwnReturns |= labelResumes || (onOrOffResumes && before.OwnIsActive == false);
            if (item.IsActive && !change.IsActive)
                _switchedOff.Add(given.Label);
            else if (change.ChangesItem && !resumes)
                _changed.Add(given.Label);
            // One the agency offered and the lock switches off is in SwitchedOff: offering it was no choice of its own.
            if ((copy.OwnLabel is not null && before.OwnLabel is null) || (copy.OwnIsActive == false && before.OwnIsActive is null))
            {
                _ownStops.Add(given.Label);
                OwnStops = true;
            }
            if (change.Label != given.Label)
                _keepsOwnLabel.Add(given.Label);
            if (change.IsActive && !given.IsActive)
                _stillOffered.Add(given.Label);
            if (!change.IsActive && given.IsActive)
                _keptOff.Add(given.Label);
        }

        /// <param name="isOwn">Whether the agency added or relabelled it: a product's default it never changed is not its own.</param>
        /// <param name="listed">Whether the region has a list to compare with: with none, every item is the agency's own.</param>
        public void Unmatched(RegionPicklistChange change, PicklistCopyState before, bool isOwn, bool listed, bool locked)
        {
            if (change.IsActive && listed)
                _ownItems++;
            if (!change.ChangesItem)
                return;
            if (locked)
            {
                _ownItemsStop++;
                OwnStops |= isOwn;
                return;
            }
            // Going off is a return too: the lock had switched on an item the agency had off.
            _ownResumes++;
            OwnReturns |= change.Label != change.Item.Label
                || (change.IsActive != change.Item.IsActive && (before.GivenLabel is null ? isOwn : before.OwnIsActive == false));
        }

        public RegionPicklistEffect Build(bool hasList) => new(
            hasList, Added, _changed, _switchedOff, _keepsOwnLabel, _stillOffered, _keptOff, NotForItsState, _ownStops, _ownItems, _ownItemsStop, _ownResumes);
    }
}

/// <summary>
/// What a region's list does to one agency's (roadmap 3.11, D31). Items are named by the region's own labels and an agency's
/// own are only counted: the region's page never shows what an agency chose ("Permissions, visibility and audit").
/// </summary>
/// <param name="HasList">No item is left to add or change: the agency has the list, as far as it is to have it.</param>
/// <param name="Added">Items the agency gets.</param>
/// <param name="Changed">Items the agency has whose label, place or on/off state becomes the region's. One that becomes the agency's own again is counted in <paramref name="OwnResumes"/>.</param>
/// <param name="SwitchedOff">Items of the region's list that go off in the agency's: under a lock, or back to off where the agency had them so before one.</param>
/// <param name="KeepsOwnLabel">Items the agency has under a label of its own, which stays.</param>
/// <param name="StillOffered">Items the region has switched off and the agency still offers.</param>
/// <param name="KeptOff">Items the region has on and the agency has switched off itself.</param>
/// <param name="NotForItsState">Items for another state than the agency's (<see cref="PicklistDefaults.IsForState"/>), which it is never given.</param>
/// <param name="OwnStops">Items the lock takes the agency's own label off, or switches on where the agency had switched them off.</param>
/// <param name="OwnItems">How many items the region's list does not have the agency goes on offering beside it, any of which may be one of the region's under another code.</param>
/// <param name="OwnItemsStop">How many items the region's list does not have the lock switches off: the agency's own, and product defaults the region left out.</param>
/// <param name="OwnResumes">How many items get back what a lock had put aside.</param>
public sealed record RegionPicklistEffect(
    bool HasList,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> SwitchedOff,
    IReadOnlyList<string> KeepsOwnLabel,
    IReadOnlyList<string> StillOffered,
    IReadOnlyList<string> KeptOff,
    IReadOnlyList<string> NotForItsState,
    IReadOnlyList<string> OwnStops,
    int OwnItems,
    int OwnItemsStop,
    int OwnResumes);

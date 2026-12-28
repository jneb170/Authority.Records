using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One line of an agency's "What happened?" list (roadmap 4.13, entry by type, E1 to E3): a name on one of the product's
/// patterns (<see cref="EntryPatterns"/>), with a hint, a group, a place in the order, and what the agency chose inside the
/// pattern: the kind chosen ahead, the optional parts that start open, whether the narrative starts from sentences, and its charges.
/// <para>
/// The name and the hint are typed by an administrator: words on a list of choices, never a fact of a record. A type is an aid to
/// entry and nothing else (E5): nothing but the entry page and a draft's screen reads it, which an architecture test holds
/// (<c>EntryTypeAccessTests</c>). Types are never deleted: switched off, one is no longer offered.
/// </para>
/// </summary>
public sealed class ReportEntryType : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>What a configuration file matches the type by (E6): fixed when the type is made, unique in the agency.</summary>
    public string Key { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;
    public string Hint { get; private set; } = string.Empty;

    /// <summary>One of <see cref="EntryTypeGroups"/>.</summary>
    public string Group { get; private set; } = string.Empty;

    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>The name of one of <see cref="EntryPatterns"/>. It never changes: an agency adds a type on another pattern instead.</summary>
    public string Pattern { get; private set; } = string.Empty;

    /// <summary>The kind chosen ahead, one of the pattern's; null so the officer is asked.</summary>
    public string? Kind { get; private set; }

    /// <summary>The optional parts that start open, the pattern's names space-separated in the pattern's order.</summary>
    public string OpenParts { get; private set; } = string.Empty;

    /// <summary>Whether the narrative starts from sentences made from the entries (E17).</summary>
    public bool SentencesStartNarrative { get; private set; }

    /// <summary>
    /// The agency's charges for the type, their ids space-separated in the agency's order, once the agency has chosen them (empty:
    /// it chose none). Null while the type follows its state's usual charges, which are looked up in the agency's catalog each
    /// time the list is read (E4, <see cref="StateProfile.EntryTypeChargeCodes"/>): only a default type starts that way.
    /// </summary>
    public string? ChargeIds { get; private set; }

    private ReportEntryType() { } // EF Core materialization: must not raise events.

    public IReadOnlyList<string> OpenPartList => EntryTypeContent.WordsOf(OpenParts);

    /// <summary>True while the type names its state's usual charges and none of the agency's own choosing.</summary>
    public bool FollowsStateCharges => ChargeIds is null;

    /// <summary>The charges the agency chose, in its order; none while <see cref="FollowsStateCharges"/>.</summary>
    public IReadOnlyList<Guid> ChargeIdList => EntryTypeContent.WordsOf(ChargeIds).Select(Guid.Parse).ToList();

    /// <summary>A type an administrator adds on a pattern.</summary>
    /// <param name="chargeIds">The agency's charges for it; null for a default type that follows its state's usual ones.</param>
    public static ReportEntryType Create(
        Guid jurisdictionId, Guid agencyId, string key, EntryTypeContent content, int sortOrder, IEnumerable<Guid>? chargeIds, bool isActive = true)
    {
        var type = New(Guid.NewGuid(), jurisdictionId, agencyId, key, content, sortOrder, chargeIds, isActive);
        type.AddDomainEvent(new ReportEntryTypeSavedDomainEvent(
            type.Id, agencyId, type.Name, type.Pattern, Created: true, type.FollowsStateCharges ? null : type.ChargeIdList, Changed: []));
        return type;
    }

    /// <summary>
    /// One of the default types every agency starts with (E4), following its state's usual charges. It is the product's, given to
    /// the agency and not an administrator's change, so it raises no event.
    /// </summary>
    /// <param name="id">The type's id: the caller gives the whole list ids in its order, so it is always saved in that order.</param>
    public static ReportEntryType Default(Guid id, Guid jurisdictionId, Guid agencyId, string key, EntryTypeContent content, int sortOrder) =>
        New(id, jurisdictionId, agencyId, key, content, sortOrder, chargeIds: null, isActive: true);

    private static ReportEntryType New(
        Guid id, Guid jurisdictionId, Guid agencyId, string key, EntryTypeContent content, int sortOrder, IEnumerable<Guid>? chargeIds, bool isActive)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("An entry type belongs to an agency.");
        if (!IsAKey(key))
            throw new DomainException("entry-type.key",
                $"A type's key is 1 to {ReportEntryTypes.KeyMaxLength} lower-case letters, digits and hyphens.");
        EnsurePlace(sortOrder);
        return new ReportEntryType
        {
            Id = id,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Key = key,
            Name = content.Name,
            Hint = content.Hint,
            Group = content.Group,
            Pattern = content.Pattern,
            Kind = content.Kind,
            OpenParts = content.OpenParts,
            SentencesStartNarrative = content.SentencesStartNarrative,
            SortOrder = sortOrder,
            IsActive = isActive,
            ChargeIds = Stored(chargeIds),
        };
    }

    /// <summary>Lower-case letters, digits and hyphens, so a key reads the same in every file and database.</summary>
    public static bool IsAKey(string? key) =>
        key is { Length: > 0 and <= ReportEntryTypes.KeyMaxLength } && key.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// Changes what the type says and its charges. The pattern is not changed: what a report began from keeps its meaning. A save
    /// that changes nothing records nothing.
    /// </summary>
    /// <param name="chargeIds">The agency's charges for it; null to follow its state's usual ones.</param>
    public void Update(EntryTypeContent content, IEnumerable<Guid>? chargeIds)
    {
        if (!string.Equals(content.Pattern, Pattern, StringComparison.Ordinal))
            throw new DomainException("entry-type.pattern-fixed",
                "A type's pattern can't be changed. Add a type on the other pattern and switch this one off.");
        var charges = Stored(chargeIds);
        var changed = new List<string>();
        if (Name != content.Name) changed.Add(ReportEntryTypeParts.Name);
        if (Hint != content.Hint) changed.Add(ReportEntryTypeParts.Hint);
        if (Group != content.Group) changed.Add(ReportEntryTypeParts.Group);
        if (Kind != content.Kind) changed.Add(ReportEntryTypeParts.Kind);
        if (OpenParts != content.OpenParts) changed.Add(ReportEntryTypeParts.OpenParts);
        if (SentencesStartNarrative != content.SentencesStartNarrative) changed.Add(ReportEntryTypeParts.Sentences);
        if (ChargeIds != charges) changed.Add(ReportEntryTypeParts.Charges);
        if (changed.Count == 0)
            return;

        var (previousName, previousCharges) = (Name, FollowsStateCharges ? null : ChargeIdList);
        (Name, Hint, Group, Kind, OpenParts, SentencesStartNarrative, ChargeIds) =
            (content.Name, content.Hint, content.Group, content.Kind, content.OpenParts, content.SentencesStartNarrative, charges);
        AddDomainEvent(new ReportEntryTypeSavedDomainEvent(
            Id, AgencyId, Name, Pattern, Created: false, FollowsStateCharges ? null : ChargeIdList, changed,
            changed.Contains(ReportEntryTypeParts.Name) ? previousName : null,
            changed.Contains(ReportEntryTypeParts.Charges) ? previousCharges : null));
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive)
            return;
        IsActive = isActive;
        AddDomainEvent(new ReportEntryTypeActiveChangedDomainEvent(Id, AgencyId, Name, isActive));
    }

    /// <summary>
    /// Gives the type its place in the agency's order. It raises nothing by itself: the reorder says once what it did
    /// (<see cref="NoteReordered"/>).
    /// </summary>
    /// <returns>Whether the place changed.</returns>
    public bool MoveTo(int sortOrder)
    {
        EnsurePlace(sortOrder);
        if (SortOrder == sortOrder)
            return false;
        SortOrder = sortOrder;
        return true;
    }

    /// <summary>
    /// Says, on one type that moved, that the agency's order changed. What the type says is as it was, so its edition stays and
    /// an administrator who has it open may still save it.
    /// </summary>
    public void NoteReordered(int moved) => AddEventWithoutChange(new ReportEntryTypesReorderedDomainEvent(Id, AgencyId, moved));

    private static void EnsurePlace(int sortOrder)
    {
        if (sortOrder is < 0 or > ReportEntryTypes.MaxSortOrder)
            throw new DomainException("entry-type.order", $"A type's place in the order is 0 to {ReportEntryTypes.MaxSortOrder}.");
    }

    private static string? Stored(IEnumerable<Guid>? chargeIds)
    {
        if (chargeIds is null)
            return null;
        var ids = chargeIds.Distinct().ToList();
        if (ids.Contains(Guid.Empty))
            throw new DomainException("entry-type.charges", "Leave out an empty charge.");
        if (ids.Count > ReportEntryTypes.MaxCharges)
            throw new DomainException("entry-type.charges", $"A type names at most {ReportEntryTypes.MaxCharges} charges.");
        return string.Join(' ', ids.Select(id => id.ToString("N")));
    }
}

using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A configurable reference-data item that belongs to a named picklist type (e.g. "ArrestType", "Court").
/// Agencies can add, edit, activate, and deactivate items. System-provided defaults are seeded on first use.
/// Items are never hard-deleted — deactivation preserves FK integrity for existing records.
/// </summary>
public sealed class PicklistItem : AggregateRoot, IMultiTenant, IAgencyAudited
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>Logical grouping key (e.g. "ArrestType"). See <see cref="PicklistTypes"/>.</summary>
    public string PicklistType { get; private set; } = string.Empty;

    /// <summary>Stable internal key value (e.g. "OnView"). Used for programmatic references.</summary>
    public string Value { get; private set; } = string.Empty;

    /// <summary>User-visible display text. Agencies may customise this.</summary>
    public string Label { get; private set; } = string.Empty;

    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>True when the item was seeded from system defaults rather than created by the agency.</summary>
    public bool IsSystemDefault { get; private set; }

    private PicklistItem() { } // EF

    public PicklistItem(
        Guid jurisdictionId,
        Guid agencyId,
        string picklistType,
        string value,
        string label,
        int sortOrder,
        bool isSystemDefault = false)
        : this(jurisdictionId, agencyId, picklistType, value, label, sortOrder, isSystemDefault, raiseCreated: true)
    {
    }

    private PicklistItem(
        Guid jurisdictionId,
        Guid agencyId,
        string picklistType,
        string value,
        string label,
        int sortOrder,
        bool isSystemDefault,
        bool raiseCreated)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        PicklistType = picklistType;
        Value = value;
        Label = label;
        SortOrder = sortOrder;
        IsActive = true;
        IsSystemDefault = isSystemDefault;

        if (raiseCreated)
            AddDomainEvent(new PicklistItemCreatedDomainEvent(Id, JurisdictionId, AgencyId, PicklistType, Value, Label));
    }

    /// <summary>
    /// The codes of a published code table (an NCIC table, for example) that the agency's
    /// picklist does not hold yet, as new system items numbered on from <paramref name="firstSortOrder"/>.
    /// A code the agency already has, active or not and in any letter case, is skipped, so an
    /// item an administrator relabelled or switched off stays as it is. The items raise no
    /// event of their own: the first carries one <see cref="PicklistCodeTableImportedDomainEvent"/>
    /// for the batch, so loading ten thousand vehicle makes does not write ten thousand outbox
    /// and audit rows. Like the nickname list load, the audit row's record id is therefore the
    /// first item added; the row's event id is what identifies the load.
    /// </summary>
    public static IReadOnlyList<PicklistItem> ImportCodeTable(
        Guid jurisdictionId,
        Guid agencyId,
        string picklistType,
        string source,
        IEnumerable<(string Value, string Label)> codes,
        IEnumerable<string> existingValues,
        int firstSortOrder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(picklistType);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(existingValues);

        var held = existingValues.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<PicklistItem>();
        var sortOrder = firstSortOrder;
        foreach (var (value, label) in codes)
        {
            if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(label) || !held.Add(value))
                continue;

            added.Add(new PicklistItem(
                jurisdictionId, agencyId, picklistType, value, label, sortOrder++,
                isSystemDefault: true, raiseCreated: false));
        }

        if (added.Count > 0)
            added[0].AddDomainEvent(new PicklistCodeTableImportedDomainEvent(
                jurisdictionId, agencyId, picklistType, source, added.Count));

        return added;
    }

    public void UpdateLabel(string label)
    {
        var previous = Label;
        Label = label;
        AddDomainEvent(new PicklistItemUpdatedDomainEvent(Id, Label, SortOrder, PicklistType, Value, PreviousLabel: previous));
    }

    public void UpdateSortOrder(int sortOrder)
    {
        var previous = SortOrder;
        SortOrder = sortOrder;
        AddDomainEvent(new PicklistItemUpdatedDomainEvent(Id, Label, SortOrder, PicklistType, Value, PreviousSortOrder: previous));
    }

    /// <summary>
    /// True for an item an agency may relabel but never switch off: the six property roles that are
    /// NIBRS types of loss (roadmap 1.10, D2), whose switching off would stop that loss being reported,
    /// which configuration may never do, and the other items rules hang on (<see cref="IsAlwaysOn"/>).
    /// </summary>
    public bool CannotBeSwitchedOff => IsAlwaysOn(PicklistType, Value);

    /// <summary>Whether an item of the type with the value, existing or not, can never be switched off (see <see cref="CannotBeSwitchedOff"/>).</summary>
    public static bool IsAlwaysOn(string picklistType, string value) =>
        (picklistType == PicklistTypes.PropertyInvolvementRole && PropertyInvolvementRoles.OfficialLossTypes.Contains(value))
        // The nine NCIC protection order conditions (roadmap 1.18, D9), so an order can always be recorded in NCIC's terms.
        || (picklistType == PicklistTypes.ProtectionOrderCondition && NcicProtectionOrderConditions.All.Contains(value))
        // The eighteen NCIC caution and medical condition codes (roadmap 1.16, D12), so a warrant can always carry them.
        || (picklistType == PicklistTypes.WarrantCaution && Warrants.NcicCautionCodes.Values.Contains(value))
        // An organization's premises (roadmap 1.13, D7, A8): matching, the location's organizations and the required fields read it.
        // In any letter case, as the start-up step that adds it counts an agency's own "PREMISES" item as it.
        || (picklistType == PicklistTypes.NameAddressType && string.Equals(value?.Trim(), NameAddressTypes.Premises, StringComparison.OrdinalIgnoreCase))
        // What a person was to a field contact (roadmap 1.17, D4): the juvenile rule and a stop's rules name the four.
        || (picklistType == PicklistTypes.FieldContactPersonRole && FieldContacts.FieldContactPersonRoles.Values.Contains(value));

    /// <summary>The values of the type that <see cref="IsAlwaysOn"/> holds for, in the order they are written down; none for most types.</summary>
    public static IReadOnlyList<string> AlwaysOnValues(string picklistType) => picklistType switch
    {
        PicklistTypes.PropertyInvolvementRole => [.. PropertyInvolvementRoles.OfficialLossTypes],
        PicklistTypes.ProtectionOrderCondition => [.. NcicProtectionOrderConditions.All],
        PicklistTypes.WarrantCaution => [.. Warrants.NcicCautionCodes.Values],
        PicklistTypes.NameAddressType => [NameAddressTypes.Premises],
        PicklistTypes.FieldContactPersonRole => [.. FieldContacts.FieldContactPersonRoles.Values],
        _ => [],
    };

    /// <summary>
    /// What an always-on item of <paramref name="picklistType"/> is, as a sentence's subject ("A NIBRS type of loss"), for
    /// the refusal to switch one off and the configuration import's rows.
    /// </summary>
    public static string AlwaysOnKind(string picklistType) => picklistType switch
    {
        PicklistTypes.ProtectionOrderCondition => "An NCIC protection order condition",
        PicklistTypes.WarrantCaution => "An NCIC caution and medical condition code",
        PicklistTypes.NameAddressType => "The address type of an organization's premises",
        PicklistTypes.FieldContactPersonRole => "A person's role on a field contact",
        _ => "A NIBRS type of loss",
    };

    public void Deactivate()
    {
        if (CannotBeSwitchedOff)
            throw new DomainException("picklist.locked", PicklistType switch
            {
                PicklistTypes.ProtectionOrderCondition => "This condition is an NCIC protection order condition, so it cannot be switched off. You can change its label.",
                PicklistTypes.WarrantCaution => "This caution is an NCIC caution and medical condition code, so it cannot be switched off. You can change its label.",
                PicklistTypes.NameAddressType => "This address type marks an organization's premises, which matching and a location's organizations read, so it cannot be switched off. You can change its label.",
                PicklistTypes.FieldContactPersonRole => "This role is one of the four a field contact's rules read, so it cannot be switched off. You can change its label.",
                _ => "This role is a NIBRS type of loss, so it cannot be switched off. You can change its label.",
            });
        IsActive = false;
        AddDomainEvent(new PicklistItemDeactivatedDomainEvent(Id, PicklistType, Value, Label));
    }

    public void Activate()
    {
        IsActive = true;
        AddDomainEvent(new PicklistItemActivatedDomainEvent(Id, PicklistType, Value, Label));
    }
}

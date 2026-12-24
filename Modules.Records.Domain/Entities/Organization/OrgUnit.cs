using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Organization;

/// <summary>Whether a unit starts a division (roadmap 1.3): division scope covers the nearest division and everything beneath it.</summary>
public enum OrgUnitKind
{
    Unit = 0,
    Division = 1,
}

/// <summary>
/// One node of an agency's command structure (roadmap 1.3): a bureau, division, unit, section or squad, as the agency
/// names it. The structure is a tree of any depth inside one agency; a node's <see cref="Kind"/> says whether it starts
/// a division (for division scope) and <see cref="TypeLabel"/> is the agency's own word for it. Units are deactivated,
/// never deleted, so records and assignment history keep pointing at them.
/// </summary>
/// <remarks>
/// <see cref="Path"/> lists the ids from the top of the tree down to this unit, each followed by a slash, so "this unit
/// and everything beneath it" is one prefix match in SQL. A move rewrites the path of the unit and of every unit
/// beneath it. Rules that need other rows (unique names, active children, assignments) are checked by the application
/// layer, which passes the facts in.
/// </remarks>
public sealed class OrgUnit : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 100;
    public const int CodeMaxLength = 40;
    public const int TypeLabelMaxLength = 40;

    /// <summary>The longest path: ample for any real command structure (each id takes 33 characters).</summary>
    public const int PathMaxLength = 33 * 16;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid? ParentId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Code { get; private set; }
    public OrgUnitKind Kind { get; private set; }
    public string? TypeLabel { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string Path { get; private set; } = string.Empty;

    /// <summary>
    /// The restriction every record created with this unit as its owning unit carries from its creation (roadmap 1.3, PR 4c):
    /// <see cref="RecordRestrictions.Sensitive"/>, <see cref="RecordRestrictions.Internal"/>, or
    /// <see cref="RecordRestrictions.None"/> for none. The persistence layer applies it through the ledger, with this unit on
    /// the record's access list, in the transaction that creates the record. A change applies to records created after it.
    /// </summary>
    public RecordRestrictions DefaultRestriction { get; private set; }

    /// <summary>Why the unit's records are restricted from their creation; each record's ledger entry carries it. Null with no default.</summary>
    public string? DefaultRestrictionReason { get; private set; }

    /// <summary>
    /// Who set the default: each record it restricts names them as the one who applied it, since the decision was theirs,
    /// not that of the user whose save created the record. Null with no default.
    /// </summary>
    public Guid? DefaultRestrictionSetBy { get; private set; }

    /// <summary>The longest reason for a default restriction: the ledger's, less room for the unit's name.</summary>
    public const int DefaultRestrictionReasonMaxLength = 300;

    public const string DefaultRestrictionCategoryCode = "unit.default-restriction.category";
    public const string DefaultRestrictionReasonCode = "unit.default-restriction.reason";

    private OrgUnit() { } // EF

    private OrgUnit(Guid id, Guid jurisdictionId, Guid agencyId)
    {
        Id = id;
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
    }

    /// <summary>
    /// A new unit under <paramref name="parent"/>, or at the top of the agency's structure. <paramref name="id"/> is
    /// for a unit that takes over an existing identifier (an investigative unit picklist item); otherwise a new one.
    /// </summary>
    public static OrgUnit Create(
        Guid jurisdictionId,
        Guid agencyId,
        string name,
        string? code,
        OrgUnitKind kind,
        string? typeLabel,
        OrgUnit? parent,
        Guid? id = null)
    {
        if (jurisdictionId == Guid.Empty)
            throw new DomainException("unit.jurisdiction", "A unit belongs to a jurisdiction.");
        if (agencyId == Guid.Empty)
            throw new DomainException("unit.agency", "A unit belongs to an agency.");

        var unit = new OrgUnit(id is { } given && given != Guid.Empty ? given : Guid.NewGuid(), jurisdictionId, agencyId);
        unit.SetDetails(name, code, kind, typeLabel);
        unit.PlaceUnder(parent);
        unit.AddDomainEvent(new OrgUnitChangedDomainEvent(unit.Id, jurisdictionId, agencyId, OrgUnitChanges.Created, unit.Name));
        return unit;
    }

    /// <summary>Changes what the unit is called and what kind it is. A change that changes nothing records nothing.</summary>
    public void Update(string name, string? code, OrgUnitKind kind, string? typeLabel)
    {
        var before = (Name, Code, Kind, TypeLabel);
        SetDetails(name, code, kind, typeLabel);
        if (before == (Name, Code, Kind, TypeLabel))
            return;

        // The audit message says what changed, before and after: a change of kind changes what division scopes reach.
        static string Shown(object? value) => value is null or "" ? "none" : $"\"{value}\"";
        var changes = new List<string>();
        if (before.Name != Name) changes.Add($"name {Shown(before.Name)} to {Shown(Name)}");
        if (before.Code != Code) changes.Add($"code {Shown(before.Code)} to {Shown(Code)}");
        if (before.Kind != Kind) changes.Add($"kind {before.Kind} to {Kind}");
        if (before.TypeLabel != TypeLabel) changes.Add($"label {Shown(before.TypeLabel)} to {Shown(TypeLabel)}");
        AddDomainEvent(new OrgUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Updated,
            $"{Name} ({string.Join(", ", changes)})"));
    }

    /// <summary>
    /// Moves the unit under <paramref name="parent"/> (null: to the top). <paramref name="descendants"/> are every unit
    /// beneath this one; their paths are rewritten. Refused for a parent beneath this unit, which would make a cycle.
    /// </summary>
    /// <param name="previousParentName">The name of the unit it was under, for the audit description; null when unknown.</param>
    /// <param name="confirmed">The access the request confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    public void MoveTo(OrgUnit? parent, IReadOnlyCollection<OrgUnit> descendants, string? previousParentName = null,
        IReadOnlyCollection<string>? confirmed = null)
    {
        ArgumentNullException.ThrowIfNull(descendants);
        if (parent?.Id == ParentId)
            return;

        var wasAtTop = ParentId is null;

        if (parent is not null && (parent.Id == Id || parent.Path.StartsWith(Path, StringComparison.Ordinal)))
            throw new DomainException("unit.cycle", "A unit cannot be moved under itself or a unit beneath it.");

        var oldPath = Path;
        var newPathLength = (parent?.Path.Length ?? 0) + Segment(Id).Length;
        if (descendants.Any(d => d.Id != Id && d.Path.StartsWith(oldPath, StringComparison.Ordinal)
                                 && newPathLength + d.Path.Length - oldPath.Length > PathMaxLength))
            throw new DomainException("unit.depth", "The structure is too deep.");

        PlaceUnder(parent);
        foreach (var descendant in descendants)
        {
            if (descendant.Path.StartsWith(oldPath, StringComparison.Ordinal) && descendant.Id != Id)
                descendant.Path = Path + descendant.Path[oldPath.Length..];
        }

        AddDomainEvent(new OrgUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Moved,
            (parent is null ? $"{Name} moved to the top of the structure" : $"{Name} moved under {parent.Name}")
            + (previousParentName is not null ? $", from under {previousParentName}"
                : wasAtTop ? ", from the top of the structure"
                : ""),
            Confirmed: confirmed is { Count: > 0 } ? [.. confirmed] : null));

        // The new parent changes too, so two moves that cross (X under Y while Y goes under X), each checked against the
        // other's old path, both write both units and the second fails its concurrency check instead of making a cycle.
        parent?.AddDomainEvent(new OrgUnitChangedDomainEvent(parent.Id, parent.JurisdictionId, parent.AgencyId,
            OrgUnitChanges.Updated, $"{parent.Name} ({Name} moved under it)"));
    }

    /// <summary>
    /// Deactivates the unit: nobody can be assigned to it, and it leaves the pickers, but history keeps it. Refused
    /// while a unit beneath it is active or someone is, or will be, assigned to it.
    /// </summary>
    public void Deactivate(bool hasActiveChildren, bool hasCurrentOrFutureAssignments)
    {
        if (!IsActive)
            return;
        if (hasActiveChildren)
            throw new DomainException("unit.active-children", "Deactivate or move the units beneath it first.");
        if (hasCurrentOrFutureAssignments)
            throw new DomainException("unit.assigned", "End or cancel the assignments to this unit first.");

        IsActive = false;
        AddDomainEvent(new OrgUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Deactivated, Name));
    }

    /// <summary>Reactivates the unit. Refused while the unit above it is inactive.</summary>
    public void Reactivate(OrgUnit? parent)
    {
        if (IsActive)
            return;
        if (parent is { IsActive: false })
            throw new DomainException("unit.parent-inactive", "Reactivate the unit above it first.");

        IsActive = true;
        AddDomainEvent(new OrgUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Reactivated, Name));
    }

    /// <summary>
    /// Sets the restriction records created with this unit as their owning unit carry from their creation (roadmap 1.3,
    /// PR 4c), or clears it (<see cref="RecordRestrictions.None"/>), with the reason either way: clearing opens the unit's
    /// new records as setting closes them. Only Sensitive and Internal: Juvenile is worked out from each record, and Sealed
    /// follows a court order. Records already created keep what they carry. A change that changes nothing records nothing.
    /// </summary>
    /// <param name="setBy">The user deciding; named as the one who applied it on each record it restricts.</param>
    public void SetDefaultRestriction(RecordRestrictions category, string? reason, Guid setBy)
    {
        if (category is not (RecordRestrictions.None or RecordRestrictions.Sensitive or RecordRestrictions.Internal))
            throw new DomainException(DefaultRestrictionCategoryCode,
                "A unit's records can be Sensitive or Internal from their creation. Juvenile is worked out from each record, and Sealed follows a court order.");
        if (setBy == Guid.Empty)
            throw new ArgumentException("A unit's default restriction is set by a user.", nameof(setBy));

        var trimmed = reason?.Trim();
        if (category == DefaultRestriction && (category == RecordRestrictions.None || trimmed == DefaultRestrictionReason))
            return;
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException(DefaultRestrictionReasonCode, "Give the reason.");
        if (trimmed.Length > DefaultRestrictionReasonMaxLength)
            throw new DomainException(DefaultRestrictionReasonCode, $"Keep the reason to {DefaultRestrictionReasonMaxLength} characters.");

        var previous = DefaultRestriction;
        DefaultRestriction = category;
        DefaultRestrictionReason = category == RecordRestrictions.None ? null : trimmed;
        DefaultRestrictionSetBy = category == RecordRestrictions.None ? null : setBy;
        var description = category == RecordRestrictions.None
            ? $"{Name}'s records are no longer {previous} from their creation"
            : previous == RecordRestrictions.None || previous == category
                ? $"{Name}'s records are {category} from their creation"
                : $"{Name}'s records are {category} from their creation, no longer {previous}";
        AddDomainEvent(new OrgUnitChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.DefaultRestriction, description, trimmed));
    }

    /// <summary>True when <paramref name="other"/> is this unit or beneath it.</summary>
    public bool Contains(OrgUnit other) => other.Path.StartsWith(Path, StringComparison.Ordinal);

    /// <summary>The ids from the top of the tree down to this unit.</summary>
    public IReadOnlyList<Guid> AncestorsAndSelf()
        => Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToArray();

    /// <summary>The path segment of one unit: its id followed by a slash.</summary>
    public static string Segment(Guid id) => id.ToString("N") + "/";

    private void SetDetails(string name, string? code, OrgUnitKind kind, string? typeLabel)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException("unit.name", "A unit has a name.");
        if (trimmed.Length > NameMaxLength)
            throw new DomainException("unit.name", $"A unit name is at most {NameMaxLength} characters.");

        var trimmedCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        if (trimmedCode is { Length: > CodeMaxLength })
            throw new DomainException("unit.code", $"A unit code is at most {CodeMaxLength} characters.");

        var label = string.IsNullOrWhiteSpace(typeLabel) ? null : typeLabel.Trim();
        if (label is { Length: > TypeLabelMaxLength })
            throw new DomainException("unit.type-label", $"A unit's type label is at most {TypeLabelMaxLength} characters.");

        if (!Enum.IsDefined(kind))
            throw new DomainException("unit.kind", "A unit is a unit or a division.");

        Name = trimmed;
        Code = trimmedCode;
        Kind = kind;
        TypeLabel = label;
    }

    private void PlaceUnder(OrgUnit? parent)
    {
        if (parent is not null)
        {
            if (parent.AgencyId != AgencyId || parent.JurisdictionId != JurisdictionId)
                throw new DomainException("unit.parent-agency", "A unit's parent belongs to the same agency.");
            if (!parent.IsActive)
                throw new DomainException("unit.parent-inactive", "A unit cannot be placed under an inactive unit.");
        }

        var path = (parent?.Path ?? string.Empty) + Segment(Id);
        if (path.Length > PathMaxLength)
            throw new DomainException("unit.depth", "The structure is too deep.");

        ParentId = parent?.Id;
        Path = path;
    }
}

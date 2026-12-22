using System.Text.RegularExpressions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>What kind of place an evidence storage location is (roadmap 1.11, D10).</summary>
public enum EvidenceLocationKind
{
    Facility = 0,
    Room = 1,
    Vault = 2,
    Locker = 3,
    Shelf = 4,
    Bin = 5,
    Refrigerator = 6,
    Freezer = 7,
    Lot = 8,
    Other = 9,
}

/// <summary>
/// One place the agency keeps evidence (roadmap 1.11, D10): a facility, a room, a vault, a shelf, a bin, a vehicle lot. The
/// agency's locations form a tree of at most <see cref="MaxDepth"/> levels. Each has a code, unique in the agency and printed on
/// its label (whose barcode encodes <see cref="LabelPrefix"/> and the code, so a scan of a shelf is never taken for a tag), a
/// name, a kind, and, for a facility, an address. A temporary location (a drop locker) is where officers submit items and only
/// custodians take them out. Locations are deactivated, never deleted, so custody history keeps pointing at them; each custody
/// event keeps the path of the locations it names as they were (from PR 3a), so a rename changes no printed history.
/// </summary>
/// <remarks>
/// <see cref="Path"/> lists the ids from the top of the tree down to this location, each followed by a slash, so "this
/// location and everything beneath it" is one prefix match in SQL. A move rewrites the path of the location and of every
/// location beneath it. A location that holds items, or has one beneath it that does, can be neither moved nor deactivated:
/// its items are moved first, each by a custody event (D10). Rules that need other rows (unique codes, items held, active
/// children) are checked by the application layer, which passes the facts in.
/// </remarks>
public sealed partial class EvidenceStorageLocation : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 100;
    public const int AddressMaxLength = 300;
    public const int MaxSortOrder = 9999;

    /// <summary>The most levels the tree has (D10): a facility, a room, a vault, a shelf, a bin and one more.</summary>
    public const int MaxDepth = 6;

    /// <summary>The longest path: one id (33 characters with its slash) per level.</summary>
    public const int PathMaxLength = 33 * MaxDepth;

    /// <summary>What a location label's barcode starts with; a tag never holds a colon (D10).</summary>
    public const string LabelPrefix = "LOC:";

    public const string CodeCode = "evidence-location.code";
    public const string CodeUsedCode = "evidence-location.code-used";
    public const string NameCode = "evidence-location.name";
    public const string KindCode = "evidence-location.kind";
    public const string AddressCode = "evidence-location.address";
    public const string SortOrderCode = "evidence-location.sort-order";
    public const string ParentCode = "evidence-location.parent";
    public const string ParentInactiveCode = "evidence-location.parent-inactive";
    public const string CycleCode = "evidence-location.cycle";
    public const string DepthCode = "evidence-location.depth";
    public const string HoldsItemsCode = "evidence-location.holds-items";
    public const string ActiveChildrenCode = "evidence-location.active-children";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid? ParentId { get; private set; }

    /// <summary>
    /// Capital letters, digits and dashes, at most <see cref="CodeMaxLength"/>; unique in the agency, in any letter case, and never
    /// changed once used (<see cref="Update"/>), so a used code stays this location's, active or not.
    /// </summary>
    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;
    public EvidenceLocationKind Kind { get; private set; }

    /// <summary>A drop locker or the like: officers submit into it, and only custodians take items out (D10).</summary>
    public bool IsTemporary { get; private set; }

    /// <summary>The street address of a facility; null for every other kind.</summary>
    public string? Address { get; private set; }

    public bool IsActive { get; private set; } = true;

    /// <summary>Where it is shown among the locations beside it, lowest first.</summary>
    public int SortOrder { get; private set; }

    public string Path { get; private set; } = string.Empty;

    /// <summary>How deep it is: 1 at the top of the tree.</summary>
    public int Depth => DepthOf(Path);

    [GeneratedRegex("^[A-Z0-9-]+$")]
    private static partial Regex CodeShape();

    private EvidenceStorageLocation() { } // EF

    private EvidenceStorageLocation(Guid id, Guid jurisdictionId, Guid agencyId)
    {
        Id = id;
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
    }

    /// <summary>A new location under <paramref name="parent"/>, or at the top of the agency's tree.</summary>
    public static EvidenceStorageLocation Create(
        Guid jurisdictionId,
        Guid agencyId,
        string code,
        string name,
        EvidenceLocationKind kind,
        bool isTemporary,
        string? address,
        int sortOrder,
        EvidenceStorageLocation? parent)
    {
        if (jurisdictionId == Guid.Empty)
            throw new DomainException("evidence-location.jurisdiction", "A storage location belongs to a jurisdiction.");
        if (agencyId == Guid.Empty)
            throw new DomainException("evidence-location.agency", "A storage location belongs to an agency.");

        var location = new EvidenceStorageLocation(Guid.NewGuid(), jurisdictionId, agencyId);
        location.SetDetails(code, name, kind, isTemporary, address, sortOrder);
        location.PlaceUnder(parent);
        location.AddDomainEvent(new EvidenceLocationChangedDomainEvent(location.Id, jurisdictionId, agencyId,
            EvidenceLocationChanges.Created, location.Code, location.Kind.ToString(), ParentId: location.ParentId));
        return location;
    }

    /// <summary>
    /// Changes the location's code, name, kind, flag, address and order. A change that changes nothing records nothing. The
    /// audit row names the fields that changed, not their values.
    /// </summary>
    /// <param name="codeUsed">
    /// Whether a printed label, a custody event or a count names the location by its code. A used code is never changed: the label on
    /// the shelf, a scan of it and the printed history then always name one place, and no other location can take the code (owner,
    /// 8 December 2026). A location to be known by another code is deactivated and a new one made.
    /// </param>
    public void Update(string code, string name, EvidenceLocationKind kind, bool isTemporary, string? address, int sortOrder, bool codeUsed)
    {
        if (codeUsed && NormalizeCode(code) is { } next && next != Code)
            throw new DomainException(CodeUsedCode,
                $"The code {Code} is on a printed label or in the custody records, so it can't be changed. To use another code, add a new "
                + "location, move the items to it and deactivate this one.");
        var before = (Code, Name, Kind, IsTemporary, Address, SortOrder);
        SetDetails(code, name, kind, isTemporary, address, sortOrder);
        var changed = new List<string>();
        if (before.Code != Code) changed.Add("code");
        if (before.Name != Name) changed.Add("name");
        if (before.Kind != Kind) changed.Add("kind");
        if (before.IsTemporary != IsTemporary) changed.Add("temporary");
        if (before.Address != Address) changed.Add("address");
        if (before.SortOrder != SortOrder) changed.Add("order");
        if (changed.Count == 0)
            return;

        AddDomainEvent(new EvidenceLocationChangedDomainEvent(Id, JurisdictionId, AgencyId,
            EvidenceLocationChanges.Updated, Code, Kind.ToString(), ChangedFields: string.Join(",", changed),
            PreviousCode: before.Code != Code ? before.Code : null));
    }

    /// <summary>
    /// Moves the location under <paramref name="parent"/> (null: to the top). <paramref name="descendants"/> are every location
    /// beneath this one; their paths are rewritten. Refused while it, or a location beneath it, holds items (D10: no item moves
    /// with its shelf), for a parent beneath it, which would make a cycle, and past <see cref="MaxDepth"/> levels. The handler
    /// writes the new parent's concurrency token in the same save, so two moves that cross cannot both succeed.
    /// </summary>
    /// <param name="holdsItems">Whether this location or one beneath it holds an item now.</param>
    public void MoveTo(EvidenceStorageLocation? parent, IReadOnlyCollection<EvidenceStorageLocation> descendants, bool holdsItems)
    {
        ArgumentNullException.ThrowIfNull(descendants);
        if (parent?.Id == ParentId)
            return;
        if (holdsItems)
            throw new DomainException(HoldsItemsCode,
                "Move the items in this location, and in the locations beneath it, first: each item's move is recorded in its chain of custody.");
        if (parent is not null && (parent.Id == Id || parent.Path.StartsWith(Path, StringComparison.Ordinal)))
            throw new DomainException(CycleCode, "A location cannot be moved under itself or a location beneath it.");

        var oldPath = Path;
        var newDepth = (parent?.Depth ?? 0) + 1;
        var deepest = descendants
            .Where(d => d.Id != Id && d.Path.StartsWith(oldPath, StringComparison.Ordinal))
            .Select(d => d.Depth)
            .DefaultIfEmpty(Depth)
            .Max();
        if (newDepth + (deepest - Depth) > MaxDepth)
            throw new DomainException(DepthCode, $"Storage locations are at most {MaxDepth} levels deep.");

        PlaceUnder(parent);
        foreach (var descendant in descendants)
        {
            if (descendant.Id != Id && descendant.Path.StartsWith(oldPath, StringComparison.Ordinal))
                descendant.Path = Path + descendant.Path[oldPath.Length..];
        }

        AddDomainEvent(new EvidenceLocationChangedDomainEvent(Id, JurisdictionId, AgencyId,
            EvidenceLocationChanges.Moved, Code, Kind.ToString(), ParentId: ParentId));
    }

    /// <summary>
    /// Deactivates the location: nothing can be put in it and it leaves the pickers, but history keeps it. Refused while it, or a
    /// location beneath it, holds items, or a location beneath it is active.
    /// </summary>
    public void Deactivate(bool hasActiveChildren, bool holdsItems)
    {
        if (!IsActive)
            return;
        if (holdsItems)
            throw new DomainException(HoldsItemsCode,
                "Move the items in this location, and in the locations beneath it, first: each item's move is recorded in its chain of custody.");
        if (hasActiveChildren)
            throw new DomainException(ActiveChildrenCode, "Deactivate or move the locations beneath it first.");

        IsActive = false;
        AddDomainEvent(new EvidenceLocationChangedDomainEvent(Id, JurisdictionId, AgencyId,
            EvidenceLocationChanges.Deactivated, Code, Kind.ToString()));
    }

    /// <summary>Reactivates the location. Refused while the location above it is inactive.</summary>
    public void Reactivate(EvidenceStorageLocation? parent)
    {
        if (IsActive)
            return;
        if (parent is { IsActive: false })
            throw new DomainException(ParentInactiveCode, "Reactivate the location above it first.");

        IsActive = true;
        AddDomainEvent(new EvidenceLocationChangedDomainEvent(Id, JurisdictionId, AgencyId,
            EvidenceLocationChanges.Reactivated, Code, Kind.ToString()));
    }

    /// <summary>True when <paramref name="other"/> is this location or beneath it.</summary>
    public bool Contains(EvidenceStorageLocation other) => other.Path.StartsWith(Path, StringComparison.Ordinal);

    /// <summary>The ids from the top of the tree down to this location.</summary>
    public IReadOnlyList<Guid> AncestorsAndSelf()
        => Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToArray();

    /// <summary>The path segment of one location: its id followed by a slash.</summary>
    public static string Segment(Guid id) => id.ToString("N") + "/";

    /// <summary>The depth a path stands for: one level per segment.</summary>
    public static int DepthOf(string path) => path.Count(c => c == '/');

    /// <summary>
    /// The stored form of a code: trimmed and upper-cased, or null when it is not 1 to <see cref="CodeMaxLength"/> letters,
    /// digits and dashes.
    /// </summary>
    public static string? NormalizeCode(string? code)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        return normalized is { Length: > 0 and <= CodeMaxLength } && CodeShape().IsMatch(normalized) ? normalized : null;
    }

    /// <summary>What a location label's barcode encodes: <see cref="LabelPrefix"/> and the code.</summary>
    public string LabelBarcode => LabelPrefix + Code;

    private void SetDetails(string code, string name, EvidenceLocationKind kind, bool isTemporary, string? address, int sortOrder)
    {
        var normalizedCode = NormalizeCode(code)
            ?? throw new DomainException(CodeCode, $"A location code is 1 to {CodeMaxLength} letters, digits and dashes.");

        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName))
            throw new DomainException(NameCode, "A location has a name.");
        if (trimmedName.Length > NameMaxLength)
            throw new DomainException(NameCode, $"A location name is at most {NameMaxLength} characters.");

        if (!Enum.IsDefined(kind))
            throw new DomainException(KindCode, "Choose what kind of location it is.");

        var trimmedAddress = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        if (trimmedAddress is not null && kind != EvidenceLocationKind.Facility)
            throw new DomainException(AddressCode, "Only a facility has an address.");
        if (trimmedAddress is { Length: > AddressMaxLength })
            throw new DomainException(AddressCode, $"An address is at most {AddressMaxLength} characters.");

        if (sortOrder is < 0 or > MaxSortOrder)
            throw new DomainException(SortOrderCode, $"The order is a whole number from 0 to {MaxSortOrder}.");

        Code = normalizedCode;
        Name = trimmedName;
        Kind = kind;
        IsTemporary = isTemporary;
        Address = trimmedAddress;
        SortOrder = sortOrder;
    }

    private void PlaceUnder(EvidenceStorageLocation? parent)
    {
        if (parent is not null)
        {
            if (parent.AgencyId != AgencyId || parent.JurisdictionId != JurisdictionId)
                throw new DomainException(ParentCode, "A location's parent belongs to the same agency.");
            if (!parent.IsActive)
                throw new DomainException(ParentInactiveCode, "A location cannot be placed under an inactive location.");
        }

        var path = (parent?.Path ?? string.Empty) + Segment(Id);
        if (DepthOf(path) > MaxDepth)
            throw new DomainException(DepthCode, $"Storage locations are at most {MaxDepth} levels deep.");

        ParentId = parent?.Id;
        Path = path;
    }
}

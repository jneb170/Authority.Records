using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One of the names a location is known by (roadmap 1.12, D6), in order. A child of the shared <see cref="Location"/>, whose
/// <see cref="Location.CommonPlaceName"/> always holds the first: a location not saved since this table came has that one name
/// and no rows, and <see cref="List"/> reads both.
/// </summary>
public sealed class LocationPlaceName : Entity
{
    /// <summary>The longest name, as <see cref="Location.CommonPlaceName"/> takes it.</summary>
    public const int NameMaxLength = 250;

    /// <summary>The most names one location has.</summary>
    public const int MaxPerLocation = 10;

    public Guid LocationId { get; private set; }

    /// <summary>The location's jurisdiction, on the row itself so that a query of the names alone never crosses into another's.</summary>
    public Guid JurisdictionId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>0 for the first name, which is the location's <see cref="Location.CommonPlaceName"/>.</summary>
    public int SortOrder { get; private set; }

    /// <summary>The name's standardized form, which searching and matching compare (D31, <see cref="LocationMatchKeys"/>).</summary>
    public string? NameKey { get; private set; }

    private LocationPlaceName() { } // EF Core materialization

    internal LocationPlaceName(Guid locationId, Guid jurisdictionId, string name, int sortOrder)
    {
        Id = Guid.NewGuid();
        LocationId = locationId;
        JurisdictionId = jurisdictionId;
        Name = name;
        SortOrder = sortOrder;
    }

    /// <summary>Gives the row another name, and its place in the order.</summary>
    internal void Set(string name, int sortOrder)
    {
        Name = name;
        SortOrder = sortOrder;
        NameKey = null;
    }

    internal void SetKey(string? key) => NameKey = key;

    /// <summary>
    /// A location's names in order: its common place name, then the rows after the first. The first row is never read here,
    /// because the column is the one a save by an older version of the program writes.
    /// </summary>
    public static IReadOnlyList<string> List(string? commonPlaceName, IEnumerable<(int SortOrder, string Name)> rows)
    {
        var others = rows.Where(r => r.SortOrder > 0).OrderBy(r => r.SortOrder).Select(r => r.Name);
        return string.IsNullOrWhiteSpace(commonPlaceName) ? [.. others] : [commonPlaceName, .. others];
    }
}

using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>The smallest box of latitudes and longitudes, in WGS 84 degrees, that holds a shape.</summary>
public sealed record AreaBox(double South, double West, double North, double East);

/// <summary>What a file says of one area.</summary>
/// <param name="GeometryJson">Its shape as GeoJSON, checked by whoever read the file; null for an area known by its address ranges.</param>
public sealed record AreaContent(string Code, string? Name, string? ParentCode, string? GeometryJson, AreaBox? Box);

/// <summary>
/// One area of a boundary version (roadmap 1.12, D14): a beat, a district. Read only through its version, which never changes it.
/// </summary>
public sealed class Area
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 100;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid VersionId { get; private set; }

    /// <summary>What the agency calls it on the radio and in a report ("12", "NW3"): one of its kind in the version, whatever its case.</summary>
    public string Code { get; private set; } = string.Empty;

    /// <summary>Its name, or its code where the file gave none.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>The code of the area of the layer above that holds it, as the file says it.</summary>
    public string? ParentCode { get; private set; }

    /// <summary>Its polygons as GeoJSON; null for an area known by its address ranges.</summary>
    public string? GeometryJson { get; private set; }

    /// <summary>The box around its shape, by which the areas that may hold a point are found.</summary>
    public double? South { get; private set; }

    public double? West { get; private set; }
    public double? North { get; private set; }
    public double? East { get; private set; }

    private Area() { } // EF

    internal Area(AreaLayerVersion version, AreaContent content)
    {
        if (CodeRefusal(content.Code) is { } refusal)
            throw new DomainException("area.code", refusal);
        if (NameRefusal(content.Name) is { } nameRefusal)
            throw new DomainException("area.name", nameRefusal);
        if (content.ParentCode is not null && CodeRefusal(content.ParentCode) is { } parentRefusal)
            throw new DomainException("area.parent", parentRefusal);
        if (content.GeometryJson is null != content.Box is null)
            throw new DomainException("area.shape", "An area has a shape and the box around it, or neither.");

        Id = Guid.NewGuid();
        (JurisdictionId, AgencyId, VersionId) = (version.JurisdictionId, version.AgencyId, version.Id);
        (Code, Name, ParentCode) = (content.Code, content.Name ?? content.Code, content.ParentCode);
        (GeometryJson, South, West, North, East) = (content.GeometryJson, content.Box?.South, content.Box?.West, content.Box?.North, content.Box?.East);
    }

    /// <summary>Why the text cannot be an area's code, or null. It is given trimmed.</summary>
    public static string? CodeRefusal(string? code) => Refusal(code, "code", CodeMaxLength) ?? (string.IsNullOrEmpty(code) ? "It has no code." : null);

    /// <summary>Why the text cannot be an area's name, or null, as for no name. It is given trimmed.</summary>
    public static string? NameRefusal(string? name) => Refusal(name, "name", NameMaxLength);

    private static string? Refusal(string? text, string what, int maxLength) =>
        string.IsNullOrEmpty(text) ? null
        : text.Length > maxLength ? $"Its {what} is longer than {maxLength} characters."
        : AgencyRole.UnsafeCharacter(text) is { } unsafeCharacter ? $"Its {what} holds {unsafeCharacter}."
        : null;
}

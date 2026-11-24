using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Locations;

/// <summary>
/// The one way a location's address is written out (issue #135). Location chips used to join the street
/// number, the street name and the city ("4521 Maple Riverbend"), leaving out the directions and the street
/// type, which are picklist ids. The location queries resolve those ids once and put the result on
/// <see cref="LocationDto.StreetLine"/>; every page formats from it.
/// </summary>
public static class LocationAddressFormatter
{
    /// <summary>"4521 N Maple Ave" from its parts. A street type already at the end of the street name is not repeated.</summary>
    public static string StreetLine(
        string? streetNumber, string? preDirection, string? streetName, string? streetType, string? postDirection)
    {
        var street = streetName?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(streetType) &&
            (street.Equals(streetType.Trim(), StringComparison.OrdinalIgnoreCase) ||
             street.EndsWith(" " + streetType.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            streetType = null;
        }

        return string.Join(' ', new[] { streetNumber, preDirection, street, streetType, postDirection }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));
    }

    /// <summary>The street line of a location, falling back to number and street name when it wasn't resolved.</summary>
    public static string StreetLine(LocationDto location) =>
        !string.IsNullOrWhiteSpace(location.StreetLine)
            ? location.StreetLine
            : StreetLine(location.StreetNumber, null, location.StreetAddress, null, null);

    /// <summary>The address on a location chip or title: "4521 Maple Ave, Plano".</summary>
    public static string ShortAddress(LocationDto location) => JoinComma(StreetLine(location), location.City);

    /// <summary>Street line, city and ZIP: "4521 Maple Ave, Plano 75074".</summary>
    public static string FullAddress(LocationDto location)
    {
        var cityZip = string.Join(' ', new[] { location.City, location.Zip }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));
        return JoinComma(StreetLine(location), cityZip);
    }

    /// <summary>
    /// Read models to DTOs with <see cref="LocationDto.StreetLine"/> filled in, resolving the direction and
    /// street type picklist ids of all of them in one query.
    /// </summary>
    public static async Task<List<LocationDto>> ToDtosAsync(
        IApplicationDbContext dbContext,
        Guid jurisdictionId,
        IReadOnlyCollection<LocationReadModel> locations,
        CancellationToken cancellationToken)
    {
        var ids = locations
            .SelectMany(l => new[] { l.PreDirectionId, l.StreetTypeId, l.PostDirectionId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var labels = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.PicklistItems
                .AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId && ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);

        string? Label(Guid? id) => id.HasValue && labels.TryGetValue(id.Value, out var label) ? label : null;

        return locations
            .Select(l => l.ToDto() with
            {
                StreetLine = StreetLine(
                    l.StreetNumber, Label(l.PreDirectionId), l.StreetAddress, Label(l.StreetTypeId), Label(l.PostDirectionId)),
            })
            .ToList();
    }

    private static string JoinComma(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first
        : string.IsNullOrWhiteSpace(first) ? second.Trim()
        : $"{first}, {second.Trim()}";
}

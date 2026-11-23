using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common;

/// <summary>A location as one line of text, for the copies of a person that reports keep.</summary>
internal static class LocationAddressText
{
    public static string? Format(Location? location)
    {
        if (location is null)
            return null;

        if (!string.IsNullOrWhiteSpace(location.Address))
            return location.Address;

        var line1 = string.Join(" ", new[]
        {
            location.StreetNumber,
            location.StreetAddress
        }.Where(value => !string.IsNullOrWhiteSpace(value)));

        var line2 = string.Join(", ", new[]
        {
            location.City,
            location.Zip
        }.Where(value => !string.IsNullOrWhiteSpace(value)));

        var combined = string.Join(", ", new[] { line1, line2 }.Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(combined) ? null : combined;
    }
}

namespace Modules.Records.Domain.Common;

/// <summary>
/// What a location must carry beyond what its kind needs (roadmap 1.12, D2), each agency's choice through
/// <see cref="ConfigurationKeys.LocationRequiredFields"/>; <see cref="Default"/> applies when the setting is unset. The record is
/// shared by the jurisdiction's agencies and the setting is one agency's, so it binds only the saves that can meet it (owner, 22
/// December 2026): a create that says the location's kind, and a full save that changes the kind or where the location is. An older
/// form that cannot show these fields, a licence scan, and a save that only adds a name or a comment are never refused.
/// </summary>
public static class LocationRequiredFields
{
    public const string Zip = "Zip";
    public const string County = "County";

    /// <summary>A point: a latitude and a longitude, not coordinate text that nobody could read (<see cref="GeoCoordinates"/>).</summary>
    public const string Coordinates = "Coordinates";

    /// <summary>Setting value that requires nothing.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All = [Zip, County, Coordinates];

    /// <summary>Nothing: no location recorded before the setting has a county, and few have coordinates.</summary>
    public static readonly IReadOnlyList<string> Default = [];

    public static string DefaultValue => None;

    public static string Label(string code) => code switch
    {
        Zip => "ZIP code",
        County => "County",
        Coordinates => "Coordinates",
        _ => code,
    };

    /// <summary>
    /// Whether the setting binds a location of this kind. One of coordinates only does not: its point is all it has, and asking
    /// for its ZIP code or county would ask somebody to guess.
    /// </summary>
    public static bool AppliesTo(string kind) => kind != LocationKinds.CoordinatesOnly;

    /// <summary>The fields of <paramref name="required"/> the content lacks.</summary>
    public static IReadOnlyList<string> MissingFrom(Entities.LocationContent content, IReadOnlyList<string> required) =>
        !AppliesTo(content.Kind) ? [] : required.Where(code => code switch
        {
            Zip => string.IsNullOrWhiteSpace(content.Zip),
            County => string.IsNullOrWhiteSpace(content.County),
            Coordinates => content.Latitude is null || content.Longitude is null,
            _ => false,
        }).ToList();

    /// <summary>
    /// Parses a comma-separated list of codes, or <see cref="None"/>. Codes are matched without regard to case and returned in
    /// <see cref="All"/> order.
    /// </summary>
    public static bool TryParse(string? value, out IReadOnlyList<string> codes, out string? error)
    {
        codes = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"Give a comma-separated list of {string.Join(", ", All)}, or {None}.";
            return false;
        }

        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var parsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var code = All.FirstOrDefault(c => string.Equals(c, part, StringComparison.OrdinalIgnoreCase));
            if (code is null)
            {
                error = $"'{part}' is not a known field. Use {string.Join(", ", All)}, or {None}.";
                return false;
            }
            parsed.Add(code);
        }

        codes = All.Where(parsed.Contains).ToList();
        return true;
    }

    /// <summary>The agency's list, or <see cref="Default"/> when the value is unset or invalid.</summary>
    public static IReadOnlyList<string> FromSetting(string? value) =>
        value is not null && TryParse(value, out var codes, out _) ? codes : Default;
}

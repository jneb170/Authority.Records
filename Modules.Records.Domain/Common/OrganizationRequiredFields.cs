namespace Modules.Records.Domain.Common;

/// <summary>
/// What a new organization must carry (roadmap 1.13, D18), each agency's choice through
/// <see cref="ConfigurationKeys.OrganizationRequiredFields"/>; <see cref="Default"/> applies when the setting is unset. Checked
/// only when the request asks for it (<c>CheckOrganizationFields</c>, sent by the React screens and API clients), so an older
/// caller that cannot send these fields is never refused, and a save never refuses for a field it did not touch.
/// </summary>
public static class OrganizationRequiredFields
{
    /// <summary>The organization's type (<see cref="OrganizationTypes"/>).</summary>
    public const string Type = "Type";

    /// <summary>Where it operates: its primary location on create.</summary>
    public const string Premises = "Premises";

    /// <summary>Any one of its phone numbers.</summary>
    public const string Phone = "Phone";

    /// <summary>Setting value that requires nothing.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All = [Type, Premises, Phone];

    /// <summary>The type alone: the review list (D20) is how existing organizations get one, so a new one starts with it.</summary>
    public static readonly IReadOnlyList<string> Default = [Type];

    public static string DefaultValue => string.Join(",", Default);

    public static string Label(string code) => code switch
    {
        Type => "Type",
        Premises => "Premises (where it operates)",
        Phone => "A phone number",
        _ => code,
    };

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

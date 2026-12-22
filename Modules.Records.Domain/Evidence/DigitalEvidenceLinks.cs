using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Evidence;

/// <summary>
/// The addresses of the agency's digital evidence systems (roadmap 1.11, D22): for each value of its <c>DigitalEvidenceSystem</c>
/// picklist, one https template with <c>{id}</c> where the system's id for a recording goes, written <c>System=Template</c> and
/// separated by <c>|</c>, which no address holds. A reference's link is built from it each time it is read
/// (<see cref="BuildLink"/>), so changing the template moves every link and no record holds an address.
/// </summary>
/// <remarks>
/// Fixed, not the agency's choice: https only, and the host is the template's. The id is a value someone typed, so it goes in
/// URL-encoded, in the path or the query only, and a link whose host or path the id would still change is not built.
/// </remarks>
public static class DigitalEvidenceLinks
{
    public const string Placeholder = "{id}";

    /// <summary>No system has a template: every reference shows its id without a link.</summary>
    public const string None = "None";

    /// <summary>The longest stored value: the agency configuration column, which every setting's value must fit.</summary>
    public const int MaxValueLength = ConfigurationKeys.MaxValueLength;

    /// <summary>The longest picklist value (<c>PicklistItems.Value</c>).</summary>
    public const int MaxSystemLength = 100;

    private const string Scheme = "https://";
    private const char Separator = '|';

    /// <summary>
    /// Parses <c>System=Template</c> pairs, or <see cref="None"/>. Systems are matched without regard to case (a picklist value is
    /// unique in any case) and may each be named once.
    /// </summary>
    public static bool TryParse(string? value, out IReadOnlyList<(string System, string Template)> templates, out string? error)
    {
        templates = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"give System=Address pairs separated by {Separator}, for example BodyWornCamera=https://video.example.gov/evidence/{Placeholder}, or {None}.";
            return false;
        }
        if (trimmed.Length > MaxValueLength)
        {
            error = $"the addresses can be at most {MaxValueLength} characters together.";
            return false;
        }
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var pairs = new List<(string System, string Template)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in trimmed.Split(Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var system = equals < 0 ? part : part[..equals].Trim();
            if (equals < 0 || system.Length is 0 or > MaxSystemLength || system.Any(char.IsControl))
            {
                error = $"'{part}' is not System=Address: the system is a DigitalEvidenceSystem picklist value, at most {MaxSystemLength} characters.";
                return false;
            }
            var template = part[(equals + 1)..].Trim();
            if (TemplateProblem(template) is { } problem)
            {
                error = $"the address of {system}: {problem}";
                return false;
            }
            if (!seen.Add(system))
            {
                error = $"the system {system} has two addresses.";
                return false;
            }
            pairs.Add((system, Scheme + template[Scheme.Length..]));
        }

        templates = pairs;
        return true;
    }

    /// <summary>The stored form: pairs in the order given, or <see cref="None"/>.</summary>
    public static string Write(IEnumerable<(string System, string Template)> templates)
    {
        var pairs = templates.Select(p => $"{p.System}={p.Template}").ToList();
        return pairs.Count == 0 ? None : string.Join(Separator, pairs);
    }

    /// <summary>The agency's templates; none when the value is unset or cannot be read, so a value the rules refuse builds no link.</summary>
    public static IReadOnlyList<(string System, string Template)> FromSetting(string? value) =>
        value is not null && TryParse(value, out var templates, out _) ? templates : [];

    /// <summary>The link to a recording from the agency's template for its system, or null when the system has none.</summary>
    public static string? LinkFor(IReadOnlyList<(string System, string Template)> templates, string systemCode, string externalId) =>
        templates.FirstOrDefault(t => string.Equals(t.System, systemCode?.Trim(), StringComparison.OrdinalIgnoreCase)).Template is { } template
            ? BuildLink(template, externalId)
            : null;

    /// <summary>
    /// What is wrong with a template, or null. It is https with a host the agency wrote out, ASCII with no space, quote, angle
    /// bracket or backslash, holds <see cref="Placeholder"/> once, after the host, and names no fragment, user or dot segment.
    /// </summary>
    public static string? TemplateProblem(string? template)
    {
        if (string.IsNullOrEmpty(template) || !template.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            return $"it begins with {Scheme}";
        if (template.Any(c => c is <= ' ' or >= (char)127 or '"' or '\'' or '<' or '>' or '\\' or '`' or '^' or Separator))
            return "it holds plain address characters only: no space, quote, angle bracket, backslash or accented letter.";
        if (template.Contains('#'))
            return "it cannot hold #.";

        var placeholder = template.IndexOf(Placeholder, StringComparison.Ordinal);
        if (placeholder < 0 || template.Count(c => c is '{' or '}') != 2)
            return $"it holds {Placeholder} exactly once, where the system's id goes, and no other brace.";

        var hostEnd = template.IndexOfAny(['/', '?'], Scheme.Length);
        if (hostEnd < 0 || placeholder < hostEnd)
            return $"{Placeholder} goes after the host, in the path or the query.";
        if (!IsHostAndPort(template[Scheme.Length..hostEnd]))
            return "write the host as letters, digits, dots and dashes, with a port if it needs one, and no user name.";
        if (HasDotSegment(PathOf(template)))
            return "its path cannot hold a . or .. segment.";
        return Uri.TryCreate(template.Replace(Placeholder, "0", StringComparison.Ordinal), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? null
            : "it is not an address.";
    }

    /// <summary>
    /// <paramref name="template"/> with the id in place of <see cref="Placeholder"/>, URL-encoded; or null when the template is not
    /// one <see cref="TemplateProblem"/> takes, or the id would still change where the link goes: a browser reads "." and ".." as
    /// steps in the path, encoded or not.
    /// </summary>
    public static string? BuildLink(string? template, string? externalId)
    {
        if (TemplateProblem(template) is not null || string.IsNullOrWhiteSpace(externalId))
            return null;

        var link = Scheme + template![Scheme.Length..].Replace(Placeholder, Uri.EscapeDataString(externalId.Trim()), StringComparison.Ordinal);
        if (HasDotSegment(PathOf(link)))
            return null;
        // The host is the template's by construction; compared all the same, since a link that leaves it is the harm D22 names.
        return Uri.TryCreate(template.Replace(Placeholder, "0", StringComparison.Ordinal), UriKind.Absolute, out var from)
               && Uri.TryCreate(link, UriKind.Absolute, out var to)
               && to.Scheme == Uri.UriSchemeHttps
               && to.UserInfo.Length == 0
               && string.Equals(to.Host, from.Host, StringComparison.OrdinalIgnoreCase)
               && to.Port == from.Port
            ? link
            : null;
    }

    private static bool IsHostAndPort(string authority)
    {
        var colon = authority.IndexOf(':');
        var host = colon < 0 ? authority : authority[..colon];
        return host.Length is > 0 and <= 253
               && host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')
               && host.Split('.').All(label => label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-')
               && (colon < 0 || (int.TryParse(authority[(colon + 1)..], System.Globalization.NumberStyles.None,
                   System.Globalization.CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535));
    }

    /// <summary>An address's path: from the first slash after the host up to the query.</summary>
    private static string PathOf(string address)
    {
        var query = address.IndexOf('?');
        var upToQuery = query < 0 ? address : address[..query];
        var slash = upToQuery.IndexOf('/', Scheme.Length);
        return slash < 0 ? string.Empty : upToQuery[slash..];
    }

    private static bool HasDotSegment(string path) =>
        path.Split('/').Any(segment => segment.Replace("%2e", ".", StringComparison.OrdinalIgnoreCase) is "." or "..");
}

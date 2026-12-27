using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common.Implementations;

/// <summary>
/// Formats a record number using a template string with substitution tokens.
/// Tokens: yyyy, yy, mm, dd, and any run of 'x' characters (zero-padded sequence).
/// Example: Format("yyyy-mmdd-xxxxxx", 2026, 3, 7, 42) → "2026-0307-000042"
/// </summary>
public static partial class IncidentNumFormatter
{
    [GeneratedRegex(@"x+", RegexOptions.IgnoreCase)]
    private static partial Regex SeqTokenRegex();

    public static string Format(string template, int year, int month, int day, long sequence)
    {
        var result = template
            .Replace("yyyy", year.ToString("D4"))
            .Replace("yy", (year % 100).ToString("D2"))
            .Replace("mm", month.ToString("D2"))
            .Replace("dd", day.ToString("D2"));

        result = SeqTokenRegex().Replace(result, m =>
            sequence.ToString().PadLeft(m.Length, '0'));

        return result;
    }

    /// <summary>The longest format a numbering setting accepts, so the number fits the 50-character number columns.</summary>
    public const int MaxTemplateLength = 50;

    /// <summary>
    /// Null when <paramref name="template"/> can number records, otherwise why not (roadmap 1.26): it needs exactly
    /// one run of x (the sequence; an x anywhere else, as in "TX", would also be replaced by digits) and a year token
    /// (yyyy or yy), because the sequence restarts every year and a format without the year would repeat numbers.
    /// </summary>
    public static string? Problem(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return "a format is required.";
        if (template.Length > MaxTemplateLength)
            return $"a format can be at most {MaxTemplateLength} characters.";
        var runs = SeqTokenRegex().Matches(template).Count;
        if (runs == 0)
            return "a format needs a run of x for the sequence number, for example yyyy-xxxxxx.";
        if (runs > 1)
            return "a format can have only one run of x, which becomes the sequence number; any other x (as in TX) would be replaced by digits too.";
        if (!template.Contains("yy", StringComparison.Ordinal))
            return "a format needs the year (yyyy or yy), because the sequence restarts every year and numbers would repeat.";
        return null;
    }

    /// <summary>A sample with sequence 1, for the settings page. <paramref name="today"/> is the agency's own date, as in the numbers it gives.</summary>
    public static string Preview(string template, DateTime today) => Format(template, today.Year, today.Month, today.Day, 1);
}

namespace Modules.Records.Domain.Common;

/// <summary>
/// Values for <see cref="ConfigurationKeys.TimeDisplayFormat"/>: whether times are shown on a 24-hour clock
/// ("14:05") or a 12-hour clock ("2:05 PM"). Decided in #196: 24-hour by default, a per-agency setting.
/// </summary>
public static class TimeDisplayFormats
{
    /// <summary>A 24-hour clock, "14:05". The default: many agencies and CAD systems use it.</summary>
    public const string Hour24 = "24h";

    /// <summary>A 12-hour clock with AM or PM, "2:05 PM".</summary>
    public const string Hour12 = "12h";

    public const string Default = Hour24;

    public static readonly IReadOnlyList<string> All = [Hour24, Hour12];

    /// <summary>The configured value, or <see cref="Default"/> when it is unset or unknown.</summary>
    public static string Normalize(string? value)
        => All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;

    /// <summary>The .NET pattern for a time of day under <paramref name="value"/>: "HH:mm" or "h:mm tt".</summary>
    public static string TimePattern(string? value)
        => Normalize(value) == Hour12 ? "h:mm tt" : "HH:mm";

    /// <summary>The .NET pattern for a date and time under <paramref name="value"/>, "MM/dd/yyyy" then <see cref="TimePattern"/>.</summary>
    public static string DateTimePattern(string? value)
        => "MM/dd/yyyy " + TimePattern(value);
}

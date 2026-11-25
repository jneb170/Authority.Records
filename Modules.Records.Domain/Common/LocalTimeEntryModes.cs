namespace Modules.Records.Domain.Common;

/// <summary>Values for <see cref="ConfigurationKeys.AmbiguousLocalTime"/>.</summary>
public static class AmbiguousLocalTimeModes
{
    /// <summary>The user chooses which of the two occurrences was meant. The default.</summary>
    public const string Ask = "Ask";

    /// <summary>The first occurrence, before the clocks go back (01:30 CDT), without asking.</summary>
    public const string AssumeDaylight = "AssumeDaylight";

    /// <summary>The second occurrence, after the clocks go back (01:30 CST), without asking.</summary>
    public const string AssumeStandard = "AssumeStandard";

    public const string Default = Ask;

    public static readonly IReadOnlyList<string> All = [Ask, AssumeDaylight, AssumeStandard];

    /// <summary>The configured value, or <see cref="Default"/> when it is unset or unknown.</summary>
    public static string Normalize(string? value)
        => All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}

/// <summary>Values for <see cref="ConfigurationKeys.NonexistentLocalTime"/>.</summary>
public static class NonexistentLocalTimeModes
{
    /// <summary>The time is refused and the time after the gap suggested. The default.</summary>
    public const string Reject = "Reject";

    /// <summary>The time is moved forward by the length of the gap without asking.</summary>
    public const string ShiftForward = "ShiftForward";

    public const string Default = Reject;

    public static readonly IReadOnlyList<string> All = [Reject, ShiftForward];

    /// <summary>The configured value, or <see cref="Default"/> when it is unset or unknown.</summary>
    public static string Normalize(string? value)
        => All.FirstOrDefault(m => string.Equals(m, value?.Trim(), StringComparison.Ordinal)) ?? Default;
}

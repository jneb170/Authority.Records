namespace Modules.Records.Domain.Common;

/// <summary>
/// Whether a correction to an issued citation needs a reason (the <see cref="ConfigurationKeys.CitationCorrectionReason"/>
/// setting; the owner's decision on the write-flow audit's item 8, 30 November 2026). Either way the correction is kept
/// in the citation's history, with who and when, and every change is in the audit trail.
/// </summary>
public static class CitationCorrectionReasonModes
{
    /// <summary>A correction without a reason is refused (the recommended default).</summary>
    public const string Required = "Required";

    /// <summary>The reason is asked for, but a correction may be saved without one.</summary>
    public const string Optional = "Optional";

    public const string Default = Required;

    public static readonly IReadOnlyList<string> All = [Required, Optional];

    /// <summary>The stored value when it is one of <see cref="All"/>, otherwise <see cref="Default"/>.</summary>
    public static string FromConfigValue(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is not null && All.Contains(trimmed) ? trimmed : Default;
    }

    /// <summary>Whether the stored value makes the reason required (unset or unreadable: required).</summary>
    public static bool IsRequired(string? value) => FromConfigValue(value) == Required;
}

/// <summary>Limits on a citation correction.</summary>
public static class CitationCorrectionRules
{
    /// <summary>Longest reason for correcting an issued citation, as for amending an approved report.</summary>
    public const int MaxReasonLength = ReportReviewRules.MaxAmendmentReasonLength;
}

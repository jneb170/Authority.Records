namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// A name record's age (on the incident date), sex, race and ethnicity as NIBRS codes, as they
/// would prefill a victim or offender linked to it. A value that is unknown or not a valid NIBRS
/// code is null.
/// </summary>
public sealed record NibrsNameDescriptors(string? Age, string? Sex, string? Race, string? Ethnicity)
{
    /// <summary>
    /// The value to report after the segment is relinked from the person who gave
    /// <paramref name="previous"/> to the person who gives <paramref name="next"/>: the new person's
    /// when the reported value is blank or is just the previous person's carried over, otherwise
    /// what was reported (an officer's own entry wins). When the new person's record has no value
    /// the reported one stays, since it may have been observed and a blank would fail the
    /// mandatory-element checks.
    /// </summary>
    public static string? Refill(string? reported, string? previous, string? next)
    {
        if (string.IsNullOrWhiteSpace(next))
            return reported;
        if (string.IsNullOrWhiteSpace(reported))
            return next;
        if (string.Equals(reported.Trim(), previous?.Trim(), StringComparison.OrdinalIgnoreCase))
            return next;
        return reported;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The shapes of the agency's compliment and complaint contacts (<see cref="ConfigurationKeys.CitationComplaintPhone"/>,
/// <see cref="ConfigurationKeys.CitationComplaintMailingAddress"/> and <see cref="ConfigurationKeys.CitationComplaintEmail"/>),
/// which a Texas citation prints (Code of Criminal Procedure art. 2B.0053(b)(4)). Each is printed on a charging document a
/// member of the public reads, so each is one line of plain text: a check refuses a value that would print as something else.
/// </summary>
public static partial class CitationComplaintContact
{
    /// <summary>
    /// Digits, with spaces, dashes, dots or brackets between them and an optional leading +, then an optional extension
    /// ("ext 12", "ext. 12", "x12"): "972-555-0100", "(972) 555-0100 ext. 4", "311". Three to fifteen digits before the
    /// extension, so a city's three-digit service line is accepted.
    /// </summary>
    public static bool IsPhone(string? value)
    {
        if (value is null || value.Length > ConfigurationKeys.MaxCitationComplaintPhoneLength)
            return false;
        var match = PhoneShape().Match(value);
        if (!match.Success)
            return false;
        var digits = match.Groups["number"].Value.Count(char.IsAsciiDigit);
        return digits is >= 3 and <= 15;
    }

    /// <summary>
    /// One line of text: not blank, within the length, with no line breaks (control characters and Unicode's line and
    /// paragraph separators alike) and no invisible formatting characters (such as a right-to-left override, which would
    /// print the address in another order).
    /// </summary>
    public static bool IsMailingAddress(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= ConfigurationKeys.MaxCitationComplaintMailingAddressLength
        && !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>
    /// One address, local part @ domain with a dot in it: no spaces, control or invisible formatting characters, no second
    /// @, nothing a mail program reads as a list or a display name (comma, semicolon, angle brackets, double quotes,
    /// brackets).
    /// </summary>
    public static bool IsEmail(string? value) =>
        value is not null
        && value.Length <= ConfigurationKeys.MaxCitationComplaintEmailLength
        && EmailShape().IsMatch(value);

    [GeneratedRegex(@"^(?<number>\+?\(?[0-9](?:[0-9 ().\-]*[0-9])?)(?: ?(?:ext\.?|x) ?[0-9]{1,6})?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 100)]
    private static partial Regex PhoneShape();

    [GeneratedRegex(@"^[^@\s\p{Cc}\p{Cf},;<>""()\[\]\\]+@[A-Za-z0-9](?:[A-Za-z0-9\-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9\-]*[A-Za-z0-9])?)+$",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EmailShape();
}

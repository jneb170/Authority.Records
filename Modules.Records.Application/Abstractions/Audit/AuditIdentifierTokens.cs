using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// The form of an identifier token (roadmap 1.4 PR 5b, D11): how an identifier is normalized before it is tokenized, the
/// fixed code each kind is tokenized under, and how a token is written. The token itself is an HMAC under the
/// installation's identifier key, made by the host (<see cref="IAuditIdentifierTokenizer"/>); nothing here holds a key.
/// </summary>
/// <remarks>
/// <para>
/// A token reads <c>idt-</c>, eight letters naming the key that made it, a dash, and twenty-four letters of the HMAC
/// (96 bits): <c>idt-hdmtbcqp-kfcrlgsqhnbtdmpcfrlkgsqh</c>. The letters are sixteen consonants, one for each half-byte, so
/// a token holds no digit and no vowel: it can never read as an SSN, a phone number or a word, a scrub of typed text never
/// changes it, and no digit of the identifier can be found in it by eye or by a test (<c>IdentifierLeakAssert</c>).
/// </para>
/// <para>
/// The key's letters come from its id, never from the key, so a token says which key made it (a token made with a key
/// this host can no longer read cannot be matched, and can be told apart from one that simply does not match) and reveals
/// nothing of the key or the identifier.
/// </para>
/// </remarks>
public static partial class AuditIdentifierTokens
{
    /// <summary>What every token starts with.</summary>
    public const string Prefix = "idt-";

    /// <summary>The sixteen letters a token is written in, one for each value of a half-byte.</summary>
    public const string Alphabet = "bcdfghjklmnpqrst";

    /// <summary>How many letters name the key (four bytes of its id).</summary>
    public const int KeyTagLength = 8;

    /// <summary>How many bytes of the HMAC a token keeps: 96 bits, written as twice as many letters.</summary>
    public const int DigestBytes = 12;

    /// <summary>A whole token, and nothing else.</summary>
    [GeneratedRegex(@"^idt-[bcdfghjklmnpqrst]{8}-[bcdfghjklmnpqrst]{24}\z", RegexOptions.CultureInvariant)]
    private static partial Regex WholeToken();

    /// <summary>True when <paramref name="value"/> is a whole token, as a token is written.</summary>
    public static bool IsToken(string? value) => value is not null && WholeToken().IsMatch(value);

    /// <summary>
    /// The fixed code each kind is tokenized under, so the same number of two kinds never shares a token. A code never
    /// changes: tokens made under it could no longer be matched. A kind added to <see cref="AuditIdentifier"/> needs one.
    /// </summary>
    public static string Code(AuditIdentifier identifier) => identifier switch
    {
        AuditIdentifier.None => "none",
        AuditIdentifier.SocialSecurityNumber => "ssn",
        AuditIdentifier.DriversLicenseNumber => "dl",
        AuditIdentifier.FbiNumber => "fbi",
        AuditIdentifier.StateIdNumber => "sid",
        AuditIdentifier.PlateNumber => "plate",
        AuditIdentifier.SerialNumber => "serial",
        AuditIdentifier.Phone => "phone",
        AuditIdentifier.Email => "email",
        AuditIdentifier.DateOfBirth => "dob",
        AuditIdentifier.MiscellaneousNumber => "mnu",
        AuditIdentifier.UserName => "username",
        AuditIdentifier.CourtDocumentNumber => "courtdoc",
        AuditIdentifier.SearchTerm => "term",
        AuditIdentifier.OrganizationIdentifier => "orgid",
        AuditIdentifier.SurnameAndBirthDate => "surname-dob",
        AuditIdentifier.BoatNumber => "boat",
        _ => throw new ArgumentOutOfRangeException(nameof(identifier), identifier, "This kind of identifier has no token code."),
    };

    /// <summary>
    /// The identifier as it is tokenized, so the same number written two ways has one token, and an investigator who types
    /// it either way finds it: an SSN or a phone number by its digits (a phone number's leading 1 dropped from eleven), an
    /// e-mail address or a user name trimmed and lower-cased, a search term trimmed, its runs of white space made one space,
    /// and lower-cased, a date as given (<c>yyyy-MM-dd</c>), and every other number
    /// (a licence, plate, serial, FBI, state ID, MNU, court document or organization identifier number) as its letters and
    /// digits, upper-cased, as NCIC compares them. A value with nothing of that kind left is taken as its letters and digits, then as typed.
    /// </summary>
    public static string Normalize(AuditIdentifier identifier, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        switch (identifier)
        {
            case AuditIdentifier.SocialSecurityNumber:
            case AuditIdentifier.Phone:
                var digits = Digits(value);
                if (identifier == AuditIdentifier.Phone && digits.Length == 11 && digits[0] == '1')
                    digits = digits[1..];
                return digits.Length > 0 ? digits : LettersAndDigits(value);
            case AuditIdentifier.Email:
            case AuditIdentifier.UserName:
                return value.Trim().ToLowerInvariant();
            case AuditIdentifier.SearchTerm:
                return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            case AuditIdentifier.DateOfBirth:
                return value.Trim();
            default:
                return LettersAndDigits(value);
        }
    }

    /// <summary>
    /// <paramref name="value"/>, then the other ways the same number may have been typed when it was recorded, for a lookup to
    /// try: a token is of the number as typed, and a SID is typed with or without its state's letters and its leading zeros.
    /// </summary>
    public static IReadOnlyList<string> Spellings(AuditIdentifier identifier, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (identifier != AuditIdentifier.StateIdNumber)
            return [value];

        var typed = LettersAndDigits(value);
        var letters = typed.Length > 2 && char.IsAsciiLetter(typed[0]) && char.IsAsciiLetter(typed[1]) ? typed[..2] : "";
        var number = typed[letters.Length..].TrimStart('0');
        if (number.Length == 0 || !number.All(char.IsAsciiDigit))
            return [value];
        // Eight digits and the letters TX are Texas's own way to write one; in another state they find nothing more.
        var state = letters.Length > 0 ? letters : "TX";
        var full = number.PadLeft(8, '0');
        return new[] { value, number, full, state + number, state + full }.DistinctBy(v => Normalize(identifier, v)).ToList();
    }

    /// <summary>A token as it is written, from the id of the key that made it and the HMAC it made.</summary>
    public static string Format(Guid keyId, ReadOnlySpan<byte> mac)
    {
        if (mac.Length < DigestBytes)
            throw new ArgumentException($"A token keeps {DigestBytes} bytes of its HMAC.", nameof(mac));

        var builder = new StringBuilder(Prefix.Length + KeyTagLength + 1 + DigestBytes * 2);
        builder.Append(Prefix);
        builder.Append(KeyTag(keyId));
        builder.Append('-');
        Letters(builder, mac[..DigestBytes]);
        return builder.ToString();
    }

    /// <summary>The eight letters that name a key in its tokens: four bytes of its id.</summary>
    public static string KeyTag(Guid keyId)
    {
        var builder = new StringBuilder(KeyTagLength);
        Letters(builder, Convert.FromHexString(keyId.ToString("N").AsSpan(0, KeyTagLength)));
        return builder.ToString();
    }

    /// <summary>The key letters of a token, or null when <paramref name="token"/> is not one.</summary>
    public static string? KeyTagOf(string? token) => IsToken(token) ? token!.Substring(Prefix.Length, KeyTagLength) : null;

    private static void Letters(StringBuilder builder, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            builder.Append(Alphabet[b >> 4]);
            builder.Append(Alphabet[b & 0x0F]);
        }
    }

    // Any decimal digit (full-width, Arabic-Indic) as its ASCII digit, as the typed-text scrub reads it.
    private static string Digits(string value) => string.Concat(value
        .Where(char.IsDigit)
        .Select(c => (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c))));

    private static string LettersAndDigits(string value)
    {
        var kept = string.Concat(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant));
        return kept.Length > 0 ? kept : value.Trim();
    }
}

/// <summary>
/// The kinds of identifier an investigator may look up in the audit log (roadmap 1.4 PR 6b2): every kind the identifier key
/// tokenizes, never <see cref="AuditIdentifier.None"/> nor <see cref="AuditIdentifier.UserName"/> (whose tokens are made with a
/// key of their own, which no lookup holds). A kind is named as the enumeration names it (<c>SocialSecurityNumber</c>,
/// <c>DateOfBirth</c>), in any letter case, never by its number.
/// </summary>
public static class AuditIdentifierLookups
{
    /// <summary>The kinds a lookup takes, in the order they are offered.</summary>
    public static readonly IReadOnlyList<AuditIdentifier> Kinds =
    [
        AuditIdentifier.SocialSecurityNumber, AuditIdentifier.DriversLicenseNumber, AuditIdentifier.StateIdNumber,
        AuditIdentifier.FbiNumber, AuditIdentifier.MiscellaneousNumber, AuditIdentifier.DateOfBirth, AuditIdentifier.Phone,
        AuditIdentifier.Email, AuditIdentifier.PlateNumber, AuditIdentifier.SerialNumber, AuditIdentifier.CourtDocumentNumber,
        AuditIdentifier.SearchTerm, AuditIdentifier.OrganizationIdentifier,
    ];

    /// <summary>The longest identifier a lookup takes.</summary>
    public const int MaxLength = 100;

    private static readonly Dictionary<string, AuditIdentifier> ByName =
        Kinds.ToDictionary(kind => kind.ToString(), kind => kind, StringComparer.OrdinalIgnoreCase);

    /// <summary>The kind <paramref name="name"/> names, when it is one a lookup takes.</summary>
    public static bool TryParseKind(string? name, out AuditIdentifier kind) =>
        ByName.TryGetValue(name?.Trim() ?? string.Empty, out kind);
}

/// <summary>
/// What an investigator's search of the audit trail by an identifier uses (roadmap 1.4 PR 6, <c>IdentifierToken</c>): the
/// identifier's token under every identifier key this host can read, so a row made with any of them is found. It holds the
/// identifier key alone. A user name typed at sign-in is tokenized with a key of its own, which no lookup holds: such a
/// name is often a password typed in the wrong box, and with the key anyone holding a row could test guesses at it at the
/// speed of an HMAC. The lookup refuses <see cref="AuditIdentifier.UserName"/>.
/// </summary>
public interface IAuditIdentifierTokenLookup
{
    /// <summary>
    /// The tokens <paramref name="value"/> has under each readable identifier key, the current key's first, then those of its other
    /// <see cref="AuditIdentifierTokens.Spellings"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="identifier"/> is <see cref="AuditIdentifier.UserName"/>.</exception>
    Task<IReadOnlyList<string>> TokensForAsync(AuditIdentifier identifier, string value, CancellationToken cancellationToken);
}

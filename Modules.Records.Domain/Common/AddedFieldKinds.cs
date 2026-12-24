using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The kinds of answer a field an agency adds can take (roadmap 4.11, D3). A closed list, each one something the application can
/// check, mask and search: none is free writing, which could hold a name that a court order would have to find.
/// </summary>
public enum AddedFieldKind
{
    YesNo,
    Number,
    Date,
    IpAddress,
    ReferenceNumber,
}

/// <summary>An answer in the form it is stored: one of the four is given, by its kind.</summary>
public sealed record AddedFieldValue(bool? YesNo = null, decimal? Number = null, DateOnly? Date = null, string? Text = null)
{
    /// <summary>The stored form in writing, the same whatever way it was typed: <c>Yes</c>, <c>12.5</c>, <c>2026-12-24</c>, <c>2001:db8::1</c>.</summary>
    public override string ToString() => this switch
    {
        { YesNo: { } yes } => yes ? "Yes" : "No",
        { Number: { } number } => number.ToString("0.####", CultureInfo.InvariantCulture),
        { Date: { } date } => date.ToString(AddedFieldKinds.DateFormat, CultureInfo.InvariantCulture),
        _ => Text ?? string.Empty,
    };
}

/// <summary>
/// What was typed, read: <paramref name="Value"/> when it is an answer, <paramref name="Problem"/> (in words for whoever typed it)
/// when it is not, and neither when nothing was typed. The problem never repeats what was typed.
/// </summary>
public readonly record struct AddedFieldReading(AddedFieldValue? Value, string? Problem);

/// <summary>Reads what was typed into a field of each kind (roadmap 4.11, D3): the check, and the one form it is stored in.</summary>
public static class AddedFieldKinds
{
    public const string DateFormat = "yyyy-MM-dd";
    public const int ReferenceNumberMaxLength = 50;

    /// <summary>The most digits of a number, and the most of them after the point.</summary>
    public const int NumberMaxDigits = 15;
    public const int NumberMaxDecimals = 4;

    private const string NotAnAddress = "Enter an IP address, such as 203.0.113.5 or 2001:db8::1.";

    /// <summary>What people read for the kind.</summary>
    public static string Label(AddedFieldKind kind) => kind switch
    {
        AddedFieldKind.YesNo => "Yes or no",
        AddedFieldKind.Number => "Number",
        AddedFieldKind.Date => "Date",
        AddedFieldKind.IpAddress => "IP address",
        AddedFieldKind.ReferenceNumber => "Reference number",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of answer."),
    };

    /// <summary>
    /// What <paramref name="typed"/> is as an answer of the kind. A yes or no comes as <c>yes</c> or <c>no</c> and a date as
    /// <c>yyyy-MM-dd</c>, which the screens send whatever way the person entered it. Spaces around it do not count.
    /// </summary>
    public static AddedFieldReading Read(AddedFieldKind kind, string? typed)
    {
        var text = typed?.Trim();
        if (string.IsNullOrEmpty(text))
            return default;
        return kind switch
        {
            AddedFieldKind.YesNo => ReadYesNo(text),
            AddedFieldKind.Number => ReadNumber(text),
            AddedFieldKind.Date => ReadDate(text),
            AddedFieldKind.IpAddress => ReadIpAddress(text),
            AddedFieldKind.ReferenceNumber => ReadReferenceNumber(text),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of answer."),
        };
    }

    private static AddedFieldReading Is(AddedFieldValue value) => new(value, null);

    private static AddedFieldReading Refused(string problem) => new(null, problem);

    private static AddedFieldReading ReadYesNo(string text) =>
        text.Equals("yes", StringComparison.OrdinalIgnoreCase) ? Is(new(YesNo: true))
        : text.Equals("no", StringComparison.OrdinalIgnoreCase) ? Is(new(YesNo: false))
        : Refused("Answer yes or no.");

    private static AddedFieldReading ReadNumber(string text)
    {
        var digits = text[0] == '-' ? text[1..] : text;
        var point = digits.IndexOf('.');
        var whole = (point < 0 ? digits : digits[..point]).TrimStart('0');
        var decimals = point < 0 ? "" : digits[(point + 1)..];
        if (!digits.Any(char.IsAsciiDigit) || !whole.All(char.IsAsciiDigit) || !decimals.All(char.IsAsciiDigit))
            return Refused("Enter a number, such as 12 or 12.5, without commas, spaces or units.");
        if (decimals.Length > NumberMaxDecimals)
            return Refused($"Enter at most {NumberMaxDecimals} digits after the point.");
        if (whole.Length + decimals.Length > NumberMaxDigits)
            return Refused($"Enter at most {NumberMaxDigits} digits.");
        var number = decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        // Minus nothing is nothing.
        return Is(new(Number: number == 0 ? 0m : number));
    }

    private static AddedFieldReading ReadDate(string text) =>
        // A year before 1900 is a date typed short (0026), as everywhere else in the application.
        DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year >= 1900
            ? Is(new(Date: date))
            : Refused("Enter a date from 1900 on.");

    private static AddedFieldReading ReadReferenceNumber(string text)
    {
        if (text.Any(char.IsWhiteSpace))
            return Refused("Leave out the spaces: a reference number has none.");
        if (text.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '/' or '.')))
            return Refused("Use only letters, digits, hyphens, slashes and points.");
        if (!text.Any(char.IsAsciiDigit))
            return Refused("A reference number has at least one digit.");
        return text.Length > ReferenceNumberMaxLength
            ? Refused($"A reference number is at most {ReferenceNumberMaxLength} characters.")
            : Is(new(Text: text));
    }

    /// <summary>
    /// One address, written in full, in one form: IPv6 in its shortest lower-case form, and an IPv4 address written inside an IPv6
    /// one (<c>::ffff:203.0.113.5</c>) as IPv4, so a search finds it however it was typed. What reads as another address than it
    /// looks (<c>10.1</c> is 10.0.0.1, <c>010.0.0.1</c> may be 8.0.0.1) and what is more than an address (a port, a zone, a range)
    /// is refused with what to leave out.
    /// </summary>
    private static AddedFieldReading ReadIpAddress(string text)
    {
        if (Address(text) is { } address)
            return Is(new(Text: address));

        // More than an address: said only where the rest of it is one.
        if (text.IndexOf('%') is > 0 and var zone && Address(text[..zone]) is not null)
            return Refused("Leave out the % and what follows it: that part names a network card, not the address.");
        if (text.IndexOfAny(['/', '-']) is > 0 and var range && Address(text[..range].TrimEnd()) is not null)
            return Refused($"Enter one address, not a range: leave out the {text[range]} and what follows it.");
        if (text[0] == '[' && text.IndexOf(']') is > 0 and var bracket && Address(text[1..bracket]) is not null)
            return Refused("Leave out the brackets, and the port after them.");
        if (text.IndexOf(':') is > 0 and var port && text.LastIndexOf(':') == port && Address(text[..port]) is not null)
            return Refused("Leave out the port: the colon and the number after it.");

        return Refused(text.All(c => char.IsAsciiDigit(c) || c == '.') ? WhatIsWrongWithIpv4(text) : NotAnAddress);
    }

    /// <summary>The address in the form it is stored, or null for anything that is not one address written in full.</summary>
    private static string? Address(string text)
    {
        if (!text.Contains(':'))
            return IsIpv4(text) ? text : null;

        // The framework's reader also takes a zone, a port and short IPv4 forms, so only what an IPv6 address is written with reaches it.
        if (text.Any(c => !char.IsAsciiHexDigit(c) && c is not (':' or '.')))
            return null;
        if (text.Contains('.') && !IsIpv4(text[(text.LastIndexOf(':') + 1)..]))
            return null;
        if (!IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetworkV6)
            return null;
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    private static bool IsIpv4(string text) =>
        text.Split('.') is { Length: 4 } parts && parts.All(p =>
            p.Length is >= 1 and <= 3 && p.All(char.IsAsciiDigit) && (p.Length == 1 || p[0] != '0')
            && int.Parse(p, CultureInfo.InvariantCulture) <= 255);

    private static string WhatIsWrongWithIpv4(string text)
    {
        var parts = text.Split('.');
        if (parts.Length != 4 || parts.Any(p => p.Length == 0))
            return "Enter all four numbers of the address, such as 203.0.113.5.";
        return parts.Any(p => p.Length > 1 && p[0] == '0')
            ? "Leave out the zeros at the front of a number: 010 can be read two ways."
            : "Each of the four numbers is from 0 to 255.";
    }
}

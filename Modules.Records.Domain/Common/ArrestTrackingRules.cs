using System.Text.RegularExpressions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// How an agency's state names and forms the numbers that follow an arrest to the jail, the state's criminal history file,
/// the prosecutor and the court (post-MVP item 5; <see cref="StateProfile.ArrestTracking"/>). Each <c>Read</c> takes what a
/// person typed, drops spaces and hyphens where the state's number has none, and gives the number as it is stored, or
/// refuses it saying what is wrong. Blank is null: no number.
/// </summary>
public abstract partial class ArrestTrackingRules
{
    public const int MaxBookingNumberLength = 30;
    public const int MaxNumberLength = 20;
    public const int MaxStateIdLength = 20;
    public const int MaxSuffixLength = 10;

    public const string BookingNumberCode = "arrest.tracking.booking-number";
    public const string NumberCode = "arrest.tracking.number";
    public const string StateIdCode = "arrest.tracking.state-id";
    public const string SuffixCode = "arrest.tracking.suffix";

    public static ArrestTrackingRules Texas { get; } = new TexasRules();

    /// <summary>For a state whose formats are not on file: plain names, letters, digits and hyphens.</summary>
    public static ArrestTrackingRules General { get; } = new GeneralRules();

    /// <summary>What the arrest's tracking number is called, in full.</summary>
    public abstract string NumberLabel { get; }

    /// <summary>Its short name, for a column or a print.</summary>
    public abstract string ShortNumberLabel { get; }

    /// <summary>What a charge's number within it is called, in full.</summary>
    public abstract string SuffixLabel { get; }

    public abstract string ShortSuffixLabel { get; }

    public string StateIdLabel => "State ID number (SID)";

    /// <summary>What each number looks like and where it is read, for the person typing it; null where no format is on file.</summary>
    public abstract string? NumberHint { get; }
    public abstract string? StateIdHint { get; }
    public abstract string? SuffixHint { get; }

    public abstract string? ReadNumber(string? typed);
    public abstract string? ReadStateId(string? typed);
    public abstract string? ReadSuffix(string? typed);

    /// <summary>A stored or typed number without its spaces and hyphens, in capitals: what a search compares; null for none.</summary>
    public static string? SearchForm(string? number) => Compact(number);

    /// <summary>
    /// The state ID number a search box's words may be, as <see cref="SearchForm"/> gives a stored one; null when they cannot be
    /// one. Never a refusal: the words may be any other number.
    /// </summary>
    public virtual string? StateIdSearchForm(string? typed) => Compact(typed);

    /// <summary>The jail's own number, whatever its form: letters, digits, spaces, hyphens, slashes and periods.</summary>
    public string? ReadBookingNumber(string? typed) => Plain(
        typed, MaxBookingNumberLength, BookingNumberForm(), BookingNumberCode, "The booking number", "letters, digits, spaces, hyphens, slashes and periods");

    private static string? Plain(string? typed, int maxLength, Regex form, string code, string what, string allowed)
    {
        var text = typed?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > maxLength)
            throw new DomainException(code, $"{what} has at most {maxLength} characters.");
        if (!form.IsMatch(text))
            throw new DomainException(code, $"{what} takes only {allowed}.");
        return text;
    }

    private static string? Compact(string? typed)
    {
        var text = new string((typed ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex("^[A-Za-z0-9 ./-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BookingNumberForm();

    [GeneratedRegex("^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex GeneralForm();

    [GeneratedRegex("^[0-9]{9}[0-9X]$", RegexOptions.CultureInvariant)]
    private static partial Regex TexasNumberForm();

    [GeneratedRegex("^[0-9]{1,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex TexasStateIdForm();

    [GeneratedRegex("^[A-Z][0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex TexasSuffixForm();

    /// <summary>
    /// The Texas DPS formats, from its CCH Data Dictionary 1.8 (7 January 2026) and its "TRN Generation" page, read
    /// 22 December 2026.
    /// </summary>
    private sealed class TexasRules : ArrestTrackingRules
    {
        public override string NumberLabel => "Tracking number (TRN)";
        public override string ShortNumberLabel => "TRN";
        public override string SuffixLabel => "Charge suffix (TRS)";
        public override string ShortSuffixLabel => "TRS";
        public override string? NumberHint => "Nine digits and a check digit, from the Livescan receipt or the CR-43.";
        public override string? StateIdHint => "Up to eight digits, from the DPS return.";
        public override string? SuffixHint => "The letter A and three digits: A001 for the first charge.";

        public override string? ReadNumber(string? typed)
        {
            if (Compact(typed) is not { } text)
                return null;
            if (!TexasNumberForm().IsMatch(text))
                throw new DomainException(NumberCode, "A TRN is ten characters: nine digits, then a digit or the letter X.");
            // Ten zeros pass the check, and are a placeholder.
            if (!HasCheckDigit(text) || text.All(c => c == '0'))
                throw new DomainException(NumberCode, "That TRN's last character doesn't match its other digits, so one of them is mistyped. Check it against the Livescan receipt or the CR-43.");
            return text;
        }

        public override string? ReadStateId(string? typed)
        {
            if (Compact(typed) is not { } text)
                return null;
            // Printed with the state's prefix on some returns; the stored number is DPS's own eight digits.
            if (text.StartsWith("TX", StringComparison.Ordinal))
                text = text[2..];
            if (!TexasStateIdForm().IsMatch(text) || text.All(c => c == '0'))
                throw new DomainException(StateIdCode, "A Texas SID is up to eight digits.");
            return text.PadLeft(8, '0');
        }

        public override string? StateIdSearchForm(string? typed)
        {
            var text = Compact(typed) ?? string.Empty;
            if (text.StartsWith("TX", StringComparison.Ordinal))
                text = text[2..];
            return TexasStateIdForm().IsMatch(text) ? text.PadLeft(8, '0') : null;
        }

        public override string? ReadSuffix(string? typed)
        {
            if (Compact(typed) is not { } text)
                return null;
            if (TexasSuffixForm().IsMatch(text) && text[0] is 'C' or 'D')
                throw new DomainException(SuffixCode, $"{text} is a suffix the prosecutor gives a charge added later. An arrest's own start with A.");
            if (!TexasSuffixForm().IsMatch(text) || text[0] != 'A' || text == "A000")
                throw new DomainException(SuffixCode, "A TRS is the letter A and three digits, from A001.");
            return text;
        }

        /// <summary>Modulus 11: the digits weighted 10 down to 2, plus the check digit (X is ten), divide by 11.</summary>
        private static bool HasCheckDigit(string number)
        {
            var sum = number[9] == 'X' ? 10 : number[9] - '0';
            for (var i = 0; i < 9; i++)
                sum += (number[i] - '0') * (10 - i);
            return sum % 11 == 0;
        }
    }

    private sealed class GeneralRules : ArrestTrackingRules
    {
        private const string Allowed = "letters, digits and hyphens";

        public override string NumberLabel => "State tracking number";
        public override string ShortNumberLabel => "Tracking number";
        public override string SuffixLabel => "Charge tracking number";
        public override string ShortSuffixLabel => "Charge tracking";
        public override string? NumberHint => null;
        public override string? StateIdHint => null;
        public override string? SuffixHint => null;

        public override string? ReadNumber(string? typed) =>
            Plain(typed, MaxNumberLength, GeneralForm(), NumberCode, "The state tracking number", Allowed);

        public override string? ReadStateId(string? typed) =>
            Plain(typed, MaxStateIdLength, GeneralForm(), StateIdCode, "The state ID number", Allowed);

        public override string? ReadSuffix(string? typed) =>
            Plain(typed, MaxSuffixLength, GeneralForm(), SuffixCode, "A charge tracking number", Allowed);
    }
}

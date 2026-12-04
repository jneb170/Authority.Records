using System.Globalization;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// A NIBRS age (DE 26 Age of Victim, DE 37 Age of Offender) as it is reported: an exact age
/// ("34"), a range ("2530"), unknown ("00"), over 98 ("99") or, for victims only, the infant codes
/// NN (under 24 hours), NB (1 to 6 days) and BB (7 to 364 days). Stored as the reported text so
/// the export writes exactly what the officer entered.
/// </summary>
public sealed record NibrsAge
{
    public const string Unknown = "00";
    public const string OverNinetyEight = "99";
    public const string UnderOneDay = "NN";
    public const string OneToSixDays = "NB";
    public const string SevenTo364Days = "BB";

    private static readonly IReadOnlySet<string> InfantCodes = new HashSet<string> { UnderOneDay, OneToSixDays, SevenTo364Days };

    /// <summary>
    /// DE 26 and DE 37's coded values, beside an age in years (01 to 98) or a range of two ages, the younger first, from
    /// 01 up to 99 (2530).
    /// The infant codes (<see cref="VictimOnlyCodes"/>) are for a victim only.
    /// </summary>
    public static readonly NibrsCodeList Codes = new("DE 26/37", "Age",
    [
        new(UnderOneDay, "Under 24 Hours"),
        new(OneToSixDays, "1-6 Days Old"),
        new(SevenTo364Days, "7-364 Days Old"),
        new(OverNinetyEight, "Over 98 Years Old"),
        new(Unknown, "Unknown"),
    ]);

    /// <summary>The age codes a victim may take and an offender may not: NN, NB and BB.</summary>
    public static IReadOnlySet<string> VictimOnlyCodes => InfantCodes;

    private NibrsAge(string value, int? low, int? high)
    {
        Value = value;
        Low = low;
        High = high;
    }

    /// <summary>The reported text: two characters, or four for a range.</summary>
    public string Value { get; }

    /// <summary>Youngest age in years; 0 for an infant code; null when unknown.</summary>
    public int? Low { get; }

    /// <summary>Oldest age in years; the same as <see cref="Low"/> unless a range; null when unknown.</summary>
    public int? High { get; }

    public bool IsUnknown => Value == Unknown;
    public bool IsRange => Value.Length == 4;
    public bool IsInfant => InfantCodes.Contains(Value);

    /// <summary>
    /// The age the FBI stores: the exact age, or for a range the average with the decimal
    /// truncated. Null when unknown.
    /// </summary>
    public int? Years => Low is { } low && High is { } high ? (low + high) / 2 : null;

    /// <summary>Every known value is under 18; false when unknown.</summary>
    public bool IsJuvenile => High is < 18;

    public override string ToString() => Value;

    /// <summary>
    /// Parses a reported age. Infant codes are accepted only when <paramref name="allowInfantCodes"/>
    /// (victims). Returns false with a message for anything the FBI would reject (errors 404, 408,
    /// 409, 410, 422 and their offender equivalents).
    /// </summary>
    public static bool TryParse(string? text, bool allowInfantCodes, out NibrsAge? age, out string? error)
    {
        age = null;
        error = null;
        var value = text?.Trim().ToUpperInvariant() ?? string.Empty;

        if (value.Length == 2 && InfantCodes.Contains(value))
        {
            if (!allowInfantCodes)
            {
                error = "Use an age in years for an offender; NN, NB and BB are for victims only.";
                return false;
            }

            age = new NibrsAge(value, 0, 0);
            return true;
        }

        if (value.Length == 2 && TryYears(value, out var years))
        {
            age = years == 0 ? new NibrsAge(Unknown, null, null) : new NibrsAge(value, years, years);
            return true;
        }

        if (value.Length == 4 && TryYears(value[..2], out var low) && TryYears(value[2..], out var high))
        {
            if (low == 0)
            {
                error = "An age range can't start at 00 (unknown).";
                return false;
            }

            if (low >= high)
            {
                error = "The first age in a range must be younger than the second, for example 2530.";
                return false;
            }

            age = new NibrsAge(value, low, high);
            return true;
        }

        error = "Enter an age in years (01 to 98, 99 for over 98, 00 for unknown), a range such as 2530"
            + (allowInfantCodes ? ", or NN, NB or BB for an infant." : ".");
        return false;
    }

    public static NibrsAge Parse(string text, bool allowInfantCodes) =>
        TryParse(text, allowInfantCodes, out var age, out var error)
            ? age!
            : throw new FormatException(error);

    /// <summary>
    /// The age on <paramref name="onDate"/> of someone born on <paramref name="dateOfBirth"/>, as
    /// NIBRS reports it. Null when the date of birth is after the date.
    /// </summary>
    public static NibrsAge? FromDateOfBirth(DateTime dateOfBirth, DateTime onDate, bool allowInfantCodes)
    {
        var dob = dateOfBirth.Date;
        var on = onDate.Date;
        if (dob > on)
            return null;

        var years = on.Year - dob.Year;
        if (dob.AddYears(years) > on)
            years--;

        if (years == 0)
        {
            if (!allowInfantCodes)
                return null;

            var days = (on - dob).Days;
            return new NibrsAge(days == 0 ? UnderOneDay : days <= 6 ? OneToSixDays : SevenTo364Days, 0, 0);
        }

        return years > 98
            ? new NibrsAge(OverNinetyEight, 99, 99)
            : new NibrsAge(years.ToString("00", CultureInfo.InvariantCulture), years, years);
    }

    private static bool TryYears(string text, out int years) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out years) && years is >= 0 and <= 99;
}

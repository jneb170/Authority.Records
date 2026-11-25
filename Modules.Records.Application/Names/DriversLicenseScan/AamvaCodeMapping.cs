namespace Modules.Records.Application.Names.DriversLicenseScan;

/// <summary>
/// Converts the ANSI D-20 codes on an AAMVA card to the NCIC codes the agency's descriptor
/// picklists hold (<c>PicklistDefaults</c>, the <c>ncic-cjis</c> skill). Explicit tables, no
/// fallback: a code with no clear NCIC equivalent maps to null, so the field is left for the
/// user rather than guessed. "Unknown" and "not specified" on the card also map to null: the
/// card saying it doesn't know is no reason to record Unknown for the person.
/// </summary>
public static class AamvaCodeMapping
{
    /// <summary>DBC: 1 male, 2 female, 9 not specified; older cards used M and F.</summary>
    public static string? Sex(string? cardCode) => cardCode?.Trim().ToUpperInvariant() switch
    {
        "1" or "M" => "M",
        "2" or "F" => "F",
        _ => null
    };

    /// <summary>
    /// DAY. D-20 and NCIC share BLK, BLU, BRO, GRY, GRN, HAZ, MAR and PNK. D-20 DIC
    /// (dichromatic, two colours) is NCIC MUL (multicoloured). UNK is left empty.
    /// </summary>
    public static string? EyeColor(string? cardCode) => cardCode?.Trim().ToUpperInvariant() switch
    {
        "BLK" or "BLU" or "BRO" or "GRY" or "GRN" or "HAZ" or "MAR" or "PNK" => cardCode.Trim().ToUpperInvariant(),
        "DIC" => "MUL",
        _ => null
    };

    /// <summary>
    /// DAZ. D-20 and NCIC share BLK, BLN, BRO, GRY, RED, SDY and WHI. D-20 BAL (bald) is NCIC XXX,
    /// "unknown or completely bald". UNK is left empty.
    /// </summary>
    public static string? HairColor(string? cardCode) => cardCode?.Trim().ToUpperInvariant() switch
    {
        "BLK" or "BLN" or "BRO" or "GRY" or "RED" or "SDY" or "WHI" => cardCode.Trim().ToUpperInvariant(),
        "BAL" => "XXX",
        _ => null
    };

    /// <summary>
    /// DCL (optional and rarely present). AI, BK and W are NCIC I, B and W. AP (Asian or Pacific
    /// Islander) is two NCIC races, A and P, so it is left empty. H and O are ethnicity, not
    /// race (see <see cref="Ethnicity"/>).
    /// </summary>
    public static string? Race(string? cardCode) => cardCode?.Trim().ToUpperInvariant() switch
    {
        "AI" => "I",
        "BK" => "B",
        "W" => "W",
        _ => null
    };

    /// <summary>DCL H (Hispanic origin) is NCIC ethnicity H; O (non-Hispanic) is N.</summary>
    public static string? Ethnicity(string? cardCode) => cardCode?.Trim().ToUpperInvariant() switch
    {
        "H" => "H",
        "O" => "N",
        _ => null
    };

    /// <summary>
    /// DCU (DAE on version 1 cards): JR, SR, and generation as roman numerals or 1ST to 9TH. The
    /// ordinal forms are the same generations, so 2ND is II; 1ST stays 1ST, which matches nothing
    /// in the default list and is left empty.
    /// </summary>
    public static string? Suffix(string? cardCode)
    {
        var code = cardCode?.Trim().TrimEnd('.').ToUpperInvariant();
        return code switch
        {
            null or "" => null,
            "2ND" => "II",
            "3RD" => "III",
            "4TH" => "IV",
            "5TH" => "V",
            "6TH" => "VI",
            "7TH" => "VII",
            "8TH" => "VIII",
            "9TH" => "IX",
            _ => code
        };
    }
}

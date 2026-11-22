namespace Modules.Records.Domain.Matching;

/// <summary>
/// The evidence catalogue for name matching. Strengths follow the signal table in the
/// rms-data-entry skill (references/master-indices.md); points rank candidates, so the
/// strongest single signal dominates and weaker ones add a little.
/// </summary>
public static class NameMatchEvidence
{
    // Identifiers
    public static readonly MatchEvidence SameFbiNumber =
        new("FBI_NUMBER", MatchStrength.Definitive, 100, "Same FBI number (fingerprint-backed)");
    public static readonly MatchEvidence SameDriversLicense =
        new("DL_NUMBER_STATE", MatchStrength.VeryStrong, 80, "Same driver licence number and state");
    public static readonly MatchEvidence SameDriversLicenseStateUnknown =
        new("DL_NUMBER", MatchStrength.Moderate, 40, "Same driver licence number; the issuing state is missing on one record");
    public static readonly MatchEvidence SameSocialSecurityNumber =
        new("SSN", MatchStrength.Strong, 60, "Same Social Security Number (shared and stolen numbers exist; never proof on its own)");

    // Person name and date of birth
    public static readonly MatchEvidence SameNameAndDateOfBirth =
        new("NAME_DOB", MatchStrength.Strong, 60, "Same last name, first name and date of birth");
    public static readonly MatchEvidence SoundAlikeNameAndDateOfBirth =
        new("PHONETIC_NAME_DOB", MatchStrength.Moderate, 40, "Names sound alike and the date of birth is the same");
    public static readonly MatchEvidence SameNameDateOfBirthOneDigit =
        new("NAME_DOB_ONE_DIGIT", MatchStrength.Moderate, 40, "Same name; date of birth differs by one digit");
    public static readonly MatchEvidence SameNameDateOfBirthTransposed =
        new("NAME_DOB_TRANSPOSED", MatchStrength.Moderate, 40, "Same name; date of birth has two digits transposed");
    public static readonly MatchEvidence SameNameDateOfBirthDayMonthSwapped =
        new("NAME_DOB_DAY_MONTH_SWAPPED", MatchStrength.Moderate, 40, "Same name; date of birth has the day and month swapped");
    public static readonly MatchEvidence SameNameNoDateOfBirth =
        new("NAME_ONLY", MatchStrength.Supporting, 10, "Same last and first name; no date of birth on both records to compare");
    public static readonly MatchEvidence SameLastNameAndDateOfBirth =
        new("LAST_NAME_DOB", MatchStrength.Moderate, 30, "Same last name and date of birth; no first name entered to compare");
    public static readonly MatchEvidence SameLastNameOnly =
        new("LAST_NAME_ONLY", MatchStrength.Supporting, 5, "Same last name; no first name entered to compare");
    public static readonly MatchEvidence NamesSwapped =
        new("NAME_SWAPPED", MatchStrength.Supporting, 15, "First and last names are swapped");

    // Business names
    public static readonly MatchEvidence SameBusinessName =
        new("BUSINESS_NAME", MatchStrength.Moderate, 40, "Same business name");
    public static readonly MatchEvidence SoundAlikeBusinessName =
        new("PHONETIC_BUSINESS_NAME", MatchStrength.Supporting, 15, "Business names sound alike");

    // Contact (only counted alongside a name match)
    public static readonly MatchEvidence SameNameAndAddress =
        new("NAME_ADDRESS", MatchStrength.Supporting, 15, "Same name and the same address");
    public static readonly MatchEvidence SameNameAndPhone =
        new("NAME_PHONE", MatchStrength.Supporting, 15, "Same name and the same phone number");

    // Conflicts
    public static readonly MatchEvidence DifferentFbiNumber =
        new("FBI_NUMBER_CONFLICT", MatchStrength.Conflict, -60, "Different FBI numbers");
    public static readonly MatchEvidence DifferentDateOfBirth =
        new("DOB_CONFLICT", MatchStrength.Conflict, -30, "Dates of birth differ");
    public static readonly MatchEvidence DifferentSex =
        new("SEX_CONFLICT", MatchStrength.Conflict, -20, "Sex differs");

    public static IReadOnlyList<MatchEvidence> All { get; } =
    [
        SameFbiNumber, SameDriversLicense, SameDriversLicenseStateUnknown, SameSocialSecurityNumber,
        SameNameAndDateOfBirth, SoundAlikeNameAndDateOfBirth, SameNameDateOfBirthOneDigit,
        SameNameDateOfBirthTransposed, SameNameDateOfBirthDayMonthSwapped, SameNameNoDateOfBirth,
        SameLastNameAndDateOfBirth, SameLastNameOnly, NamesSwapped, SameBusinessName, SoundAlikeBusinessName, SameNameAndAddress, SameNameAndPhone,
        DifferentFbiNumber, DifferentDateOfBirth, DifferentSex
    ];
}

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
    public static readonly MatchEvidence SameStateId =
        new("SID", MatchStrength.Definitive, 100, "Same state identification number from the same state (fingerprint-backed)");
    public static readonly MatchEvidence SameStateIdIssuerUnknown =
        new("SID_NUMBER", MatchStrength.VeryStrong, 80, "Same state identification number; the issuing state is missing on one record");

    // Person name and date of birth
    public static readonly MatchEvidence SameNameAndDateOfBirth =
        new("NAME_DOB", MatchStrength.Strong, 60, "Same last name, first name and date of birth");
    public static readonly MatchEvidence NicknameAndDateOfBirth =
        new("NICKNAME_DOB", MatchStrength.Moderate, 40, "Same last name, the first names are nickname equivalents, and the date of birth is the same");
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

    // Organization names (a name of type Business; roadmap 1.13, D9). The codes keep the word BUSINESS they were made with.
    public static readonly MatchEvidence SameBusinessName =
        new("BUSINESS_NAME", MatchStrength.Moderate, 40, "Same organization name (a chain's places share one)");
    public static readonly MatchEvidence SoundAlikeBusinessName =
        new("PHONETIC_BUSINESS_NAME", MatchStrength.Supporting, 15, "Organization names sound alike");
    public static readonly MatchEvidence SameOrganizationAtPremises =
        new("ORG_NAME_PREMISES", MatchStrength.Strong, 60, "Same organization name at the same premises");

    // Organization identifiers (D8, D9). A company-wide number (federal employer identification number, state taxpayer
    // number) is shared by every place of a chain, so only the premises make it strong; a per-place number (sales tax
    // permit, business license) is moderate.
    public static readonly MatchEvidence SameOrganizationIdentifier =
        new("ORG_ID", MatchStrength.Moderate, 40, "Same federal employer identification number or state taxpayer number (a chain's places share one)");
    public static readonly MatchEvidence SameOrganizationIdentifierAtPremises =
        new("ORG_ID_PREMISES", MatchStrength.Strong, 60, "Same federal employer identification number or state taxpayer number at the same premises");
    public static readonly MatchEvidence SamePlaceIdentifier =
        new("ORG_PLACE_ID", MatchStrength.Moderate, 40, "Same sales tax permit or license number from the same issuer");

    // Contact (only counted alongside a name match)
    public static readonly MatchEvidence SameNameAndAddress =
        new("NAME_ADDRESS", MatchStrength.Supporting, 15, "Same name and the same address");
    public static readonly MatchEvidence SameNameAndPhone =
        new("NAME_PHONE", MatchStrength.Supporting, 15, "Same name and the same phone number");

    // Notes: say which of a record's values matched. No points of their own.
    public static readonly MatchEvidence MatchedOnAlias =
        new("ALIAS", MatchStrength.Supporting, 0, "The name that matched is an alias or prior name on one of the records");
    public static readonly MatchEvidence MatchedOnOtherDateOfBirth =
        new("OTHER_DOB", MatchStrength.Supporting, 0, "The date of birth that matched is another date of birth on one of the records");

    // Conflicts
    public static readonly MatchEvidence DifferentFbiNumber =
        new("FBI_NUMBER_CONFLICT", MatchStrength.Conflict, -60, "Different FBI numbers");
    public static readonly MatchEvidence DifferentStateId =
        new("SID_CONFLICT", MatchStrength.Conflict, -60, "Different state identification numbers from the same state");
    public static readonly MatchEvidence DifferentDateOfBirth =
        new("DOB_CONFLICT", MatchStrength.Conflict, -30, "Dates of birth differ");
    public static readonly MatchEvidence DifferentSex =
        new("SEX_CONFLICT", MatchStrength.Conflict, -20, "Sex differs");
    public static readonly MatchEvidence DifferentOrganizationIdentifier =
        new("ORG_ID_CONFLICT", MatchStrength.Conflict, -30, "Different federal employer identification numbers, or different state taxpayer numbers from the same state");

    public static IReadOnlyList<MatchEvidence> All { get; } =
    [
        SameFbiNumber, SameDriversLicense, SameDriversLicenseStateUnknown, SameSocialSecurityNumber,
        SameStateId, SameStateIdIssuerUnknown,
        SameNameAndDateOfBirth, NicknameAndDateOfBirth, SoundAlikeNameAndDateOfBirth, SameNameDateOfBirthOneDigit,
        SameNameDateOfBirthTransposed, SameNameDateOfBirthDayMonthSwapped, SameNameNoDateOfBirth,
        SameLastNameAndDateOfBirth, SameLastNameOnly, NamesSwapped, SameBusinessName, SoundAlikeBusinessName,
        SameOrganizationAtPremises, SameOrganizationIdentifier, SameOrganizationIdentifierAtPremises, SamePlaceIdentifier,
        SameNameAndAddress, SameNameAndPhone,
        MatchedOnAlias, MatchedOnOtherDateOfBirth,
        DifferentFbiNumber, DifferentStateId, DifferentDateOfBirth, DifferentSex, DifferentOrganizationIdentifier
    ];
}

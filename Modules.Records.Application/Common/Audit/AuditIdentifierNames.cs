using System.Text.RegularExpressions;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Which request property names hold an identifier, a secret or a person's contact details (roadmap 1.4, CJIS AU-3(3)).
/// <see cref="AuditCriteria"/> masks such a property even when it carries no <c>[AuditRedact]</c>, and
/// <c>RequestAuditCoverageTests</c> requires the attribute on each, so the Token or Omit choice is made on purpose.
/// </summary>
/// <remarks>
/// What counts, and why each is masked rather than kept:
/// <list type="bullet">
/// <item>NCIC and state identifiers: SSN, driver's licence and operator licence (OLN), FBI, state id (SID), miscellaneous
/// (MNU), plate and tag numbers, VINs, serial and owner-applied numbers. Token, so "who searched this number?" can be
/// answered without the number.</item>
/// <item>Contact details: phone numbers and e-mail addresses (Token), street addresses (Omit: free text never matches
/// itself again, and the location searched for is named as a subject).</item>
/// <item>Dates of birth (Token): with a name, a date of birth identifies a person.</item>
/// <item>Secrets: passwords, keys, tokens and one-time or recovery codes, and a scanned licence's raw text (Omit).</item>
/// </list>
/// A person's name is kept: who searched for which name is the fact the audit trail exists to answer. Ids
/// (<c>AddressId</c>, <c>PhoneTypeId</c>) and states (<c>SerialNumberState</c>) do not match.
/// </remarks>
public static partial class AuditIdentifierNames
{
    /// <summary>True when a property of this name must not be written to the audit trail as it is.</summary>
    public static bool LooksLikeIdentifier(string propertyName) => Pattern().IsMatch(propertyName);

    [GeneratedRegex(
        @"(Ssn|SocialSecurity|DriversLicenseNumber|LicenseNumber|OperatorLicense|Oln\b|FbiNumber|StateIdNumber|Sid\b|" +
        @"MiscellaneousNumber|Mnu\b|PlateNumber|LicensePlate|Plate\b|TagNumber|Vin\b|VehicleIdentification|" +
        @"Serial(Number)?(AsMarked)?s?\b|OwnerApplied(Number)?(AsMarked)?s?\b|" +
        @"Phone(Number)?s?\b|E[mM]ail(Address)?(es)?s?\b|" +
        @"(^|Street|Home|Mailing|Residence|Residential|Work|Physical|Postal)Address(Line\d?|Contains)?\b|Street(Name|Number)?\b|AddressLine\d?\b|" +
        @"DateOfBirth\b|DatesOfBirth\b|BirthDate\b|Dob\b|" +
        @"Password|Passphrase|ApiKey|Secret|Token|RecoveryCode|TwoFactorCode|AuthenticatorCode|VerificationCode|Barcode)",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

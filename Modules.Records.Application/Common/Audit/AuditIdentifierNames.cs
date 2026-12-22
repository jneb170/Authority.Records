using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Which property names hold an identifier, a secret or a person's contact details (roadmap 1.4, CJIS AU-3(3)), of a
/// request and of a domain event. <see cref="AuditCriteria"/> masks such a property of a request even when it carries no
/// <c>[AuditRedact]</c>, and <c>RequestAuditCoverageTests</c> requires the attribute on each, so the Token or Omit choice is
/// made on purpose. An event cannot carry the attribute (the Domain does not know the audit trail), so a change row masks it
/// by its name alone: as the token of its kind (<see cref="KindOf"/>), or as "provided".
/// </summary>
/// <remarks>
/// What counts, and why each is masked rather than kept:
/// <list type="bullet">
/// <item>NCIC and state identifiers: SSN, driver's licence and operator licence (OLN), FBI, state id (SID), miscellaneous
/// (MNU), an agency's own number for a person (<c>LocalNumber</c>), plate and tag numbers, VINs, serial and owner-applied
/// numbers. Token, so "who searched this number?" can be answered without the number.</item>
/// <item>Contact details: phone numbers and e-mail addresses (Token), phone extensions (Omit), street addresses (Omit:
/// free text never matches itself again, and the location is named as a subject). A search's address filter
/// (<c>AddressContains</c>) is typed search text instead, kept with <c>AuditMask.FreeText</c>.</item>
/// <item>Dates of birth (Token): with a name, a date of birth identifies a person. A place of birth and a fingerprint
/// classification (Omit) do so beside it.</item>
/// <item>Secrets: passwords, keys, tokens and one-time or recovery codes, and a scanned licence's raw text (Omit).</item>
/// </list>
/// A person's name is kept: who searched for which name is the fact the audit trail exists to answer. Ids
/// (<c>AddressId</c>, <c>PhoneTypeId</c>) and states (<c>SerialNumberState</c>) do not match.
/// </remarks>
public static partial class AuditIdentifierNames
{
    /// <summary>True when a property of this name must not be written to the audit trail as it is.</summary>
    public static bool LooksLikeIdentifier(string propertyName) => Pattern().IsMatch(propertyName);

    /// <summary>
    /// The kind an event's property of this name is tokenized under in its change row, the kind the request that sets it is
    /// tokenized under too, so one token stands for one number wherever it is written; <see cref="AuditIdentifier.None"/> for
    /// a value recorded only as "provided". A name not listed is None, so a new event's identifier is masked before anyone
    /// has chosen its kind.
    /// </summary>
    public static AuditIdentifier KindOf(string propertyName) => propertyName switch
    {
        "SocialSecurityNumber" => AuditIdentifier.SocialSecurityNumber,
        "DriversLicenseNumber" => AuditIdentifier.DriversLicenseNumber,
        "FbiNumber" => AuditIdentifier.FbiNumber,
        "LocalNumber" => AuditIdentifier.MiscellaneousNumber,
        "DateOfBirth" => AuditIdentifier.DateOfBirth,
        _ when propertyName.EndsWith("Phone", StringComparison.Ordinal) => AuditIdentifier.Phone,
        _ => AuditIdentifier.None,
    };

    /// <summary>
    /// True for a search's typed text (<c>Term</c>, <c>Query</c>, a <c>…Contains</c> filter): on a Search or List
    /// request it must carry <c>[AuditRedact(AuditMask.FreeText)]</c>, because a user can type anything into it.
    /// </summary>
    public static bool LooksLikeFreeText(string propertyName) => FreeTextPattern().IsMatch(propertyName);

    // The "contains" filters not named so too: a place's name, a make or model, a city.
    [GeneratedRegex(@"^(Term|Query|SearchText|Search|Text|Keywords?|FreeText|CommonPlaceName|Make|Model|City)$|Contains$", RegexOptions.CultureInvariant)]
    private static partial Regex FreeTextPattern();

    // Case-sensitive, so "BusinessName" is not read as "ssn"; the all-caps spellings (SSN, DOB, VIN) are listed, and so
    // are ranges (DateOfBirthFrom) and numbered lines (Street1).
    [GeneratedRegex(
        @"(Ssn|SSN|SocialSecurity|DriversLicenseNumber|LicenseNumber|OperatorLicense|Oln\b|OLN\b|FbiNumber|FBI\b|StateIdNumber|Sid\b|SID\b|" +
        @"MiscellaneousNumber|Mnu\b|MNU\b|LocalNumber\b|PlateNumber|LicensePlate|Plates?\b|TagNumber|Vins?\b|VINs?\b|VehicleIdentification|" +
        @"Serial(Number)?(AsMarked)?s?\b|OwnerApplied(Number)?(AsMarked)?s?\b|" +
        @"Phone(Number|Extension)?s?\b|Telephone(Number)?s?\b|Mobile(Number|Phone)?s?\b|E[mM]ail(Address)?(es)?s?\b|" +
        @"(^|Street|Home|Mailing|Residence|Residential|Work|Physical|Postal)Address(Line\d?)?\b|Street(Name|Number|\d)?\b|AddressLine\d?\b|" +
        @"DatesOfBirth\b|DateOfBirth(From|To|Start|End|Min|Max)?\b|BirthDate(From|To)?\b|Dob(From|To)?\b|DOB\b|" +
        @"PlaceOfBirth\b|FingerprintClassification\b|" +
        @"Password|Passphrase|ApiKey|Secret|Token|RecoveryCode|TwoFactorCode|AuthenticatorCode|VerificationCode|Barcode)",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

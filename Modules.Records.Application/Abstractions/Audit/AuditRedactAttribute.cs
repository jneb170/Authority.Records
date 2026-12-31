namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>How a redacted request property appears in the audit row's criteria.</summary>
public enum AuditMask
{
    /// <summary>Only that a value was given: <c>"provided"</c>. For passwords, codes, keys and anything else never kept.</summary>
    Omit,

    /// <summary>
    /// A keyed token of the normalized value (<see cref="AuditIdentifierTokens"/>), so an investigator can ask "who
    /// searched this number?" by tokenizing the number they hold, while the number itself is never stored (CJIS AU-3(3)).
    /// Falls back to <see cref="Omit"/> only in a host with no audit key ring at all.
    /// </summary>
    Token,

    /// <summary>
    /// Text a user typed into a search (a search term, a "contains" filter): kept readable, so record numbers, CFS
    /// numbers and names stay searchable in the trail, but every run shaped like an SSN (nine digits, or 3-2-4 with
    /// dashes or spaces; a bare nine-digit run is always taken as one) or like a phone number (ten digits, with optional
    /// separators and a leading 1) is replaced by its keyed token, <c>[SSN:idt-…]</c> or <c>[PHONE:idt-…]</c>, or by
    /// <c>[SSN]</c> or <c>[PHONE]</c> in a host with no audit key ring.
    /// </summary>
    FreeText,
}

/// <summary>Which identifier a tokenized value is, so the same number of two kinds never shares a token.</summary>
public enum AuditIdentifier
{
    None,
    SocialSecurityNumber,
    DriversLicenseNumber,
    FbiNumber,
    StateIdNumber,
    PlateNumber,

    /// <summary>A property item's serial number or owner-applied number, or a fragment of one; a vehicle's VIN.</summary>
    SerialNumber,

    /// <summary>A telephone number, tokenized by its digits.</summary>
    Phone,

    /// <summary>An e-mail address, tokenized lower-cased.</summary>
    Email,

    /// <summary>A date of birth, tokenized as <c>yyyy-MM-dd</c>.</summary>
    DateOfBirth,

    /// <summary>An NCIC miscellaneous number (MNU), or an agency's own or another agency's number for a person.</summary>
    MiscellaneousNumber,

    /// <summary>
    /// A user name: one typed at sign-in that no account has (often a password typed in the wrong box), or an account's
    /// own. Tokenized with a key of its own, never the identifier key, and never offered by the investigator's lookup
    /// (<see cref="IAuditIdentifierTokenLookup"/>).
    /// </summary>
    UserName,

    /// <summary>
    /// A court document's number: a warrant number, a court case number, or a search that may be one (roadmap 1.16). A
    /// sealed warrant's number is a fact of it, so it never sits readable in the trail (D21).
    /// </summary>
    CourtDocumentNumber,

    /// <summary>
    /// Text a user typed into a search, kept whole as a token where it may not stay readable (roadmap 1.14, D16: a row that
    /// showed a victim's true name behind a pseudonym). Tokenized trimmed, its spaces made one and lower-cased, so an
    /// investigator who types the name as it was searched finds the row.
    /// </summary>
    SearchTerm,

    /// <summary>
    /// An organization's identifier (roadmap 1.13, D8): a federal employer identification number, a state taxpayer number, a
    /// sales tax permit or a business license number, or a search that may be one. A sole proprietor's tax number can be the
    /// owner's Social Security number (A5), so it never sits readable in the trail.
    /// </summary>
    OrganizationIdentifier,

    /// <summary>
    /// A surname with a date of birth, as a state or national lookup asks by them (roadmap 1G.1, D11): tokenized together, so neither can be tested by itself. In the lookup
    /// log alone, so the audit trail's own search does not offer it.
    /// </summary>
    SurnameAndBirthDate,

    /// <summary>A boat's registration or hull number (roadmap 1G.1, D11). In the lookup log alone, as <see cref="SurnameAndBirthDate"/>.</summary>
    BoatNumber,
}

/// <summary>
/// Keeps a request property's value out of the audit row's criteria (roadmap 1.4, D11). Put it on every property that
/// holds an identifier, a password, a code or a secret: <c>RequestAuditCoverageTests</c> fails for such a property
/// without it. On a positional record, target the property: <c>[property: AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
public sealed class AuditRedactAttribute(AuditMask mask, AuditIdentifier identifier = AuditIdentifier.None) : Attribute
{
    public AuditMask Mask { get; } = mask;

    public AuditIdentifier Identifier { get; } = identifier;

    /// <summary>
    /// For a value whose kind the caller chooses (the audit log's identifier lookup, roadmap 1.4 PR 6b2): the name of a
    /// property beside it, an <see cref="AuditIdentifier"/> or its name, that says which kind it is. With
    /// <see cref="AuditMask.Token"/> the value is tokenized under that kind when it is one the lookup takes
    /// (<see cref="AuditIdentifierLookups"/>), and recorded as "provided" when it is not (none given, a user name, a kind
    /// that does not exist), so the row never holds the value in clear nor a token made under a kind the caller should not
    /// reach. <see cref="Identifier"/> is not used then.
    /// </summary>
    public string? KindFrom { get; set; }
}

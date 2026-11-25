namespace Modules.Records.Application.Names.DriversLicenseScan;

/// <summary>What a card says about whether a name element was cut short to fit (DDE, DDF, DDG).</summary>
public enum AamvaTruncation
{
    /// <summary>The card does not say (the element is absent, as on cards before version 4).</summary>
    NotStated = 0,

    /// <summary>N: the name is complete.</summary>
    NotTruncated = 1,

    /// <summary>T: the name was cut short to fit the card.</summary>
    Truncated = 2,

    /// <summary>U: the issuer does not know.</summary>
    Unknown = 3
}

/// <summary>
/// The values read from the DL or ID subfile of an AAMVA DL/ID card barcode, as the card gives
/// them: codes are the card's own (D-20) codes, not yet mapped to the agency's picklists.
/// Absent, blank and placeholder values ("NONE", "UNK", "UNAVL") are null.
/// </summary>
public sealed record AamvaLicenseData
{
    /// <summary>True when the "ANSI " (or "AAMVA") header was found and read.</summary>
    public bool HeaderFound { get; init; }

    /// <summary>Six-digit issuer identification number from the header.</summary>
    public string? IssuerId { get; init; }

    /// <summary>AAMVA card design standard version (1 to 10 and later), when the header gives it.</summary>
    public int? AamvaVersion { get; init; }

    /// <summary>The jurisdiction's own version number (header, version 2 and later).</summary>
    public int? JurisdictionVersion { get; init; }

    /// <summary>Number of subfiles the header says follow.</summary>
    public int? SubfileCount { get; init; }

    /// <summary>The subfile types listed in the header directory, in order (for example DL, ZT).</summary>
    public IReadOnlyList<string> SubfileTypes { get; init; } = [];

    /// <summary>"DL" for a driver licence, "ID" for an identification card, null if not found.</summary>
    public string? DocumentType { get; init; }

    public string? FamilyName { get; init; }
    public string? FirstName { get; init; }
    public string? MiddleName { get; init; }
    public string? Suffix { get; init; }

    public AamvaTruncation FamilyNameTruncation { get; init; }
    public AamvaTruncation FirstNameTruncation { get; init; }
    public AamvaTruncation MiddleNameTruncation { get; init; }

    public DateOnly? DateOfBirth { get; init; }
    public DateOnly? IssueDate { get; init; }
    public DateOnly? ExpirationDate { get; init; }

    /// <summary>The card's sex code as printed in DBC: 1 male, 2 female, 9 not specified (older cards: M, F).</summary>
    public string? SexCode { get; init; }

    /// <summary>D-20 eye colour code (DAY), for example BRO.</summary>
    public string? EyeColorCode { get; init; }

    /// <summary>D-20 hair colour code (DAZ), for example BLK.</summary>
    public string? HairColorCode { get; init; }

    /// <summary>D-20 race or ethnicity code (DCL), rarely present: AI, AP, BK, H, O, U, W.</summary>
    public string? RaceCode { get; init; }

    /// <summary>Height in whole inches, converted from centimetres when the card gives centimetres.</summary>
    public int? HeightInches { get; init; }

    /// <summary>Weight in pounds, converted from kilograms when the card gives only kilograms.</summary>
    public int? WeightPounds { get; init; }

    public string? Street1 { get; init; }
    public string? Street2 { get; init; }
    public string? City { get; init; }

    /// <summary>The address's state or province code (DAJ), for example TX.</summary>
    public string? JurisdictionCode { get; init; }

    /// <summary>Postal code, formatted: 78701, 78701-1234, or K1A 0B1.</summary>
    public string? PostalCode { get; init; }

    /// <summary>USA or CAN (DCG).</summary>
    public string? CountryCode { get; init; }

    /// <summary>The licence or ID number (DAQ).</summary>
    public string? LicenseNumber { get; init; }

    /// <summary>Document discriminator (DCF): identifies the particular card issued.</summary>
    public string? DocumentDiscriminator { get; init; }

    /// <summary>True when dates were read as CCYYMMDD (Canadian cards and version 1).</summary>
    public bool DatesYearFirst { get; init; }

    /// <summary>Never prints personal data, so the value is safe in a log or exception message.</summary>
    public override string ToString() =>
        $"{nameof(AamvaLicenseData)} {{ DocumentType = {DocumentType}, AamvaVersion = {AamvaVersion} }}";
}

/// <summary>
/// The outcome of reading a scan. <see cref="Success"/> false means nothing usable was found, and
/// <see cref="Error"/> says so in words a user can act on. Never carries the raw scan.
/// </summary>
public sealed record AamvaParseResult
{
    public bool Success { get; init; }
    public string? Error { get; init; }
    public AamvaLicenseData? Data { get; init; }

    /// <summary>Things the user should check: a missing header, dropped separators, a truncated name, an unreadable date.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static AamvaParseResult Failed(string error) => new() { Success = false, Error = error };

    /// <summary>Never prints personal data, so the result is safe in a log or exception message.</summary>
    public override string ToString() =>
        $"{nameof(AamvaParseResult)} {{ Success = {Success}, Warnings = {Warnings.Count} }}";
}

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.DriversLicenseScan;

/// <summary>
/// Reads a driver licence or ID card barcode scan (roadmap 2.1) and maps what it says to the
/// agency's picklists, for a name form to prefill. Only reads: nothing is saved, and the raw scan
/// is neither stored nor logged (it is personal data covered by driver privacy law). The user
/// reviews what was filled and saves the form as usual, so the duplicate check on create runs
/// as for any typed entry.
/// <para>
/// No validator: any text is a valid request, and the parser bounds and reports bad input itself
/// as a failed result. A validation failure would also carry the scan as its attempted value.
/// </para>
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Reference)]
public sealed record ReadDriversLicenseScanQuery([property: AuditRedact(AuditMask.Omit)] string? Payload) : IRequest<DriversLicenseScanDto>
{
    /// <summary>Never prints the scan, so the query is safe in a log or exception message.</summary>
    public override string ToString() =>
        $"{nameof(ReadDriversLicenseScanQuery)} {{ Length = {Payload?.Length ?? 0} }}";
}

/// <summary>One line of the "what the scan filled" review.</summary>
/// <param name="Label">The form field, for example "Date of birth".</param>
/// <param name="Value">What will be put in the field, as the user sees it; null when nothing is filled.</param>
/// <param name="Filled">True when the field is prefilled.</param>
/// <param name="Note">Why a field was left empty, or something to check about it.</param>
public sealed record DriversLicenseScanField(string Label, string? Value, bool Filled, string? Note = null);

/// <summary>The address on the card, with the state and country resolved to the agency's picklists where possible.</summary>
public sealed record DriversLicenseScanAddress(
    string? Street1,
    string? Street2,
    string? City,
    string? StateCode,
    Guid? StateId,
    string? PostalCode,
    string? CountryCode,
    Guid? CountryId)
{
    /// <summary>One line, as a person reads it: "123 Main St Apt 4, Austin, TX 78701".</summary>
    public string OneLine =>
        string.Join(", ", new[]
        {
            string.Join(' ', new[] { Street1, Street2 }.Where(s => !string.IsNullOrWhiteSpace(s))),
            City,
            string.Join(' ', new[] { StateCode, PostalCode }.Where(s => !string.IsNullOrWhiteSpace(s)))
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

    /// <summary>Never prints the address, so the value is safe in a log or exception message.</summary>
    public override string ToString() => nameof(DriversLicenseScanAddress);
}

/// <summary>
/// The scan mapped for a name form. Picklist values are ids of the agency's active items; a value
/// with no match in the agency's picklist is left null and explained in <see cref="Fields"/>.
/// </summary>
public sealed record DriversLicenseScanDto
{
    public bool Success { get; init; }

    /// <summary>Why the scan could not be used, in words the user can act on.</summary>
    public string? Error { get; init; }

    /// <summary>"DL" for a driver licence, "ID" for an identification card.</summary>
    public string? DocumentType { get; init; }

    public string? LastName { get; init; }
    public string? FirstName { get; init; }
    public string? MiddleName { get; init; }
    public Guid? SuffixId { get; init; }
    public DateTime? DateOfBirth { get; init; }
    public Guid? SexId { get; init; }
    public Guid? RaceId { get; init; }
    public Guid? EthnicityId { get; init; }
    public int? HeightInches { get; init; }
    public int? WeightLbs { get; init; }
    public Guid? EyeColorId { get; init; }
    public Guid? HairColorId { get; init; }

    /// <summary>The licence number; null for an ID card, whose number is not a driver licence number.</summary>
    public string? DriversLicenseNumber { get; init; }
    public Guid? DriversLicenseStateId { get; init; }

    public DateTime? IssueDate { get; init; }
    public DateTime? ExpirationDate { get; init; }

    /// <summary>The card's expiry date is before the agency's today.</summary>
    public bool IsExpired { get; init; }

    /// <summary>The person is under 21 on the agency's today, by the date of birth on the card.</summary>
    public bool IsUnder21 { get; init; }

    public DriversLicenseScanAddress? Address { get; init; }

    /// <summary>Every field the scan could fill, filled or not, for the user to review.</summary>
    public IReadOnlyList<DriversLicenseScanField> Fields { get; init; } = [];

    /// <summary>Things to check: a truncated name, dropped separators, a missing header.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static DriversLicenseScanDto Failed(string error) => new() { Success = false, Error = error };

    /// <summary>Never prints personal data, so the result is safe in a log or exception message.</summary>
    public override string ToString() =>
        $"{nameof(DriversLicenseScanDto)} {{ Success = {Success}, DocumentType = {DocumentType} }}";
}

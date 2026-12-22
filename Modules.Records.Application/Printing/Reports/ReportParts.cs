using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// Pieces of a record's page that more than one report prints alike: the person as a record copied them, a place, and the
/// labels of the codes a record was written with.
/// </summary>
internal static class ReportParts
{
    /// <summary>The picklist items <see cref="PersonCopy"/> prints by their labels.</summary>
    public static IReadOnlyList<Guid?> PersonCopyLabels(NameSnapshotDto? person) =>
    [
        person?.SuffixId, person?.SexId, person?.RaceId, person?.EthnicityId, person?.HairColorId, person?.EyeColorId, person?.DriversLicenseStateId,
    ];

    /// <summary>
    /// Everything a record's own copy of its person holds but the name, which the caller prints (with the pseudonym in its place,
    /// or the juvenile mark). A field added to the copy is added here too, or no report of it prints that field.
    /// </summary>
    /// <param name="withheld">The person is a victim with a pseudonym in force: what identifies them is withheld, where there is something to withhold.</param>
    public static IReadOnlyList<ReportField> PersonCopy(
        NameSnapshotDto? person, Func<Guid?, string?> label, PseudonymSubstitution pseudonyms, bool withheld)
    {
        string? Kept(string? value) => !withheld || string.IsNullOrWhiteSpace(value) ? value : PseudonymSubstitution.WithheldCell;
        string? Address(NameSnapshotAddressDto? address) => pseudonyms.IsVictimAddress(address?.LocationId, address?.Address)
            ? PseudonymSubstitution.WithheldCell : Kept(address?.Address);
        string? Phone(string? number, string? extension) => pseudonyms.IsVictimPhone(number)
            ? PseudonymSubstitution.WithheldCell : Kept(Joined(" ext. ", number, extension));
        return
        [
            new("Suffix", Kept(label(person?.SuffixId))),
            new("Date of birth", Kept(ReportPrinter.Date(person?.DateOfBirth))),
            new("Place of birth", Kept(person?.PlaceOfBirth)),
            new("Deceased", Kept(ReportPrinter.Date(person?.DeceasedDate))),
            new("US citizen", person is { IsCitizen: true } ? "Yes" : null),
            new("Sex", label(person?.SexId)),
            new("Race", label(person?.RaceId)),
            new("Ethnicity", label(person?.EthnicityId)),
            new("Height", Height(person?.HeightInches)),
            new("Weight", Weight(person?.WeightLbs)),
            new("Hair", label(person?.HairColorId)),
            new("Eyes", label(person?.EyeColorId)),
            new("SSN", Kept(PrintNameReportHandler.MaskedSsn(person?.SocialSecurityNumber))),
            new("Driver's license", Kept(Joined(" ", label(person?.DriversLicenseStateId), person?.DriversLicenseNumber))),
            new("FBI number", Kept(person?.FbiNumber)),
            new("Local number", Kept(person?.LocalNumber)),
            new("Address", Address(person?.PrimaryAddress)),
            new("Second address", Address(person?.SecondaryAddress)),
            new("Phone", Phone(person?.PrimaryPhone, person?.PrimaryPhoneExtension)),
            new("Work phone", Phone(person?.WorkPhone, person?.WorkPhoneExtension)),
            new("Other phone", Phone(person?.OtherPhone, person?.OtherPhoneExtension)),
        ];
    }

    public static string? Height(int? inches) =>
        inches is { } h ? string.Create(CultureInfo.InvariantCulture, $"{h / 12}' {h % 12}\"") : null;

    public static string? Weight(int? pounds) => pounds is { } w ? string.Create(CultureInfo.InvariantCulture, $"{w} lb") : null;

    /// <summary>The street line and city of a place a record names; null when there is none, or none the caller may read.</summary>
    public static async Task<string?> PlaceAsync(ISender sender, ReportPrinter p, Guid? locationId, CancellationToken cancellationToken) =>
        locationId is { } id && p.Can(Permissions.LocationRead)
        && await sender.Send(new GetLocationByIdQuery(id), cancellationToken) is { } place
            ? $"{LocationAddressFormatter.StreetLine(place)}, {place.City}"
            : null;

    /// <summary>The labels of the picklist items a record carries, retired ones included: it was written with them.</summary>
    public static async Task<Func<Guid?, string?>> LabelsAsync(
        IApplicationDbContext db, ITenantProvider tenant, IEnumerable<Guid?> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.OfType<Guid>().Distinct().ToList();
        var jurisdictionId = tenant.GetJurisdictionId();
        var labels = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PicklistItems.AsNoTracking().Where(i => i.JurisdictionId == jurisdictionId && ids.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.Label, cancellationToken);
        return id => id is { } key ? labels.GetValueOrDefault(key) : null;
    }

    /// <summary>The parts that say something, joined; null when none does.</summary>
    public static string? Joined(string separator, params string?[] parts)
    {
        var kept = parts.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        return kept.Count == 0 ? null : string.Join(separator, kept);
    }
}

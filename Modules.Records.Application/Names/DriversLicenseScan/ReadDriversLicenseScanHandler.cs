using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.DriversLicenseScan;

public sealed class ReadDriversLicenseScanHandler : IRequestHandler<ReadDriversLicenseScanQuery, DriversLicenseScanDto>
{
    private static readonly string[] PicklistTypesUsed =
    [
        PicklistTypes.Sex, PicklistTypes.Race, PicklistTypes.Ethnicity, PicklistTypes.EyeColor,
        PicklistTypes.HairColor, PicklistTypes.State, PicklistTypes.Suffix, PicklistTypes.Country
    ];

    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyWallClock _clock;

    public ReadDriversLicenseScanHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyWallClock clock)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _clock          = clock;
    }

    public async Task<DriversLicenseScanDto> Handle(ReadDriversLicenseScanQuery request, CancellationToken cancellationToken)
    {
        var parsed = AamvaBarcodeParser.Parse(request.Payload);
        if (!parsed.Success || parsed.Data is null)
            return DriversLicenseScanDto.Failed(parsed.Error ?? AamvaBarcodeParser.NotALicenseMessage);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var items = await _dbContext.PicklistItems
            .AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && p.IsActive
                        && PicklistTypesUsed.Contains(p.PicklistType))
            .Select(p => new PicklistEntry(p.PicklistType, p.Value, p.Label, p.Id))
            .ToListAsync(cancellationToken);

        var today = DateOnly.FromDateTime(_clock.Now);
        return Map(parsed, items, today);
    }

    internal sealed record PicklistEntry(string Type, string Value, string Label, Guid Id);

    /// <summary>Maps a parse to the agency's picklists. Pure, so it is unit tested.</summary>
    internal static DriversLicenseScanDto Map(AamvaParseResult parsed, IReadOnlyList<PicklistEntry> items, DateOnly today)
    {
        if (!parsed.Success || parsed.Data is not { } card)
            return DriversLicenseScanDto.Failed(parsed.Error ?? AamvaBarcodeParser.NotALicenseMessage);

        var fields = new List<DriversLicenseScanField>();

        PicklistEntry? Find(string type, string? code) =>
            code is null
                ? null
                : items.FirstOrDefault(i => i.Type == type && string.Equals(i.Value.Trim(), code, StringComparison.OrdinalIgnoreCase));

        // A coded value: map the card's code to NCIC, then find it in the agency's picklist.
        Guid? Coded(string label, string type, string? cardCode, Func<string?, string?> map, bool listWhenAbsent, string? unknownNote = null)
        {
            if (cardCode is null)
            {
                if (listWhenAbsent)
                    fields.Add(new DriversLicenseScanField(label, null, false, "Not on the card."));
                return null;
            }

            var code = map(cardCode);
            if (code is null)
            {
                fields.Add(new DriversLicenseScanField(label, null, false,
                    unknownNote is not null && IsUnknownCode(cardCode)
                        ? unknownNote
                        : $"The card's code {cardCode} has no single matching code here, so it was left for you."));
                return null;
            }

            var entry = Find(type, code);
            if (entry is null)
            {
                fields.Add(new DriversLicenseScanField(label, null, false,
                    $"{code} is not an active choice in your agency's {ListName(type)} list."));
                return null;
            }

            fields.Add(new DriversLicenseScanField(label, entry.Label, true));
            return entry.Id;
        }

        string? Text(string label, string? value, AamvaTruncation truncation, bool listWhenAbsent)
        {
            if (value is null)
            {
                if (listWhenAbsent)
                    fields.Add(new DriversLicenseScanField(label, null, false, "Not on the card."));
                return null;
            }

            var note = truncation == AamvaTruncation.Truncated ? "Shortened on the card to fit. Check it." : null;
            fields.Add(new DriversLicenseScanField(label, value, true, note));
            return value;
        }

        var last = Text("Last name", card.FamilyName, card.FamilyNameTruncation, listWhenAbsent: true);
        var first = Text("First name", card.FirstName, card.FirstNameTruncation, listWhenAbsent: true);
        var middle = Text("Middle name", card.MiddleName, card.MiddleNameTruncation, listWhenAbsent: false);
        var suffixId = card.Suffix is null
            ? null
            : Coded("Suffix", PicklistTypes.Suffix, card.Suffix, AamvaCodeMapping.Suffix, listWhenAbsent: false);

        DateTime? dob = null;
        if (card.DateOfBirth is { } birth && birth <= today)
        {
            dob = birth.ToDateTime(TimeOnly.MinValue);
            fields.Add(new DriversLicenseScanField("Date of birth", birth.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture), true));
        }
        else
        {
            fields.Add(new DriversLicenseScanField("Date of birth", null, false,
                card.DateOfBirth is null ? "Not on the card, or not readable." : "The date on the card is in the future."));
        }

        var sexId = Coded("Sex", PicklistTypes.Sex, card.SexCode, AamvaCodeMapping.Sex, listWhenAbsent: true,
            unknownNote: "Not specified on the card.");

        Guid? raceId = null;
        Guid? ethnicityId = null;
        if (card.RaceCode is { } raceCode)
        {
            // DCL holds race or ethnicity, so list only the one the code is about.
            if (AamvaCodeMapping.Ethnicity(raceCode) is not null)
                ethnicityId = Coded("Ethnicity", PicklistTypes.Ethnicity, raceCode, AamvaCodeMapping.Ethnicity, listWhenAbsent: false);
            else
                raceId = Coded("Race", PicklistTypes.Race, raceCode, AamvaCodeMapping.Race, listWhenAbsent: false,
                    unknownNote: "Unknown on the card.");
        }

        if (card.HeightInches is { } height)
            fields.Add(new DriversLicenseScanField("Height", $"{height / 12}' {height % 12}\"", true));
        else
            fields.Add(new DriversLicenseScanField("Height", null, false, "Not on the card, or not readable."));

        if (card.WeightPounds is { } weight)
            fields.Add(new DriversLicenseScanField("Weight", $"{weight} lb", true));

        var eyeId = Coded("Eye color", PicklistTypes.EyeColor, card.EyeColorCode, AamvaCodeMapping.EyeColor, listWhenAbsent: true,
            unknownNote: "Unknown on the card.");
        var hairId = Coded("Hair color", PicklistTypes.HairColor, card.HairColorCode, AamvaCodeMapping.HairColor, listWhenAbsent: true,
            unknownNote: "Unknown on the card.");

        // An ID card's number is a state identification number, not a driver licence number.
        string? licenseNumber = null;
        Guid? licenseStateId = null;
        var isIdCard = card.DocumentType == "ID";
        if (isIdCard)
        {
            fields.Add(new DriversLicenseScanField("DL number", null, false,
                "This is an ID card, not a driver license. Add its number under Identifiers after saving."));
        }
        else
        {
            licenseNumber = Text("DL number", card.LicenseNumber, AamvaTruncation.NotStated, listWhenAbsent: true);
            licenseStateId = card.JurisdictionCode is null
                ? AddAbsent(fields, "DL state")
                : Coded("DL state", PicklistTypes.State, card.JurisdictionCode, c => c, listWhenAbsent: true);
        }

        var expired = card.ExpirationDate is { } exp && exp < today;
        if (card.ExpirationDate is { } expires)
        {
            fields.Add(new DriversLicenseScanField("Expires",
                expires.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture), false,
                expired ? "Expired. Not stored on the name." : "Not stored on the name."));
        }

        var under21 = card.DateOfBirth is { } b && b <= today && b.AddYears(21) > today;

        DriversLicenseScanAddress? address = null;
        if (card.Street1 is not null && card.City is not null)
        {
            var countryCode = card.CountryCode switch
            {
                "USA" or "US" => "US",
                "CAN" or "CA" => "CA",
                null when card.JurisdictionCode is not null && UsStates.Normalize(card.JurisdictionCode) is not null => "US",
                _ => null
            };
            address = new DriversLicenseScanAddress(
                card.Street1,
                card.Street2,
                card.City,
                card.JurisdictionCode,
                Find(PicklistTypes.State, card.JurisdictionCode)?.Id,
                card.PostalCode,
                countryCode,
                Find(PicklistTypes.Country, countryCode)?.Id);
        }

        var warnings = parsed.Warnings.ToList();
        if (expired)
            warnings.Add("The card has expired.");

        return new DriversLicenseScanDto
        {
            Success = true,
            DocumentType = card.DocumentType,
            LastName = last,
            FirstName = first,
            MiddleName = middle,
            SuffixId = suffixId,
            DateOfBirth = dob,
            SexId = sexId,
            RaceId = raceId,
            EthnicityId = ethnicityId,
            HeightInches = card.HeightInches,
            WeightLbs = card.WeightPounds,
            EyeColorId = eyeId,
            HairColorId = hairId,
            DriversLicenseNumber = licenseNumber,
            DriversLicenseStateId = licenseStateId,
            IssueDate = card.IssueDate?.ToDateTime(TimeOnly.MinValue),
            ExpirationDate = card.ExpirationDate?.ToDateTime(TimeOnly.MinValue),
            IsExpired = expired,
            IsUnder21 = under21,
            Address = address,
            Fields = fields,
            Warnings = warnings
        };
    }

    private static Guid? AddAbsent(List<DriversLicenseScanField> fields, string label)
    {
        fields.Add(new DriversLicenseScanField(label, null, false, "Not on the card."));
        return null;
    }

    private static string ListName(string picklistType) => picklistType switch
    {
        PicklistTypes.EyeColor => "eye color",
        PicklistTypes.HairColor => "hair color",
        _ => picklistType.ToLowerInvariant()
    };

    private static bool IsUnknownCode(string code) =>
        code.Trim().ToUpperInvariant() is "UNK" or "U" or "9" or "X" or "XXX";
}

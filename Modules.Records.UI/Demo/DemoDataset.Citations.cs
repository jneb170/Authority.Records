using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.ReleaseCitationLock;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The court, officers and offense details of the seeded citations. A citation can only be issued once
/// it carries the defendant's name and address, the offense with its statute, the officer, the court
/// and the appearance date and time (issue #124), so the seeded citations carry all of them.
/// </summary>
internal static partial class DemoDataset
{
    private const string CourtCode = "PLANO-MUNI";
    private const string CourtLabel = "Municipal Court of Plano";
    /// <summary>The seeded citation written on a motor vehicle stop.</summary>
    private const string StopCitationKey = "morales-stop";

    private const string CourtPlaceKey = "court";
    private const string StateStatuteCode = "state_statute";

    /// <summary>The correction reason the completion step gives an issued seeded citation it fills in.</summary>
    private const string CompletionReason = "Demo data: completed the court, officer and appearance the seeded citation lacked.";

    /// <summary>Officers who wrote the seeded citations; the same names the incident narratives use.</summary>
    private static readonly Dictionary<string, CitationOfficerProfileInput> Officers = new()
    {
        ["ramirez"] = new(null, null, "J. Ramirez", "Police Officer", "214", "2B14"),
        ["chen"] = new(null, null, "M. Chen", "Police Officer", "231", "2B21"),
    };

    private static CitationOfficerProfileInput OfficerInput(CitationSeed s) => Officers[s.OfficerKey];

    /// <summary>
    /// Three weeks after the citation at 9:00 AM, moved off a weekend: past the 10-day minimum for a
    /// traffic notice to appear. Agency wall-clock time, like the issue date.
    /// </summary>
    private static DateTime AppearanceFor(DateTime issuedAt)
    {
        var day = issuedAt.Date.AddDays(21);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            day = day.AddDays(1);
        return day.AddHours(9);
    }

    /// <summary>The seed's offense details, keeping whatever <paramref name="existing"/> already holds.</summary>
    private static CitationOffenseDetailsInput CompleteOffenseDetails(
        CitationOffenseDetailsDto? existing,
        CitationSeed s,
        DateTime issuedAt,
        Guid? stateStatuteId,
        Guid? courtLocationId)
        => new(
            ViolationSourceTypeId: existing?.ViolationSourceTypeId ?? stateStatuteId,
            ViolationSection: string.IsNullOrWhiteSpace(existing?.ViolationSection) ? s.Statute : existing.ViolationSection,
            ViolationGroupId: existing?.ViolationGroupId,
            PrimaryViolationDescription: existing?.PrimaryViolationDescription,
            SpeedMph: existing?.SpeedMph,
            ZoneMph: existing?.ZoneMph,
            SpeedBandId: existing?.SpeedBandId,
            NarrativeOtherViolations: existing?.NarrativeOtherViolations,
            OccurredAtText: existing?.OccurredAtText,
            CourtAppearanceDateTime: existing?.CourtAppearanceDateTime ?? AppearanceFor(issuedAt),
            CourtAppearanceLocationId: existing?.CourtAppearanceLocationId ?? courtLocationId,
            AffidavitSignedDate: existing?.AffidavitSignedDate ?? issuedAt.Date,
            ComplainantSignatureText: existing?.ComplainantSignatureText,
            DefendantSignatureText: existing?.DefendantSignatureText,
            AcceptedBondNotes: existing?.AcceptedBondNotes,
            ReceiptNumber: existing?.ReceiptNumber);

    private static async Task CompleteSeededCitationsSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            await CompleteSeededCitationsAsync(sp, db, jurisdictionId, agencyId, logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not complete the seeded citations.");
        }
    }

    /// <summary>
    /// Demo databases seeded before issue #124 hold issued citations with no court, officer, statute or
    /// appearance, which now print as "Draft — not valid". Fills in what each seeded citation lacks and
    /// leaves everything already on it, including a visitor's edits. Runs on every start and does nothing
    /// once the seeded citations are complete. A citation someone has open is skipped until a later start.
    /// </summary>
    private static async Task CompleteSeededCitationsAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        var sender = sp.GetRequiredService<ISender>();
        var descriptions = CitationSeeds.SelectMany(s => DemoPlaces.TextsOf(s.Description)).ToList();
        var candidates = await db.Citations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && descriptions.Contains(c.Description))
            .Select(c => new { c.Id, c.Description })
            .ToListAsync();

        var incomplete = new List<(Guid Id, CitationSeed Seed)>();
        foreach (var c in candidates)
        {
            var problems = await sender.Send(new GetCitationIssueProblemsQuery(c.Id));
            if (problems is { Count: > 0 })
                incomplete.Add((c.Id, CitationSeeds.First(s => DemoPlaces.TextsOf(s.Description).Contains(c.Description))));
        }
        if (incomplete.Count == 0)
            return;

        var picklists = sp.GetRequiredService<IPicklistService>();
        async Task<Dictionary<string, Guid>> LoadAsync(string type)
            => (await picklists.GetItemsAsync(type, activeOnly: false))
                .GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

        var courts = await LoadAsync(PicklistTypes.Court);
        if (!courts.TryGetValue(CourtCode, out var courtId))
            courtId = await picklists.CreateItemAsync(PicklistTypes.Court, CourtCode, CourtLabel, 1);
        var sources = await LoadAsync(PicklistTypes.ViolationSourceType);
        Guid? stateStatuteId = sources.TryGetValue(StateStatuteCode, out var sid) ? sid : null;
        var courtLocationId = await EnsureCourtLocationAsync(sender, db, jurisdictionId, LoadAsync);

        var completed = 0;
        foreach (var (id, seed) in incomplete)
        {
            var citation = await sender.Send(new GetCitationByIdQuery(id));
            if (citation is null)
                continue;

            try
            {
                await sender.Send(new AcquireCitationLockCommand(id));
            }
            catch (Exception ex)
            {
                logger.LogInformation(ex, "Demo dataset: citation {CitationNum} is locked; it will be completed on a later start.", citation.CitationNum);
                continue;
            }

            try
            {
                var version = await db.Citations.AsNoTracking()
                    .Where(c => c.Id == id).Select(c => c.ContentVersion).SingleAsync();
                await sender.Send(new SaveCitationPageCommand(
                    id,
                    DefendantNameId: citation.DefendantNameId,
                    Description: citation.Description,
                    IssueDate: citation.IssueDate,
                    CourtId: citation.CourtId ?? courtId,
                    CitationNum: citation.CitationNum,
                    LocationId: citation.LocationId,
                    AtTimeOfName: SnapshotWithAddress(citation.AtTimeOfName, seed),
                    OfficerProfile: CompleteOfficer(citation.OfficerProfile, seed),
                    TexasDetails: citation.TexasDetails is { } t ? new CitationTexasDetailsInput(t.DocketNumber, t.PageNumber) : null,
                    Vehicle: citation.Vehicle is { } v
                        ? new CitationVehicleInput(v.PlateNumber, v.PlateStateId, v.PlateYear, v.ModelYear, v.Make, v.Style, v.Color, v.IsCommercial, v.CarriesHazardousMaterial)
                        : null,
                    OffenseDetails: CompleteOffenseDetails(citation.OffenseDetails, seed, citation.IssueDate, stateStatuteId, courtLocationId),
                    // An issued seeded citation is corrected, which needs a reason by default.
                    CorrectionReason: CompletionReason,
                    ExpectedVersion: version));
                completed++;
            }
            finally
            {
                await sender.Send(new ReleaseCitationLockCommand(id));
            }
        }

        logger.LogInformation("Demo dataset: completed {Completed} of {Incomplete} seeded citation(s) missing a court, officer or appearance.", completed, incomplete.Count);
    }

    private static CitationOfficerProfileInput CompleteOfficer(CitationOfficerProfileDto? existing, CitationSeed seed)
    {
        var officer = OfficerInput(seed);
        if (existing is null || string.IsNullOrWhiteSpace(existing.OfficerName))
            return officer;

        return new CitationOfficerProfileInput(
            existing.SourceNameId,
            existing.SourceNameRecordNumber,
            existing.OfficerName,
            existing.Title,
            string.IsNullOrWhiteSpace(existing.BadgeOrIdentifier) ? officer.BadgeOrIdentifier : existing.BadgeOrIdentifier,
            existing.UnitNumber);
    }

    /// <summary>
    /// The defendant as printed, with the seeded home address when the snapshot has none. Null (leave the
    /// snapshot alone) when it already has an address or there is no snapshot to add one to.
    /// </summary>
    private static NameSnapshotInput? SnapshotWithAddress(NameSnapshotDto? s, CitationSeed seed)
    {
        if (s is null || !string.IsNullOrWhiteSpace(s.PrimaryAddress?.Address))
            return null;

        var homeKey = People.FirstOrDefault(p => p.Key == seed.PersonKey)?.HomeKey;
        var home = Places.FirstOrDefault(p => p.Key == homeKey);
        if (home is null)
            return null;

        return new NameSnapshotInput(
            s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName, s.SexId, s.RaceId, s.DateOfBirth,
            s.DriversLicenseNumber, s.DriversLicenseStateId, s.HeightInches, s.WeightLbs, s.HairColorId, s.EyeColorId,
            s.SuffixId, s.PlaceOfBirth, s.FbiNumber, s.LocalNumber, s.PrimaryPhone, s.PrimaryPhoneExtension,
            s.WorkPhone, s.WorkPhoneExtension, s.OtherPhone, s.OtherPhoneExtension, s.SocialSecurityNumber,
            s.IsCitizen, s.DeceasedDate,
            PrimaryAddress: new NameSnapshotAddressDto(null, null, FormatAddress(home)),
            SecondaryAddress: s.SecondaryAddress,
            EthnicityId: s.EthnicityId);
    }

    private static async Task<Guid> EnsureCourtLocationAsync(
        ISender sender,
        AppDbContext db,
        Guid jurisdictionId,
        Func<string, Task<Dictionary<string, Guid>>> loadPicklist)
    {
        var court = Places.Single(p => p.Key == CourtPlaceKey);
        var address = FormatAddress(court);
        var existing = await db.Locations.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId && l.Address == address)
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync();
        if (existing is { } id)
            return id;

        Guid? Lookup(Dictionary<string, Guid> ids, string? value) => value is not null && ids.TryGetValue(value, out var v) ? v : null;
        var recordNumber = await sender.Send(new CreateLocationCommand(
            StreetAddress: court.Street,
            City: City,
            StreetNumber: court.Number,
            PreDirectionId: Lookup(await loadPicklist(PicklistTypes.Direction), court.PreDirection),
            StreetTypeId: Lookup(await loadPicklist(PicklistTypes.StreetType), court.StreetType),
            StateId: Lookup(await loadPicklist(PicklistTypes.State), StateCode),
            CountryId: Lookup(await loadPicklist(PicklistTypes.Country), "US"),
            Zip: Zip,
            AptSuite: court.Apt,
            CommonPlaceName: court.PlaceName,
            Address: address,
            Latitude: court.Lat,
            Longitude: court.Lng,
            CoordinateSource: CoordinateSources.Geocoder));

        return await db.Locations.AsNoTracking()
            .Where(l => l.RecordNumber == recordNumber)
            .Select(l => l.Id)
            .SingleAsync();
    }
}

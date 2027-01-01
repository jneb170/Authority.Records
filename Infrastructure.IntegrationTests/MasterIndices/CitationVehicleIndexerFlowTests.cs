using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Vehicles;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The citation's vehicle as a snapshot of an index record (roadmap 1.9 PR 7, D16 and D17) through the real pipeline: the
/// citation vehicle indexer (link, make, ambiguous three ways, drafts and held locks skipped, not indexable, failed, a rerun
/// changing nothing, a corrected plate re-queued and its vehicle retired, off and back), a user's link, relink and hand-back,
/// the to-link list, the guards, the vehicle's reports, and the citation's DTO and vehicle row never changing.
/// </summary>
public sealed class CitationVehicleIndexerFlowTests : MasterIndexHarness
{
    private const string Plate = "QZX4417";
    private const string OtherPlate = "KTR2208";
    private static readonly DateTime IssueDay = new(2026, 10, 14, 9, 30, 0);
    private int _citationNumbers;
    private readonly Dictionary<Guid, Guid> _texas = new();

    private async Task<Guid> TexasAsync(Guid agencyId)
    {
        if (_texas.TryGetValue(agencyId, out var id))
            return id;
        await using var db = CreateDb();
        var item = new PicklistItem(JurisdictionId, agencyId, PicklistTypes.State, "TX", "Texas", 1);
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return _texas[agencyId] = item.Id;
    }

    /// <summary>A citation with a vehicle, written as the citation screens leave one; issued unless said otherwise.</summary>
    private async Task<Guid> CitationAsync(
        string? plate = Plate,
        string? make = "Toyota",
        int? modelYear = 2019,
        bool issued = true,
        Guid? lockedBy = null,
        Guid? agencyId = null,
        Guid? plateStateId = null,
        bool noState = false,
        string? color = "Black",
        int? plateYear = 2027)
    {
        var agency = agencyId ?? AgencyA;
        Guid? state = noState ? null : plateStateId ?? await TexasAsync(agency);
        await using var db = CreateDb();
        var citation = new Citation(JurisdictionId, agency, "Speeding", IssueDay, $"CV-{++_citationNumbers:D5}");
        db.Citations.Add(citation);
        if (issued)
            db.Entry(citation).Property(nameof(Citation.IsIssued)).CurrentValue = true;
        if (lockedBy is { } user)
        {
            db.Entry(citation).Property(nameof(Citation.LockedByUserId)).CurrentValue = user;
            db.Entry(citation).Property(nameof(Citation.LockedAtUtc)).CurrentValue = DateTime.UtcNow;
        }
        db.CitationVehicles.Add(new CitationVehicle(JurisdictionId, agency, citation.Id, plate, state, plateYear, modelYear, make,
            "Sedan", color, false, false));
        await db.SaveChangesAsync();
        return citation.Id;
    }

    /// <summary>A vehicle of the index carrying <paramref name="plate"/> in Texas, entered by agency B.</summary>
    private async Task<Guid> VehicleAsync(string plate = Plate, string? make = "TOYT", int? year = 2019,
        DateTime? from = null, DateTime? to = null, string? plateType = null, string? state = "TX")
    {
        await using var db = CreateDb();
        var vehicle = new Vehicle(JurisdictionId, AgencyB, new VehicleDetails { MakeCode = make, ModelYear = year }, DateTime.UtcNow.Date);
        vehicle.RecordPlate(new VehiclePlateDetails
        {
            Number = plate, StateCode = state, StateUnknown = state is null, FromDate = from, ToDate = to, PlateTypeCode = plateType,
        }, new UserModificationContext(UserB), AgencyB, new DateTime(2026, 12, 1));
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        return vehicle.Id;
    }

    /// <summary>One pass, as the host's service runs it: no signed-in user, so jurisdiction-wide.</summary>
    private async Task<CitationVehicleIndexPass> IndexAsync()
    {
        var (userId, agencyId) = (Acting.UserId, Acting.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await CitationVehicleIndexer.RunAsync(db, JurisdictionId, CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    private async Task<CitationVehicleLink?> LinkAsync(Guid citationId)
    {
        await using var db = CreateDb();
        return await db.CitationVehicleLinks.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(l => l.CitationId == citationId);
    }

    private async Task<List<Vehicle>> VehiclesAsync()
    {
        await using var db = CreateDb();
        return await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Include(v => v.Plates)
            .Where(v => v.JurisdictionId == JurisdictionId).ToListAsync();
    }

    private async Task SetIndexingAsync(Guid agencyId, string value)
    {
        await using var db = CreateDb();
        var row = await db.AgencyConfigurations.IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.VehicleIndexFromCitations);
        if (row is null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, ConfigurationKeys.VehicleIndexFromCitations, value));
        else
            row.Update(value);
        await db.SaveChangesAsync();
    }

    private async Task CorrectPlateAsync(Guid citationId, string plate)
    {
        await using var db = CreateDb();
        var row = await db.CitationVehicles.IgnoreQueryFilters().SingleAsync(v => v.CitationId == citationId);
        row.UpdateDetails(plate, row.PlateStateId, row.PlateYear, row.ModelYear, row.Make, row.Style, row.Color, false, false);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task NoVehicleCarriesThePlate_TheIndexerMakesOneFromTheCitation_AndLinksIt()
    {
        var citationId = await CitationAsync();

        var pass = await IndexAsync();

        Assert.Equal((1, 1), (pass.Linked, pass.VehiclesMade));
        var vehicle = Assert.Single(await VehiclesAsync());
        Assert.Equal((AgencyA, InvolvementOwnerTypes.Citation, (Guid?)citationId),
            (vehicle.AgencyId, vehicle.CreatedFromOwnerType, vehicle.CreatedFromOwnerId));
        Assert.Equal(VehicleVinStates.Unknown, vehicle.VinState);
        Assert.Equal(2019, vehicle.ModelYear);
        Assert.Equal("TOYT", vehicle.MakeCode); // "Toyota" is the NIEM table's label TOYOTA
        Assert.Equal("BLK", vehicle.PrimaryColorCode);
        Assert.Null(vehicle.StyleCode); // "Sedan" is no label of the style table: never matched by code
        var plate = Assert.Single(vehicle.Plates);
        Assert.Equal((Plate, "TX", (int?)2027, (DateTime?)null), (plate.Number, plate.StateCode, plate.ExpiryYear, plate.FromDate));
        Assert.True(vehicle.IsIdentified);

        var link = (await LinkAsync(citationId))!;
        Assert.Equal((CitationVehicleLinkStates.Linked, (Guid?)vehicle.Id, CitationVehicleLinkers.Indexer, (Guid?)null),
            (link.State, link.VehicleId, link.LinkedBy, link.LinkedByUserId));
        Assert.Equal(AgencyA, link.AgencyId);
    }

    [Fact]
    public async Task ExactlyOneVehicleCarriesThePlateOnTheDay_ItIsLinked_WhicheverAgencyEnteredIt()
    {
        var vehicleId = await VehicleAsync(from: IssueDay.AddYears(-1));
        var citationId = await CitationAsync();

        var pass = await IndexAsync();

        Assert.Equal((1, 0), (pass.Linked, pass.VehiclesMade));
        Assert.Single(await VehiclesAsync());
        Assert.Equal(vehicleId, (await LinkAsync(citationId))!.VehicleId);
    }

    [Fact]
    public async Task TwoCandidates_AConflict_OrThePlateCurrentElsewhere_AreLeftForAPerson()
    {
        // Two vehicles carry it (an open-ended plate counts as covering the day).
        await VehicleAsync();
        await VehicleAsync();
        var two = await CitationAsync();
        var ambiguous = await IndexAsync();
        Assert.Equal(CitationVehicleLinkReasons.Candidates, (await LinkAsync(two))!.FailureCode);

        // One carries it, but its make contradicts the citation's.
        await VehicleAsync(plate: OtherPlate, make: "FORD");
        var conflict = await CitationAsync(plate: OtherPlate);
        await IndexAsync();
        Assert.Equal(CitationVehicleLinkReasons.Conflict, (await LinkAsync(conflict))!.FailureCode);

        // None carried it on the day (it went on later), but it is current on one now.
        await VehicleAsync(plate: "LMN5521", from: IssueDay.AddDays(10));
        var later = await CitationAsync(plate: "LMN5521");
        await IndexAsync();
        Assert.Equal(CitationVehicleLinkReasons.PlateCurrentElsewhere, (await LinkAsync(later))!.FailureCode);

        // A citation with no plate state, the plate on a vehicle: a number alone is only a possible match.
        var noState = await CitationAsync(plate: OtherPlate, noState: true);
        await IndexAsync();
        Assert.Equal(CitationVehicleLinkReasons.StateUnknown, (await LinkAsync(noState))!.FailureCode);

        Assert.Equal(1, ambiguous.Ambiguous);
        foreach (var id in new[] { two, conflict, later, noState })
            Assert.Equal((CitationVehicleLinkStates.Ambiguous, (Guid?)null), ((await LinkAsync(id))!.State, (await LinkAsync(id))!.VehicleId));
        Assert.Equal(4, (await VehiclesAsync()).Count); // nothing made
    }

    [Fact]
    public async Task ADealerPlate_ARemovedPlate_AndAnEndedPlate_AreNoCandidates()
    {
        // Each vehicle carries the citation's plate on the day but for one reason only.
        var dealer = await VehicleAsync(plate: "DLR1001", plateType: "DL");
        var removed = await VehicleAsync(plate: "RMV2002");
        await using (var db = CreateDb())
        {
            var plate = await db.VehiclePlates.IgnoreQueryFilters().SingleAsync(p => p.VehicleId == removed);
            db.Entry(plate).Property(nameof(VehiclePlate.RemovedAtUtc)).CurrentValue = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            await db.SaveChangesAsync();
        }
        var ended = await VehicleAsync(plate: "END3003", to: IssueDay.AddDays(-30));
        var byDealer = await CitationAsync(plate: "DLR1001");
        var byRemoved = await CitationAsync(plate: "RMV2002");
        var byEnded = await CitationAsync(plate: "END3003");

        await IndexAsync();

        // A dealer plate still current is no candidate, but holds the plate: for a person.
        var dealerLink = (await LinkAsync(byDealer))!;
        Assert.Equal((CitationVehicleLinkStates.Ambiguous, CitationVehicleLinkReasons.PlateCurrentElsewhere),
            (dealerLink.State, dealerLink.FailureCode));
        // A removed plate counts for nothing, an ended one is no candidate: each citation makes its own vehicle.
        var vehicles = await VehiclesAsync();
        foreach (var (citationId, notThis) in new[] { (byRemoved, removed), (byEnded, ended) })
        {
            var link = (await LinkAsync(citationId))!;
            Assert.Equal(CitationVehicleLinkStates.Linked, link.State);
            Assert.NotEqual(notThis, link.VehicleId);
            Assert.Equal(citationId, vehicles.Single(v => v.Id == link.VehicleId).CreatedFromOwnerId);
        }
        Assert.DoesNotContain(vehicles, v => v.Id == dealer && v.IsDeleted);
    }

    [Fact]
    public async Task ACorrectedMakeOrYear_ThatNoLongerFitsTheVehicleItMade_MakesANewOne_NotAPersonsTask()
    {
        var withState = await CitationAsync();
        var noState = await CitationAsync(noState: true, plate: "NST4004");
        await IndexAsync();
        var firstWithState = (await LinkAsync(withState))!.VehicleId!.Value;
        var firstNoState = (await LinkAsync(noState))!.VehicleId!.Value;

        await using (var db = CreateDb())
        {
            foreach (var row in await db.CitationVehicles.IgnoreQueryFilters()
                         .Where(v => v.CitationId == withState || v.CitationId == noState).ToListAsync())
                row.UpdateDetails(row.PlateNumber, row.PlateStateId, row.PlateYear,
                    row.CitationId == withState ? 2012 : row.ModelYear, row.CitationId == noState ? "Nissan" : row.Make,
                    row.Style, row.Color, false, false);
            await db.SaveChangesAsync();
        }
        var pass = await IndexAsync();

        Assert.Equal((2, 2, 2), (pass.Linked, pass.VehiclesMade, pass.VehiclesRetired));
        var vehicles = await VehiclesAsync();
        foreach (var (citationId, first) in new[] { (withState, firstWithState), (noState, firstNoState) })
        {
            var link = (await LinkAsync(citationId))!;
            Assert.Equal(CitationVehicleLinkStates.Linked, link.State);
            Assert.NotEqual(first, link.VehicleId);
            Assert.True(vehicles.Single(v => v.Id == first).IsDeleted);
        }
        var remade = (await LinkAsync(withState))!.VehicleId;
        Assert.Equal(2012, vehicles.Single(v => v.Id == remade).ModelYear);
    }

    [Fact]
    public async Task ADraft_AndACitationWhoseLockIsHeld_AreLeftAlone()
    {
        var draft = await CitationAsync(issued: false);
        var locked = await CitationAsync(lockedBy: UserA);

        var pass = await IndexAsync();

        Assert.Equal(0, pass.Reached);
        Assert.Null(await LinkAsync(draft));
        Assert.Null(await LinkAsync(locked));
        Assert.Empty(await VehiclesAsync());
    }

    [Fact]
    public async Task NoPlate_IsNotIndexable_AndAnUnknownState_Fails_NeitherRetriedUntilTheRowChanges()
    {
        var noPlate = await CitationAsync(plate: null);
        var badState = await CitationAsync(plateStateId: Guid.NewGuid());

        var first = await IndexAsync();
        Assert.Equal((1, 1), (first.NotIndexable, first.Failed));
        Assert.Equal(CitationVehicleLinkStates.NotIndexable, (await LinkAsync(noPlate))!.State);
        var failed = (await LinkAsync(badState))!;
        Assert.Equal((CitationVehicleLinkStates.Failed, CitationVehicleLinkReasons.PlateStateMissing), (failed.State, failed.FailureCode));

        Assert.Equal(0, (await IndexAsync()).Reached);

        // The officer's correction gives a plate: the citation is taken again.
        await CorrectPlateAsync(noPlate, OtherPlate);
        var again = await IndexAsync();
        Assert.Equal(1, again.Linked);
        Assert.Equal(CitationVehicleLinkStates.Linked, (await LinkAsync(noPlate))!.State);
    }

    [Fact]
    public async Task ARerun_ChangesNothing_AndWritesNoAuditRow()
    {
        await CitationAsync();
        await CitationAsync(plate: OtherPlate);
        await IndexAsync();
        await using (var db = CreateDb())
        {
            var outbox = await db.OutboxMessages.CountAsync();
            var links = JsonSerializer.Serialize(await db.CitationVehicleLinks.IgnoreQueryFilters().AsNoTracking().OrderBy(l => l.CitationId)
                .Select(l => new { l.CitationId, l.State, l.VehicleId, l.Version }).ToListAsync());

            Assert.Equal(0, (await IndexAsync()).Reached);

            await using var after = CreateDb();
            Assert.Equal(outbox, await after.OutboxMessages.CountAsync());
            Assert.Equal(links, JsonSerializer.Serialize(await after.CitationVehicleLinks.IgnoreQueryFilters().AsNoTracking()
                .OrderBy(l => l.CitationId).Select(l => new { l.CitationId, l.State, l.VehicleId, l.Version }).ToListAsync()));
        }
        Assert.Equal(2, (await VehiclesAsync()).Count);
    }

    [Fact]
    public async Task ACorrectedPlate_IsTakenAgain_AndTheVehicleMadeFromTheOldOne_IsRetired()
    {
        var citationId = await CitationAsync();
        await IndexAsync();
        var first = (await LinkAsync(citationId))!.VehicleId!.Value;

        await CorrectPlateAsync(citationId, OtherPlate);
        var pass = await IndexAsync();

        Assert.Equal((1, 1, 1), (pass.Linked, pass.VehiclesMade, pass.VehiclesRetired));
        var vehicles = await VehiclesAsync();
        Assert.True(vehicles.Single(v => v.Id == first).IsDeleted);
        var link = (await LinkAsync(citationId))!;
        Assert.NotEqual(first, link.VehicleId);
        Assert.Equal(OtherPlate, Assert.Single(vehicles.Single(v => v.Id == link.VehicleId).Plates).Number);
        Assert.Equal(OtherPlate, link.PlateNumberRead);
    }

    [Fact]
    public async Task AVehicleAPersonEntered_FromTheCitation_IsNeverRetired()
    {
        var citationId = await CitationAsync();
        var entered = await VehicleAsync(); // a clerk's vehicle, naming the citation as its source
        await using (var db = CreateDb())
        {
            var vehicle = await db.Vehicles.IgnoreQueryFilters().SingleAsync(v => v.Id == entered);
            db.Entry(vehicle).Property(nameof(Vehicle.CreatedFromOwnerType)).CurrentValue = InvolvementOwnerTypes.Citation;
            db.Entry(vehicle).Property(nameof(Vehicle.CreatedFromOwnerId)).CurrentValue = citationId;
            await db.SaveChangesAsync();
        }
        await IndexAsync();
        Assert.Equal(entered, (await LinkAsync(citationId))!.VehicleId);

        await CorrectPlateAsync(citationId, OtherPlate);
        var pass = await IndexAsync();

        Assert.Equal(0, pass.VehiclesRetired);
        Assert.False((await VehiclesAsync()).Single(v => v.Id == entered).IsDeleted);
        Assert.NotEqual(entered, (await LinkAsync(citationId))!.VehicleId);
    }

    [Fact]
    public async Task AHandedBackCitationWithNoPlateState_IsLinkedAgain_NotLeftForAPersonOverItsOwnVehicle()
    {
        var citationId = await CitationAsync(noState: true, plate: "NST4004");
        await IndexAsync();
        var made = (await LinkAsync(citationId))!.VehicleId!.Value;

        await Send(new UnlinkCitationVehicleCommand(citationId));
        var pass = await IndexAsync();

        var link = (await LinkAsync(citationId))!;
        Assert.Equal((CitationVehicleLinkStates.Linked, CitationVehicleLinkers.Indexer), (link.State, link.LinkedBy));
        // The plate alone matched only the vehicle made from this citation: it is made again and the old one retired.
        Assert.Equal(1, pass.VehiclesRetired);
        Assert.Single((await VehiclesAsync()).Where(v => !v.IsDeleted && v.CreatedFromOwnerId == citationId));
        Assert.True((await VehiclesAsync()).Single(v => v.Id == made).IsDeleted);
    }

    [Fact]
    public async Task AVehicleSomeoneElseRelies_On_IsNotRetired()
    {
        // Two citations of the same car: the second links to the vehicle the first made.
        var first = await CitationAsync();
        await IndexAsync();
        var second = await CitationAsync();
        await IndexAsync();
        var vehicleId = (await LinkAsync(first))!.VehicleId!.Value;
        Assert.Equal(vehicleId, (await LinkAsync(second))!.VehicleId);

        await CorrectPlateAsync(first, OtherPlate);
        var pass = await IndexAsync();

        Assert.Equal(0, pass.VehiclesRetired);
        Assert.False((await VehiclesAsync()).Single(v => v.Id == vehicleId).IsDeleted);
    }

    /// <summary>
    /// Roadmap 1.17 PR 4a: the stop an officer recorded with the vehicle the citation made. It holds the vehicle as a report
    /// does: a corrected plate does not retire it, and it keeps its last identifier.
    /// </summary>
    [Fact]
    public async Task AVehicleOnAFieldContact_IsNotRetired_AndKeepsItsLastIdentifier()
    {
        var citationId = await CitationAsync();
        await IndexAsync();
        var vehicleId = (await LinkAsync(citationId))!.VehicleId!.Value;
        await using (var db = CreateDb())
        {
            var place = new LocationFactory().Create(JurisdictionId, "100 Main St", "Austin");
            db.Locations.Add(place);
            await db.SaveChangesAsync();
            var reason = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id;
            await Send(new CreateFieldContactCommand(new FieldContactEntry
            {
                Kind = FieldContactKind.MotorVehicleStop, ReasonId = reason, LocationId = place.Id,
                ContactedAt = new DateTimeOffset(2026, 7, 14, 22, 30, 0, TimeSpan.FromHours(-5)), Vehicles = [new() { VehicleId = vehicleId }],
            }));
        }

        var plateId = Assert.Single((await VehiclesAsync()).Single(v => v.Id == vehicleId).Plates).Id;
        await Send(new AcquireVehicleLockCommand(vehicleId));
        Assert.Equal("vehicle.identity",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(vehicleId, plateId)))).Code);
        await Send(new ReleaseVehicleLockCommand(vehicleId));

        await CorrectPlateAsync(citationId, OtherPlate);
        Assert.Equal(0, (await IndexAsync()).VehiclesRetired);
        Assert.False((await VehiclesAsync()).Single(v => v.Id == vehicleId).IsDeleted);
    }

    [Fact]
    public async Task Off_MarksTheCitationsOff_AndMakesNothing_BackOn_IndexesThem()
    {
        await SetIndexingAsync(AgencyA, VehicleIndexFromCitationsModes.Off);
        var citationId = await CitationAsync();

        var off = await IndexAsync();
        Assert.Equal(1, off.Off);
        Assert.Equal(CitationVehicleLinkStates.Off, (await LinkAsync(citationId))!.State);
        Assert.Empty(await VehiclesAsync());
        Assert.Equal(0, (await IndexAsync()).Reached);

        await SetIndexingAsync(AgencyA, VehicleIndexFromCitationsModes.On);
        var on = await IndexAsync();
        Assert.Equal(1, on.Linked);
        Assert.Equal(CitationVehicleLinkStates.Linked, (await LinkAsync(citationId))!.State);
    }

    [Fact]
    public async Task AUsersLink_IsLeftAlone_UntilHandedBack()
    {
        var mine = await VehicleAsync(plate: "RRR1111");
        var citationId = await CitationAsync(); // no vehicle carries its plate yet

        await Send(new LinkCitationVehicleCommand(citationId, mine));
        var linked = (await LinkAsync(citationId))!;
        Assert.Equal((CitationVehicleLinkStates.Linked, (Guid?)mine, CitationVehicleLinkers.User, (Guid?)UserA),
            (linked.State, linked.VehicleId, linked.LinkedBy, linked.LinkedByUserId));

        await CorrectPlateAsync(citationId, OtherPlate);
        Assert.Equal(0, (await IndexAsync()).Reached);
        Assert.Equal(mine, (await LinkAsync(citationId))!.VehicleId);

        await Send(new UnlinkCitationVehicleCommand(citationId));
        Assert.Equal(CitationVehicleLinkStates.Pending, (await LinkAsync(citationId))!.State);
        await IndexAsync();
        var indexed = (await LinkAsync(citationId))!;
        Assert.Equal((CitationVehicleLinkStates.Linked, CitationVehicleLinkers.Indexer), (indexed.State, indexed.LinkedBy));
        Assert.NotEqual(mine, indexed.VehicleId);
        Assert.False((await VehiclesAsync()).Single(v => v.Id == mine).IsDeleted);
    }

    [Fact]
    public async Task HandingBackTheIndexersLink_IsAudited_AndKeepsTheVehicleItMade()
    {
        var citationId = await CitationAsync();
        await IndexAsync();
        var made = (await LinkAsync(citationId))!.VehicleId!.Value;

        await Send(new UnlinkCitationVehicleCommand(citationId));

        var link = (await LinkAsync(citationId))!;
        Assert.Equal((CitationVehicleLinkStates.Pending, (Guid?)null), (link.State, link.VehicleId));
        await using (var db = CreateDb())
        {
            var handedBack = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.RecordType == "CitationVehicleLink" && a.AggregateId == link.Id
                            && a.ActionType == CitationVehicleLinkStates.Pending)
                .ToListAsync();
            Assert.Equal((Guid?)UserA, Assert.Single(handedBack).UserId);
        }
        Assert.False((await VehiclesAsync()).Single(v => v.Id == made).IsDeleted);

        // The next pass finds the vehicle it made and links it again.
        await IndexAsync();
        var again = (await LinkAsync(citationId))!;
        Assert.Equal((CitationVehicleLinkStates.Linked, (Guid?)made), (again.State, again.VehicleId));
    }

    [Fact]
    public async Task ACorrectionThatRemovesTheVehicle_LetsTheLinkGo_AndRetiresTheVehicleMadeFromIt()
    {
        var linked = await CitationAsync();
        var ambiguous = await CitationAsync(noState: true, plate: "ZZQ9090");
        await VehicleAsync(plate: "ZZQ9090");
        await IndexAsync();
        var made = (await LinkAsync(linked))!.VehicleId!.Value;
        Assert.Equal(CitationVehicleLinkStates.Ambiguous, (await LinkAsync(ambiguous))!.State);

        await using (var db = CreateDb())
        {
            db.CitationVehicles.RemoveRange(await db.CitationVehicles.IgnoreQueryFilters()
                .Where(v => v.CitationId == linked || v.CitationId == ambiguous).ToListAsync());
            await db.SaveChangesAsync();
        }
        var pass = await IndexAsync();

        Assert.Equal((2, 1), (pass.NotIndexable, pass.VehiclesRetired));
        foreach (var citationId in new[] { linked, ambiguous })
        {
            var link = (await LinkAsync(citationId))!;
            Assert.Equal((CitationVehicleLinkStates.NotIndexable, (Guid?)null, (string?)null), (link.State, link.VehicleId, link.PlateNumberRead));
        }
        Assert.True((await VehiclesAsync()).Single(v => v.Id == made).IsDeleted);
        Assert.Empty((await Send(new GetCitationVehiclesToLinkQuery(null))).Items);
        Assert.Equal(0, (await IndexAsync()).Reached);
    }

    [Fact]
    public async Task AVehicleNothingIdentifies_OnACitation_IsNotPutOnAnIncidentToo()
    {
        Guid vehicleId;
        await using (var db = CreateDb())
        {
            var vehicle = new Vehicle(JurisdictionId, AgencyA, new VehicleDetails { MakeCode = "FORD", ModelYear = 2004 }, DateTime.UtcNow.Date);
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync();
            vehicleId = vehicle.Id;
        }
        var citationId = await CitationAsync(plate: null);
        await Send(new LinkCitationVehicleCommand(citationId, vehicleId));

        var incident = await CreateIncidentAsync();
        var role = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            new Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement.LinkVehicleInvolvementCommand(
                Modules.Records.Domain.Common.InvolvementOwnerTypes.Incident, incident, vehicleId, role, null)));
    }

    [Fact]
    public async Task TheToLinkList_HoldsOnlyTheCitationsTheCallersWriteScopeCovers()
    {
        await VehicleAsync(plate: "ZZQ9090");
        var mine = await CitationAsync(noState: true, plate: "ZZQ9090");
        ActAs(UserB, AgencyA);
        var theirs = await CitationAsync(noState: true, plate: "ZZQ9090");
        ActAs(UserA, AgencyA);
        await IndexAsync();

        Assert.Equal(new[] { mine, theirs }.Order(),
            (await Send(new GetCitationVehiclesToLinkQuery(null))).Items.Select(i => i.CitationId).Order());

        ActWith(new HashSet<string>(StringComparer.Ordinal) { Permissions.CitationWrite, Permissions.CitationRead, Permissions.VehicleRead },
            new Dictionary<string, PermissionScope> { [Permissions.CitationWrite] = PermissionScope.Own });
        Assert.Equal(mine, Assert.Single((await Send(new GetCitationVehiclesToLinkQuery(null))).Items).CitationId);
    }

    [Fact]
    public async Task ARestrictedCitationsLink_IsNeitherShown_Listed_NorChanged_ForThoseItIsHiddenFrom()
    {
        await VehicleAsync(plate: "ZZQ9090");
        var hidden = await CitationAsync(noState: true, plate: "ZZQ9090");
        var open = await CitationAsync(noState: true, plate: "ZZQ9090");
        var linkedHidden = await CitationAsync();
        await IndexAsync();
        var vehicleId = (await LinkAsync(linkedHidden))!.VehicleId!.Value;
        await using (var db = CreateDb())
        {
            foreach (var id in new[] { hidden, linkedHidden })
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(id, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation,
                    RecordRestrictions.Sensitive, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }

        // Another user of the agency, who wrote none of them and holds no restricted-record permission.
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string>(StringComparer.Ordinal) { Permissions.CitationRead, Permissions.CitationWrite, Permissions.VehicleRead });
        Assert.Null(await Send(new GetCitationVehicleLinkQuery(hidden)));
        Assert.Null(await Send(new GetCitationVehicleLinkQuery(linkedHidden)));
        Assert.Equal(open, Assert.Single((await Send(new GetCitationVehiclesToLinkQuery(null))).Items).CitationId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCitationVehicleCommand(hidden, vehicleId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UnlinkCitationVehicleCommand(linkedHidden)));
        var reports = await Send(new GetVehicleReportsQuery(vehicleId));
        Assert.Empty(reports!.CitationLinks!);
        Assert.Equal(CitationVehicleLinkStates.Linked, (await LinkAsync(linkedHidden))!.State);
    }

    [Fact]
    public void ADatabaseFailure_IsLeftForTheNextPass_AnyOtherIsRecorded()
    {
        Assert.True(CitationVehicleIndexer.IsDatabaseFailure(new DbUpdateConcurrencyException("conflict")));
        Assert.True(CitationVehicleIndexer.IsDatabaseFailure(new InvalidOperationException("wrapped", new TimeoutException())));
        Assert.False(CitationVehicleIndexer.IsDatabaseFailure(new InvalidOperationException("a fault")));
        Assert.False(CitationVehicleIndexer.IsDatabaseFailure(new FormatException("a value")));
    }

    [Fact]
    public async Task AUserLinksOnlyAnIssuedCitation_WithTheVehicleRead_NotUnderAnotherUsersLock()
    {
        var vehicleId = await VehicleAsync();
        var draft = await CitationAsync(issued: false);
        Assert.Equal("citation.vehicle-link.not-issued",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new LinkCitationVehicleCommand(draft, vehicleId)))).Code);

        var locked = await CitationAsync(lockedBy: UserB);
        Assert.Equal("record.locked",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new LinkCitationVehicleCommand(locked, vehicleId)))).Code);
        Assert.Equal("record.locked",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkCitationVehicleCommand(locked)))).Code);

        var issued = await CitationAsync();
        ActWith(new HashSet<string>(StringComparer.Ordinal) { Permissions.CitationWrite, Permissions.CitationRead });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkCitationVehicleCommand(issued, vehicleId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetCitationVehicleLinkQuery(issued)));
        ActWith(null);

        // Another agency's citation is not found.
        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkCitationVehicleCommand(issued, vehicleId)));
        Assert.Null(await Send(new GetCitationVehicleLinkQuery(issued)));
        ActAs(UserA, AgencyA);
        Assert.Null(await LinkAsync(issued));
    }

    [Fact]
    public async Task TheCitation_ItsDto_AndItsVehicleRow_NeverChange()
    {
        var citationId = await CitationAsync();
        var dto = JsonSerializer.Serialize(await Send(new GetCitationByIdQuery(citationId)));
        var row = await RowAsync(citationId);

        await IndexAsync();
        var made = (await LinkAsync(citationId))!.VehicleId!.Value;
        var other = await VehicleAsync(plate: "RRR1111");
        await Send(new LinkCitationVehicleCommand(citationId, other));
        await Send(new LinkCitationVehicleCommand(citationId, made));
        await Send(new AcquireVehicleLockCommand(made));
        await Send(Versioned(new UpdateVehicleDetailsCommand(made, new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2020, MakeCode = "HOND", PrimaryColorCode = "WHI",
        })));
        await Send(new ReleaseVehicleLockCommand(made));

        Assert.Equal(dto, JsonSerializer.Serialize(await Send(new GetCitationByIdQuery(citationId))));
        Assert.Equal(row, await RowAsync(citationId));
    }

    private async Task<string> RowAsync(Guid citationId)
    {
        await using var db = CreateDb();
        var row = await db.CitationVehicles.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.CitationId == citationId);
        var citation = await db.Citations.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == citationId);
        return JsonSerializer.Serialize(new { row, citation.ContentVersion, citation.RowVersion, citation.ModifiedAt, citation.Version });
    }

    [Fact]
    public async Task TheLink_ShowsHowItWasMade_AndTheToLinkList_HoldsWhatIsLeftForAPerson()
    {
        await VehicleAsync();
        await VehicleAsync();
        var ambiguous = await CitationAsync();
        var failed = await CitationAsync(plateStateId: Guid.NewGuid());
        var linked = await CitationAsync(plate: OtherPlate);
        var draft = await CitationAsync(issued: false);
        await IndexAsync();

        var none = (await Send(new GetCitationVehicleLinkQuery(draft)))!;
        Assert.Equal(CitationVehicleLinkDto.None, none.State);
        var made = (await Send(new GetCitationVehicleLinkQuery(linked)))!;
        Assert.Equal((CitationVehicleLinkStates.Linked, CitationVehicleLinkers.Indexer), (made.State, made.LinkedBy));
        Assert.NotNull(made.VehicleRecordNumber);
        var left = (await Send(new GetCitationVehicleLinkQuery(ambiguous)))!;
        Assert.Equal((CitationVehicleLinkStates.Ambiguous, CitationVehicleLinkReasons.Candidates, (Guid?)null),
            (left.State, left.FailureCode, left.VehicleId));

        var list = await Send(new GetCitationVehiclesToLinkQuery());
        Assert.Equal(new[] { ambiguous, failed }.Order(), list.Items.Select(i => i.CitationId).Order());
        Assert.Equal(failed, Assert.Single((await Send(new GetCitationVehiclesToLinkQuery(CitationVehicleLinkStates.Failed))).Items).CitationId);

        // Kept to the agency.
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetCitationVehiclesToLinkQuery())).Items);
        ActAs(UserA, AgencyA);

        // The list's states only.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new GetCitationVehiclesToLinkQuery(CitationVehicleLinkStates.Linked)));
    }

    [Fact]
    public async Task AVehicleLinkedToACitation_IsNotDeleted_ByAnyAgency_AndKeepsItsLastIdentifier()
    {
        var citationId = await CitationAsync();
        await IndexAsync();
        var vehicleId = (await LinkAsync(citationId))!.VehicleId!.Value;

        ActAs(UserB, AgencyB);
        Assert.Equal("vehicle.in-use",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(vehicleId)))).Code);
        ActAs(UserA, AgencyA);
        Assert.Equal("vehicle.in-use",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteVehicleCommand(vehicleId)))).Code);

        // Its one plate stays: with an incident's vehicle as well, it would be on two reports with nothing to identify it.
        var incident = await CreateIncidentAsync();
        var role = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        await Send(new Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement.LinkVehicleInvolvementCommand(
            Modules.Records.Domain.Common.InvolvementOwnerTypes.Incident, incident, vehicleId, role, null));
        var plateId = Assert.Single((await VehiclesAsync()).Single(v => v.Id == vehicleId).Plates).Id;
        await Send(new AcquireVehicleLockCommand(vehicleId));
        Assert.Equal("vehicle.identity",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveVehiclePlateCommand(vehicleId, plateId)))).Code);
    }

    [Fact]
    public async Task TheVehiclesReports_ListItsCitations_ToThoseWhoReadCitations()
    {
        var citationId = await CitationAsync();
        await IndexAsync();
        var vehicleId = (await LinkAsync(citationId))!.VehicleId!.Value;

        var reports = (await Send(new GetVehicleReportsQuery(vehicleId)))!;
        var listed = Assert.Single(reports.CitationLinks!);
        Assert.Equal((citationId, CitationVehicleLinkers.Indexer), (listed.CitationId, listed.LinkedBy));

        ActWith(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.CitationRead).ToHashSet());
        var withheld = (await Send(new GetVehicleReportsQuery(vehicleId)))!;
        Assert.Null(withheld.CitationLinks);
        Assert.Contains(InvolvementOwnerTypes.Citation, withheld.WithheldReportTypes);
        ActWith(null);

        // Another agency sees the shared vehicle, never this agency's citations.
        ActAs(UserB, AgencyB);
        Assert.Empty((await Send(new GetVehicleReportsQuery(vehicleId)))!.CitationLinks!);
    }

    [Fact]
    public async Task NoPlateTravels_InAnEvent_TheOutbox_OrTheAuditTrail()
    {
        var citationId = await CitationAsync();
        await IndexAsync();
        await CorrectPlateAsync(citationId, OtherPlate);
        await IndexAsync();
        await Send(new UnlinkCitationVehicleCommand(citationId));

        await using var db = CreateDb();
        var outbox = JsonSerializer.Serialize(await db.OutboxMessages.AsNoTracking().Select(m => m.Content).ToListAsync());
        var audit = JsonSerializer.Serialize(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync());
        Assert.Contains("CitationVehicleLink", audit);
        IdentifierLeakAssert.NotInJson(outbox, Plate, OtherPlate);
        IdentifierLeakAssert.NotInJson(audit, Plate, OtherPlate);
    }

    [Fact]
    public async Task TheBackgroundService_IndexesEveryJurisdictionWithIssuedCitations()
    {
        var citationId = await CitationAsync();
        ActAs(Guid.Empty, Guid.Empty);
        var service = new CitationVehicleIndexerService(
            Provider, Options.Create(new CitationVehicleIndexerOptions()), NullLogger<CitationVehicleIndexerService>.Instance);
        await service.RunOnceAsync(CancellationToken.None);
        ActAs(UserA, AgencyA);

        Assert.Equal(CitationVehicleLinkStates.Linked, (await LinkAsync(citationId))!.State);
    }
}

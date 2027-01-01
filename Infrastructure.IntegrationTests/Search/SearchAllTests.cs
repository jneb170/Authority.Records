using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Search;

/// <summary>
/// Roadmap 1.14 PR 3a, search across indices through the real pipeline on SQLite: the report, location, vehicle and
/// property groups found and not found by each reading of the term, ranked; each group only for a caller who reads its
/// type, in an agency for the reports; a record the caller may not see absent and uncounted (another agency's vehicle or
/// item that cannot be told apart, another jurisdiction's); nothing found by a description; one audit row a
/// search naming every row; and the bounds of A6 (waiting for a rebuild). The budget and a failing group are in
/// <see cref="SearchAllBudgetTests"/>; PostgreSQL's plans and case folding in <c>PostgresSearchAllTests</c>.
/// </summary>
public sealed class SearchAllTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly Guid Colleague = Guid.NewGuid();
    private static readonly DefaultLifecyclePolicy<Incident> Policy = new(new DefaultClosePolicy<Incident>());

    // ---- Records ----

    /// <summary>An incident of the acting agency (or <paramref name="jurisdictionId"/>), open unless a draft is asked for.</summary>
    private async Task<(Guid Id, long RecordNumber)> IncidentAsync(
        string number, string cfs = "", string local = "", string description = "Search test incident", bool open = true,
        Guid? jurisdictionId = null)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdictionId ?? JurisdictionId,
            AgencyId = Acting.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, Description = description, CFSNum = cfs, LocalNum = local },
        });
        if (open)
            incident.Open(new UserModificationContext(Acting.UserId), Policy);
        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return (incident.Id, incident.RecordNumber);
    }

    private async Task<(Guid Id, long RecordNumber)> ArrestAsync(string number)
    {
        var nameId = await CreateNameAsync("SEARCHABLE", "SAM");
        var arrest = new Arrest(JurisdictionId, Acting.AgencyId, nameId, new DateTime(2026, 12, 1, 9, 0, 0), number, null);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return (arrest.Id, arrest.RecordNumber);
    }

    private async Task<(Guid Id, long RecordNumber)> CitationAsync(string number)
    {
        var citation = new Citation(JurisdictionId, Acting.AgencyId, "Speeding", new DateTime(2026, 12, 2), number);
        await using var db = CreateDb();
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return (citation.Id, citation.RecordNumber);
    }

    private async Task<(Guid Id, long RecordNumber)> LocationAsync(
        string street, string city, string? number = null, string? zip = null, string? place = null,
        Guid? preDirection = null, Guid? streetType = null, Guid? jurisdictionId = null)
    {
        var location = new LocationFactory().Create(jurisdictionId ?? JurisdictionId, street, city, streetNumber: number, preDirectionId: preDirection,
            streetTypeId: streetType, zip: zip, commonPlaceName: place);
        await using var db = CreateDb();
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return (location.Id, location.RecordNumber);
    }

    private async Task RestrictAsync(Guid recordId, string recordType, RecordRestrictions restriction)
    {
        await using var db = CreateDb();
        db.Set<RestrictedRecord>().Add(new RestrictedRecord(recordId, JurisdictionId, AgencyA, recordType, restriction,
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        await db.SaveChangesAsync();
    }

    private static readonly DateTime Today = new(2026, 12, 1);

    /// <summary>
    /// A vehicle of <paramref name="agencyId"/> (the acting agency by default), with a current plate (state TX), a plate
    /// that came off it and one removed as entered in error, when given. A VIN is taken past its warnings.
    /// </summary>
    private async Task<(Guid Id, long RecordNumber)> VehicleAsync(
        int? year = null, string? make = null, string? model = null, string? vin = null, string? ownerApplied = null,
        string? plate = null, string? pastPlate = null, string? removedPlate = null, Guid? agencyId = null, Guid? jurisdictionId = null)
    {
        var agency = agencyId ?? Acting.AgencyId;
        var vehicle = new Vehicle(jurisdictionId ?? JurisdictionId, agency, new VehicleDetails
        {
            VinState = vin is null ? VehicleVinStates.Unknown : VehicleVinStates.Known,
            Vin = vin,
            ModelYear = year,
            MakeCode = make,
            Model = model,
            OwnerAppliedNumber = ownerApplied,
        }, DateTime.UtcNow.Date, vinOverrideReason: "Search test");
        var context = new UserModificationContext(Acting.UserId);
        if (pastPlate is not null)
        {
            var past = vehicle.RecordPlate(new VehiclePlateDetails { Number = pastPlate, StateUnknown = true }, context, agency, Today);
            vehicle.EndPlate(past.Id, Today, context, Today);
        }
        if (removedPlate is not null)
        {
            var removed = vehicle.RecordPlate(new VehiclePlateDetails { Number = removedPlate, StateUnknown = true }, context, agency, Today);
            vehicle.RemovePlate(removed.Id, context);
        }
        if (plate is not null)
            vehicle.RecordPlate(new VehiclePlateDetails { Number = plate, StateCode = "TX" }, context, agency, Today);
        await using var db = CreateDb();
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        return (vehicle.Id, vehicle.RecordNumber);
    }

    /// <summary>A property item of <paramref name="agencyId"/> (the acting agency by default); identifiable unless it has no number and says so.</summary>
    private async Task<(Guid Id, long RecordNumber)> PropertyAsync(
        string description, string? make = null, string? model = null, string? serial = null, string? ownerApplied = null,
        string? text = null, bool identifiable = true, Guid? agencyId = null, Guid? jurisdictionId = null)
    {
        var item = new PropertyItem(jurisdictionId ?? JurisdictionId, agencyId ?? Acting.AgencyId, new PropertyItemDetails
        {
            PropertyDescriptionCode = description,
            IsIdentifiable = identifiable,
            Make = make,
            Model = model,
            SerialNumberState = serial is null ? PropertySerialStates.None : PropertySerialStates.Known,
            SerialNumber = serial,
            OwnerAppliedNumber = ownerApplied,
            Description = text,
        });
        await using var db = CreateDb();
        db.PropertyItems.Add(item);
        await db.SaveChangesAsync();
        return (item.Id, item.RecordNumber);
    }

    private async Task PicklistItemAsync(string type, string value, string label, bool active = true, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        var item = new PicklistItem(JurisdictionId, agencyId ?? Acting.AgencyId, type, value, label, 1);
        if (!active)
            item.Deactivate();
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
    }

    // ---- Searching ----

    private Task<SearchAllResult> SearchAsync(string term, string? kind = null, int page = 1, int pageSize = 25) =>
        Send(new SearchAllQuery(term, kind, page, pageSize));

    private static SearchResultGroupDto? GroupOf(SearchAllResult result, string kind) => result.Groups.SingleOrDefault(g => g.Kind == kind);

    private static List<Guid> IdsOf(SearchAllResult result, string kind) =>
        GroupOf(result, kind)?.Items.Select(i => i.RecordId).ToList() ?? [];

    private async Task<List<AuditLogReadModel>> SearchRowsAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.RequestName == nameof(SearchAllQuery))
            .OrderBy(a => a.OccurredOnUtc)
            .ToListAsync();
    }

    // ---- Found and not found ----

    [Fact]
    public async Task Each_report_is_found_by_each_of_its_numbers_and_by_its_record_number_and_its_case_by_the_incidents()
    {
        var incident = await IncidentAsync("26-SR00001", cfs: "CFS-77001", local: "LOC-55001");
        var arrest = await ArrestAsync("AR-26-0042");
        var citation = await CitationAsync("CT-26-0099");
        var caseId = await Send(new OpenCaseCommand(incident.Id));

        var byNumber = await SearchAsync("26-sr00001");
        var item = Assert.Single(GroupOf(byNumber, SearchKinds.Incident)!.Items);
        Assert.Equal((incident.Id, incident.RecordNumber, "26-SR00001", "Incident number"), (item.RecordId, item.RecordNumber, item.Title, item.MatchedOn));
        Assert.Equal(["CFS CFS-77001", "Local LOC-55001"], item.Details);
        var caseItem = Assert.Single(GroupOf(byNumber, SearchKinds.Case)!.Items);
        Assert.Equal((caseId, incident.RecordNumber, "26-SR00001", "Incident number"), (caseItem.RecordId, caseItem.RecordNumber, caseItem.Title, caseItem.MatchedOn));

        Assert.Equal("CFS number", Assert.Single(GroupOf(await SearchAsync("CFS-77001"), SearchKinds.Incident)!.Items).MatchedOn);
        Assert.Equal("Local number", Assert.Single(GroupOf(await SearchAsync("loc-55001"), SearchKinds.Incident)!.Items).MatchedOn);
        // A run inside the number, as typed from a partial memory of it.
        Assert.Equal([incident.Id], IdsOf(await SearchAsync("SR0000"), SearchKinds.Incident));

        var arrestItem = Assert.Single(GroupOf(await SearchAsync("ar-26-0042"), SearchKinds.Arrest)!.Items);
        Assert.Equal((arrest.Id, "AR-26-0042", "Arrest number"), (arrestItem.RecordId, arrestItem.Title, arrestItem.MatchedOn));
        var citationItem = Assert.Single(GroupOf(await SearchAsync("CT-26-0099"), SearchKinds.Citation)!.Items);
        Assert.Equal((citation.Id, "CT-26-0099", "Citation number", "Pending"),
            (citationItem.RecordId, citationItem.Title, citationItem.MatchedOn, citationItem.Status));

        // The record number alone: each type's own, matched as the record number.
        foreach (var (kind, (id, recordNumber)) in new[]
                 {
                     (SearchKinds.Incident, incident), (SearchKinds.Arrest, arrest), (SearchKinds.Citation, citation),
                     (SearchKinds.Case, (caseId, incident.RecordNumber)), // a case's number is its incident's
                 })
        {
            var found = GroupOf(await SearchAsync(recordNumber.ToString()), kind)!.Items.Single(i => i.RecordId == id);
            Assert.Equal("Record number", found.MatchedOn);
        }

        var nothing = await SearchAsync("26-ZZ99999");
        Assert.Empty(nothing.Groups);
        Assert.Equal(
            [SearchKinds.Incident, SearchKinds.Arrest, SearchKinds.Citation, SearchKinds.FieldContact, SearchKinds.Case, SearchKinds.Person, SearchKinds.Organization,
                SearchKinds.Location, SearchKinds.Vehicle, SearchKinds.Property],
            nothing.SearchedKinds);
    }

    [Fact]
    public async Task Reports_rank_the_exact_number_then_a_prefix_then_a_run_inside_then_the_newest()
    {
        var inside = await IncidentAsync("AX-1001");
        var olderPrefix = await IncidentAsync("X-1000");
        var exact = await IncidentAsync("X-100");
        var newerPrefix = await IncidentAsync("X-1002");

        Assert.Equal([exact.Id, newerPrefix.Id, olderPrefix.Id, inside.Id], IdsOf(await SearchAsync("x-100"), SearchKinds.Incident));
    }

    [Fact]
    public async Task Without_a_kind_a_group_shows_the_agencys_number_and_says_there_are_more_and_with_one_it_is_counted_and_paged()
    {
        var ids = new List<Guid>();
        for (var i = 1; i <= 7; i++)
            ids.Add((await IncidentAsync($"MORE-{i:D4}")).Id);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.SearchResultsPerGroup, "5"));

        var all = GroupOf(await SearchAsync("MORE-"), SearchKinds.Incident)!;
        Assert.Equal(5, all.Items.Count);
        Assert.Equal((5, true), (all.Count, all.CountIsCapped));

        var kind = await SearchAsync("MORE-", SearchKinds.Incident, page: 2, pageSize: 3);
        Assert.Equal([SearchKinds.Incident], kind.SearchedKinds);
        var group = Assert.Single(kind.Groups);
        Assert.Equal((7, false), (group.Count, group.CountIsCapped));
        // Newest first, so the second page of three holds the fourth, third and second written.
        Assert.Equal([ids[3], ids[2], ids[1]], group.Items.Select(i => i.RecordId));
    }

    [Fact]
    public async Task With_a_kind_a_group_counts_to_the_cap_and_a_page_past_it_or_past_any_number_is_empty()
    {
        // Ten to a save: one save of all of them took minutes, its cost growing far faster than the number of reports.
        foreach (var batch in Enumerable.Range(1, SearchAllHandler.KindCap + 1).Chunk(10))
        {
            await using var db = CreateDb();
            foreach (var i in batch)
            {
                db.Incidents.Add(new IncidentFactory().Create(new CreateIncidentRequest
                {
                    JurisdictionId = JurisdictionId,
                    AgencyId = AgencyA,
                    Details = new IncidentDetails { IncidentNum = $"CAP-{i:D4}", Description = "Cap", CFSNum = "", LocalNum = "" },
                }));
            }
            await db.SaveChangesAsync();
        }

        var first = Assert.Single((await SearchAsync("CAP-", SearchKinds.Incident, page: 1, pageSize: 200)).Groups);
        Assert.Equal((200, true, 200), (first.Count, first.CountIsCapped, first.Items.Count));
        var past = Assert.Single((await SearchAsync("CAP-", SearchKinds.Incident, page: 2, pageSize: 200)).Groups);
        Assert.Equal((200, true), (past.Count, past.CountIsCapped));
        Assert.Empty(past.Items);
        Assert.Empty(Assert.Single((await SearchAsync("CAP-", SearchKinds.Incident, page: int.MaxValue, pageSize: 200)).Groups).Items);
    }

    [Fact]
    public async Task A_location_is_found_by_number_and_street_by_city_by_place_by_zip_and_by_record_number()
    {
        var mall = await LocationAsync("Elm", "Plano", number: "4512", zip: "75074", place: "Collin Creek Mall");
        await LocationAsync("Oak", "Allen", number: "4512", zip: "75002");

        Assert.Equal([mall.Id], IdsOf(await SearchAsync("4512 elm"), SearchKinds.Location));
        Assert.Equal([mall.Id], IdsOf(await SearchAsync("PLANO"), SearchKinds.Location));
        Assert.Equal([mall.Id], IdsOf(await SearchAsync("75074"), SearchKinds.Location));
        var byPlace = Assert.Single(GroupOf(await SearchAsync("collin creek"), SearchKinds.Location)!.Items);
        Assert.Equal(("4512 Elm", "Place name"), (byPlace.Title, byPlace.MatchedOn));
        Assert.Equal(["Collin Creek Mall", "Plano 75074"], byPlace.Details);
        Assert.Equal("Record number",
            GroupOf(await SearchAsync(mall.RecordNumber.ToString()), SearchKinds.Location)!.Items.Single(i => i.RecordId == mall.Id).MatchedOn);

        // Every word must match, each somewhere in the address (A4).
        Assert.Null(GroupOf(await SearchAsync("4512 Elm Allen"), SearchKinds.Location));
        Assert.Equal(2, GroupOf(await SearchAsync("4512"), SearchKinds.Location)!.Count);
    }

    /// <summary>Roadmap 1.12 PR 4: D7 left out an intersection's second street and a place's other names.</summary>
    [Fact]
    public async Task A_location_is_found_by_its_cross_street_and_by_any_of_its_names_which_the_row_then_shows()
    {
        async Task<Guid> CreateAsync(CreateLocationCommand command)
        {
            var number = await Send(command);
            await using var db = CreateDb();
            return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
        }
        var (street, avenue) = (await RoleAsync(PicklistTypes.StreetType, "St"), await RoleAsync(PicklistTypes.StreetType, "Ave"));
        var corner = await CreateAsync(new("15th", "Plano", StreetTypeId: street, Kind: LocationKinds.Intersection, CrossStreetName: "Jupiter", CrossStreetTypeId: avenue));
        var market = await CreateAsync(new("Preston Rd", "Plano", "6001", Kind: LocationKinds.Address, PlaceNames: ["Walmart Neighborhood Market", "Sam\u2019s Caf\u00e9"]));
        await CreateAsync(new("Jupiterian Way", "Allen", "5", Kind: LocationKinds.Address));

        foreach (var term in new[] { "15th jupiter", "Jupiter Ave 15th St", "jupiter avenue plano" })
            Assert.Equal([corner], IdsOf(await SearchAsync(term), SearchKinds.Location));
        Assert.Null(GroupOf(await SearchAsync("jupiter street allen"), SearchKinds.Location));

        foreach (var term in new[] { "sams cafe", "SAM\u2019S", "caf\u00e9 plano", "6001 cafe" })
        {
            var row = Assert.Single(GroupOf(await SearchAsync(term), SearchKinds.Location)!.Items);
            Assert.Equal((market, "6001 Preston Rd"), (row.RecordId, row.Title));
            Assert.Equal(["Walmart Neighborhood Market", "Sam\u2019s Caf\u00e9", "Plano"], row.Details);
        }
        Assert.Equal("Place name", Assert.Single(GroupOf(await SearchAsync("sams cafe"), SearchKinds.Location)!.Items).MatchedOn);
        // A mark inside the first name's word is no matter either.
        var diner = await CreateAsync(new("Preston Rd", "Plano", "6003", Kind: LocationKinds.Address, PlaceNames: ["Wendy\u2019s"]));
        foreach (var term in new[] { "wendys", "Wendy\u2019s", "wendy" })
            Assert.Equal([diner], IdsOf(await SearchAsync(term), SearchKinds.Location));
        // Nor one before a word that is looked for only at its start, or whole.
        var mall = await CreateAsync(new("Preston Rd", "Plano", "6005", Kind: LocationKinds.Address, PlaceNames: ["Val/Bo's Food-Court"]));
        foreach (var term in new[] { "bo food", "food court", "food ct" })
            Assert.Equal(term == "food ct" ? [] : [mall], IdsOf(await SearchAsync(term), SearchKinds.Location));
        // The first name is on every row, and another only where it says why the row is there.
        Assert.Equal(["Walmart Neighborhood Market", "Plano"], Assert.Single(GroupOf(await SearchAsync("walmart"), SearchKinds.Location)!.Items).Details);
    }

    [Fact]
    public async Task An_address_with_its_direction_and_street_type_abbreviated_or_spelled_out_finds_the_same_location()
    {
        var east = await RoleAsync(PicklistTypes.Direction, "E");
        var street = await RoleAsync(PicklistTypes.StreetType, "St");
        var location = await LocationAsync("14th", "Austin", number: "909", preDirection: east, streetType: street);
        await LocationAsync("14th", "Austin", number: "909", preDirection: await RoleAsync(PicklistTypes.Direction, "W"), streetType: street);

        Assert.Equal([location.Id], IdsOf(await SearchAsync("909 E 14th St"), SearchKinds.Location));
        Assert.Equal([location.Id], IdsOf(await SearchAsync("909 East 14th Street"), SearchKinds.Location));
        Assert.Equal([location.Id], IdsOf(await SearchAsync("909 e. 14th st."), SearchKinds.Location));
        Assert.Equal("909 E 14th St", Assert.Single(GroupOf(await SearchAsync("909 East 14th"), SearchKinds.Location)!.Items).Title);
        Assert.Null(GroupOf(await SearchAsync("909 E 14th Ave"), SearchKinds.Location));
    }

    [Fact]
    public async Task A_direction_typed_finds_its_own_side_of_the_street_whatever_letter_the_city_or_street_begins_with()
    {
        var north = await RoleAsync(PicklistTypes.Direction, "N");
        var south = await RoleAsync(PicklistTypes.Direction, "S");
        var street = await RoleAsync(PicklistTypes.StreetType, "St");
        var southMain = await LocationAsync("Main", "San Antonio", number: "100", preDirection: south, streetType: street);
        await LocationAsync("Main", "San Antonio", number: "100", preDirection: north, streetType: street);
        var southSunset = await LocationAsync("Sunset", "Seguin", number: "200", preDirection: south, streetType: street);
        await LocationAsync("Sunset", "Seguin", number: "200", preDirection: north, streetType: street);
        // Stored without the ids, its direction and type in the street name: found by the text, as typed.
        var typedIn = await LocationAsync("S Main St", "Schertz", number: "300");

        // A direction or street type in the text is matched as a whole word: "S" is not the start of San Antonio or
        // Sunset here, while a name that holds the word is found whatever ids its location carries.
        var road = await RoleAsync(PicklistTypes.StreetType, "Rd");
        var stPaul = await LocationAsync("St Paul", "Dallas", number: "400", streetType: road);
        var richland = await LocationAsync("Main", "North Richland Hills", number: "10", preDirection: south);
        var highway = await LocationAsync("Highway 75 Service", "Allen", number: "500", streetType: road);
        var dotted = await LocationAsync("St. Paul", "Dallas", number: "401");

        Assert.Equal([southMain.Id], IdsOf(await SearchAsync("100 S Main St"), SearchKinds.Location));
        Assert.Equal([southMain.Id], IdsOf(await SearchAsync("100 South Main"), SearchKinds.Location));
        Assert.Equal([southSunset.Id], IdsOf(await SearchAsync("200 S Sunset"), SearchKinds.Location));
        Assert.Equal([typedIn.Id], IdsOf(await SearchAsync("300 S Main St"), SearchKinds.Location));
        Assert.Equal([stPaul.Id], IdsOf(await SearchAsync("400 St Paul"), SearchKinds.Location));
        Assert.Equal([dotted.Id], IdsOf(await SearchAsync("401 St Paul"), SearchKinds.Location));
        Assert.Equal([richland.Id], IdsOf(await SearchAsync("10 Main North Richland"), SearchKinds.Location));
        Assert.Equal([highway.Id], IdsOf(await SearchAsync("Highway 75"), SearchKinds.Location));
    }

    [Fact]
    public async Task The_street_typed_comes_before_streets_that_hold_it()
    {
        var belmont = await LocationAsync("Belmont", "Plano", number: "1");
        var elmwood = await LocationAsync("Elmwood", "Plano", number: "2");
        var elm = await LocationAsync("Elm", "Plano", number: "3");

        Assert.Equal([elm.Id, elmwood.Id, belmont.Id], IdsOf(await SearchAsync("Elm"), SearchKinds.Location));
        // A street number with a letter is no street name: the street after it still ranks.
        var lettered = await LocationAsync("Belmont", "Plano", number: "3b");
        var elm3b = await LocationAsync("Elm", "Plano", number: "3b");
        Assert.Equal([elm3b.Id, lettered.Id], IdsOf(await SearchAsync("3b elm"), SearchKinds.Location));
    }

    [Fact]
    public async Task A_short_word_matches_only_the_start_of_a_word()
    {
        var route = await LocationAsync("FM 544", "Wylie", number: "200");
        await LocationAsync("Lavon Dr", "Wylie", number: "201");

        // "FM" begins a word of the street; "on" is inside "Lavon" but begins no word, so it matches nothing.
        Assert.Equal([route.Id], IdsOf(await SearchAsync("FM 544"), SearchKinds.Location));
        Assert.Null(GroupOf(await SearchAsync("Wylie on"), SearchKinds.Location));
        Assert.Equal(2, GroupOf(await SearchAsync("Wylie"), SearchKinds.Location)!.Count);
    }

    [Fact]
    public async Task A_vehicle_is_found_by_its_plates_a_plate_pattern_its_vin_and_its_end_its_owner_applied_number_and_its_record_number()
    {
        await PicklistItemAsync(PicklistTypes.VehicleMake, "HOND", "Honda");
        var accord = await VehicleAsync(2003, "HOND", "Accord", vin: "1HGCM82633A004352", ownerApplied: "TX-ENG-4471",
            plate: "KLM4821", pastPlate: "OLD7733", removedPlate: "REM5512");
        await VehicleAsync(2003, "HOND", "Civic", plate: "KLX4821");

        var byPlate = Assert.Single(GroupOf(await SearchAsync("klm 4821"), SearchKinds.Vehicle)!.Items);
        Assert.Equal((accord.Id, "2003 Honda Accord", "Plate"), (byPlate.RecordId, byPlate.Title, byPlate.MatchedOn));
        Assert.Equal(["Plate KLM4821 (TX)", "VIN 1HGCM82633A004352"], byPlate.Details);
        // A plate that came off the vehicle is still its plate; the row shows the current one.
        var byPast = Assert.Single(GroupOf(await SearchAsync("OLD7733"), SearchKinds.Vehicle)!.Items);
        Assert.Equal((accord.Id, "Other plate"), (byPast.RecordId, byPast.MatchedOn));
        // A plate pattern as on the plate search: ? one character, * any run.
        Assert.Equal(2, GroupOf(await SearchAsync("KL?4821"), SearchKinds.Vehicle)!.Count);
        Assert.Equal([accord.Id], IdsOf(await SearchAsync("KLM48*"), SearchKinds.Vehicle));
        // A plate removed as entered in error is never searched.
        Assert.Null(GroupOf(await SearchAsync("REM5512"), SearchKinds.Vehicle));

        Assert.Equal("VIN", Assert.Single(GroupOf(await SearchAsync("1hgcm82633a004352"), SearchKinds.Vehicle)!.Items).MatchedOn);
        Assert.Equal("VIN", Assert.Single(GroupOf(await SearchAsync("A004352"), SearchKinds.Vehicle)!.Items).MatchedOn);
        Assert.Equal("Owner-applied number", Assert.Single(GroupOf(await SearchAsync("eng-4471"), SearchKinds.Vehicle)!.Items).MatchedOn);
        Assert.Equal("Record number",
            GroupOf(await SearchAsync(accord.RecordNumber.ToString()), SearchKinds.Vehicle)!.Items.Single(i => i.RecordId == accord.Id).MatchedOn);
    }

    [Fact]
    public async Task Make_and_model_with_a_year_find_that_vehicle_and_not_every_vehicle_of_the_make()
    {
        var f150 = await VehicleAsync(2015, "FORD", "F150");
        var olderF150 = await VehicleAsync(2012, "FORD", "F150");
        var ranger = await VehicleAsync(2015, "FORD", "Ranger");
        var silverado = await VehicleAsync(2015, "CHEV", "Silverado 1500");

        var found = Assert.Single(GroupOf(await SearchAsync("2015 Ford F150"), SearchKinds.Vehicle)!.Items);
        Assert.Equal((f150.Id, "Year, make or model"), (found.RecordId, found.MatchedOn));
        // A make by its code or the start of its name in the NCIC table the labels fall back to, ignoring case.
        Assert.Equal([ranger.Id, olderF150.Id, f150.Id], IdsOf(await SearchAsync("ford"), SearchKinds.Vehicle));
        Assert.Equal([ranger.Id, f150.Id], IdsOf(await SearchAsync("FORD 2015"), SearchKinds.Vehicle));
        // 1500 is no model year (A4: only 1900 to next year), so it is the model's.
        Assert.Equal([silverado.Id], IdsOf(await SearchAsync("Chevrolet 1500"), SearchKinds.Vehicle));
        Assert.Equal([olderF150.Id, f150.Id], IdsOf(await SearchAsync("f150"), SearchKinds.Vehicle));
        // Every word must match the same vehicle.
        Assert.Null(GroupOf(await SearchAsync("Chevrolet F150"), SearchKinds.Vehicle));
    }

    [Fact]
    public async Task A_vehicle_or_item_typed_whole_ranks_before_a_newer_one_the_term_only_partly_matches()
    {
        // Older first, so newest-first alone would put each partial match on top.
        var platedOlder = await VehicleAsync(2010, "FORD", "Exacta", plate: "KRN4821");
        var pastPlateNewer = await VehicleAsync(2020, "FORD", "Exacta", plate: "XYZ1000", pastPlate: "KRN4821");
        var numberedOlder = await VehicleAsync(2011, "FORD", "Exacta", ownerApplied: "RK-7000");
        var numberedNewer = await VehicleAsync(2021, "FORD", "Exacta", ownerApplied: "XRK-70001");
        var serialOlder = await PropertyAsync("26", "Acme", "Router", serial: "SN-55555");
        var serialNewer = await PropertyAsync("26", "Acme", "Router", serial: "XSN-555551");

        Assert.Equal([platedOlder.Id, pastPlateNewer.Id], IdsOf(await SearchAsync("KRN4821"), SearchKinds.Vehicle));
        Assert.Equal([numberedOlder.Id, numberedNewer.Id], IdsOf(await SearchAsync("RK7000"), SearchKinds.Vehicle));
        Assert.Equal([serialOlder.Id, serialNewer.Id], IdsOf(await SearchAsync("SN55555"), SearchKinds.Property));

        // One word that could be a plate: a vehicle found by its model is not said to be found by another plate.
        Assert.All(GroupOf(await SearchAsync("Exacta"), SearchKinds.Vehicle)!.Items,
            item => Assert.Equal("Year, make or model", item.MatchedOn));
    }

    [Fact]
    public async Task A_percent_sign_or_underscore_in_a_vehicle_or_item_word_matches_only_itself()
    {
        await VehicleAsync(2015, "FORD", "F150");
        var underscored = await VehicleAsync(2015, "FORD", "F_50 Special");
        await PropertyAsync("26", "Acme", "Router");
        var percent = await PropertyAsync("26", "Ac%e Labs", "Router");

        Assert.Equal([underscored.Id], IdsOf(await SearchAsync("f_50"), SearchKinds.Vehicle));
        // A word of two characters, the start of a word only.
        Assert.Equal([underscored.Id], IdsOf(await SearchAsync("ford f_"), SearchKinds.Vehicle));
        Assert.Equal([percent.Id], IdsOf(await SearchAsync("ac%e"), SearchKinds.Property));
    }

    [Fact]
    public async Task A_make_of_more_than_one_word_is_found_typed_whole_with_a_space_or_a_hyphen()
    {
        var defender = await VehicleAsync(2019, "LNDR", "Defender");
        var benz = await VehicleAsync(2019, "MERZ", "C300");
        var royce = await VehicleAsync(2019, "ROL", "Ghost");

        // NCIC names them LAND ROVER, MERCEDES BENZ and ROLLS-ROYCE.
        var found = Assert.Single(GroupOf(await SearchAsync("Land Rover Defender"), SearchKinds.Vehicle)!.Items);
        Assert.Equal((defender.Id, "Year, make or model"), (found.RecordId, found.MatchedOn));
        Assert.Equal([defender.Id], IdsOf(await SearchAsync("land rover"), SearchKinds.Vehicle));
        Assert.Equal([benz.Id], IdsOf(await SearchAsync("2019 Mercedes-Benz C300"), SearchKinds.Vehicle));
        Assert.Equal([benz.Id], IdsOf(await SearchAsync("Mercedes Benz"), SearchKinds.Vehicle));
        Assert.Equal([royce.Id], IdsOf(await SearchAsync("Rolls Royce Ghost"), SearchKinds.Vehicle));
        Assert.Equal([royce.Id], IdsOf(await SearchAsync("rolls-royce"), SearchKinds.Vehicle));
        // A make's later word alone begins no make's name, and a run is of words beside each other.
        Assert.Null(GroupOf(await SearchAsync("Rover Defender"), SearchKinds.Vehicle));
        Assert.Null(GroupOf(await SearchAsync("Land Defender Rover"), SearchKinds.Vehicle));
    }

    [Fact]
    public async Task A_word_of_one_or_two_characters_matches_the_start_of_a_word_of_the_model_or_make()
    {
        var mustang = await VehicleAsync(2015, "FORD", "Mustang GT");
        await VehicleAsync(2015, "FORD", "Agtron");
        var laptop = await PropertyAsync("26", "LG", "Gram 17");
        await PropertyAsync("26", "Bulgari", "Serpenti");
        var watch = await PropertyAsync("26", "Garmin", "Fenix 7 Pro");

        Assert.Equal([mustang.Id], IdsOf(await SearchAsync("Ford GT"), SearchKinds.Vehicle));
        Assert.Equal([laptop.Id], IdsOf(await SearchAsync("lg gram"), SearchKinds.Property));
        // "lg" inside Bulgari is not the start of a word.
        Assert.Null(GroupOf(await SearchAsync("lg serpenti"), SearchKinds.Property));
        Assert.Equal([watch.Id], IdsOf(await SearchAsync("fenix 7"), SearchKinds.Property));
    }

    [Fact]
    public async Task A_make_the_agency_added_to_its_picklist_is_found_by_the_start_of_its_label()
    {
        await PicklistItemAsync(PicklistTypes.VehicleMake, "QFMW", "Quillfeather Motor Works");
        var own = await VehicleAsync(2024, "QFMW", "Gust");

        Assert.Equal([own.Id], IdsOf(await SearchAsync("quillfeather gust"), SearchKinds.Vehicle));
        Assert.Equal("2024 Quillfeather Motor Works Gust", Assert.Single(GroupOf(await SearchAsync("QFMW"), SearchKinds.Vehicle)!.Items).Title);
    }

    [Fact]
    public async Task Another_agencys_own_make_is_found_by_its_code_and_never_by_that_agencys_label()
    {
        await PicklistItemAsync(PicklistTypes.VehicleMake, "ZQXW", "Zebrafinch Coachworks", agencyId: AgencyB);
        var shared = await VehicleAsync(2021, "ZQXW", "Glide", plate: "ZQX1001", agencyId: AgencyB);

        // Its label is that agency's: another reads only its own make items, so the word names no make here.
        Assert.Null(GroupOf(await SearchAsync("Zebrafinch"), SearchKinds.Vehicle));
        Assert.Equal([shared.Id], IdsOf(await SearchAsync("ZQXW"), SearchKinds.Vehicle));
        Assert.Equal([shared.Id], IdsOf(await SearchAsync("zqxw glide"), SearchKinds.Vehicle));

        ActAs(UserB, AgencyB);
        Assert.Equal([shared.Id], IdsOf(await SearchAsync("Zebrafinch"), SearchKinds.Vehicle));
    }

    [Fact]
    public async Task A_make_the_agency_no_longer_offers_still_finds_the_vehicles_that_carry_it()
    {
        await PicklistItemAsync(PicklistTypes.VehicleMake, "QFMW", "Quillfeather Motor Works", active: false);
        var kept = await VehicleAsync(2020, "QFMW", "Gust");

        Assert.Equal([kept.Id], IdsOf(await SearchAsync("quillfeather"), SearchKinds.Vehicle));
    }

    [Fact]
    public async Task A_property_item_is_found_by_a_serial_or_owner_applied_run_its_make_and_model_and_its_record_number()
    {
        var gun = await PropertyAsync(NibrsCodes.PropertyFirearms, "Glock", "G19", serial: "BKX-R449", text: "Black pistol, scratched grip");
        var phone = await PropertyAsync("26", "Apple", "iPhone 14", ownerApplied: "DL 88231");

        var bySerial = Assert.Single(GroupOf(await SearchAsync("kxr44"), SearchKinds.Property)!.Items);
        Assert.Equal((gun.Id, NibrsCodes.PropertyDescription.MeaningOf(NibrsCodes.PropertyFirearms), "Serial number"),
            (bySerial.RecordId, bySerial.Title, bySerial.MatchedOn));
        Assert.Equal(["Glock G19", "Serial BKX-R449"], bySerial.Details);
        Assert.Equal("Owner-applied number", Assert.Single(GroupOf(await SearchAsync("DL88231"), SearchKinds.Property)!.Items).MatchedOn);
        Assert.Equal("Make or model", Assert.Single(GroupOf(await SearchAsync("GLOCK"), SearchKinds.Property)!.Items).MatchedOn);
        Assert.Equal([phone.Id], IdsOf(await SearchAsync("apple iphone"), SearchKinds.Property));
        Assert.Equal([phone.Id], IdsOf(await SearchAsync("iPhone 14"), SearchKinds.Property));
        Assert.Null(GroupOf(await SearchAsync("Apple G19"), SearchKinds.Property));
        Assert.Equal("Record number",
            GroupOf(await SearchAsync(gun.RecordNumber.ToString()), SearchKinds.Property)!.Items.Single(i => i.RecordId == gun.Id).MatchedOn);
        // The description is free text (D9): never searched.
        Assert.Empty((await SearchAsync("scratched pistol")).Groups);
    }

    // ---- What the caller may see ----

    [Fact]
    public async Task Restricted_deleted_and_other_agency_reports_are_absent_and_uncounted()
    {
        var shown = await IncidentAsync("HID-00001");
        var sensitive = await IncidentAsync("HID-00002");
        var internalOne = await IncidentAsync("HID-00003");
        var deleted = await IncidentAsync("HID-00004", open: false);
        await Send(new SoftDeleteIncidentCommand(deleted.Id));
        await RestrictAsync(sensitive.Id, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive);
        await RestrictAsync(internalOne.Id, RestrictableRecordTypes.Incident, RecordRestrictions.Internal);
        var juvenile = await ArrestAsync("HID-A0001");
        await RestrictAsync(juvenile.Id, RestrictableRecordTypes.Arrest, RecordRestrictions.Juvenile);
        var acting = Acting;
        ActAs(acting.UserId, AgencyB);
        await IncidentAsync("HID-00005");

        // A colleague who qualifies for no restriction, and may list deleted incidents.
        ActAs(Colleague, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.IncidentDelete });
        var result = await SearchAsync("HID-");
        var incidents = GroupOf(result, SearchKinds.Incident)!;
        Assert.Equal([shown.Id], incidents.Items.Select(i => i.RecordId));
        Assert.Equal((1, false), (incidents.Count, incidents.CountIsCapped));
        Assert.Null(GroupOf(result, SearchKinds.Arrest));
        Assert.Null(GroupOf(await SearchAsync(sensitive.RecordNumber.ToString()), SearchKinds.Incident));

        // The juvenile arrest's author qualifies for it (roadmap 1.3), as on every other surface.
        ActAs(acting.UserId, AgencyA);
        ActWith(Officer);
        Assert.Equal([juvenile.Id], IdsOf(await SearchAsync("HID-A0001"), SearchKinds.Arrest));
    }

    [Fact]
    public async Task Another_agencys_arrest_citation_and_case_and_a_restricted_citation_or_case_are_absent_and_uncounted()
    {
        var arrest = await ArrestAsync("OTH-A0001");
        var citation = await CitationAsync("OTH-C0001");
        var incident = await IncidentAsync("OTH-I0001");
        var caseId = await Send(new OpenCaseCommand(incident.Id));
        var restrictedCitation = await CitationAsync("OTH-C0002");
        await RestrictAsync(restrictedCitation.Id, RestrictableRecordTypes.Citation, RecordRestrictions.Juvenile);
        // A case follows its incident's restriction.
        var sensitive = await IncidentAsync("OTH-I0002");
        await Send(new OpenCaseCommand(sensitive.Id));
        await RestrictAsync(sensitive.Id, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive);
        var acting = Acting;
        ActAs(acting.UserId, AgencyB);
        await ArrestAsync("OTH-A0002");
        await CitationAsync("OTH-C0003");
        var theirs = await IncidentAsync("OTH-I0003");
        await Send(new OpenCaseCommand(theirs.Id));

        ActAs(Colleague, AgencyA);
        ActWith(Officer);
        var result = await SearchAsync("OTH-");
        Assert.Equal([arrest.Id], IdsOf(result, SearchKinds.Arrest));
        Assert.Equal([citation.Id], IdsOf(result, SearchKinds.Citation));
        Assert.Equal([incident.Id], IdsOf(result, SearchKinds.Incident));
        Assert.Equal([caseId], IdsOf(result, SearchKinds.Case));
        Assert.All(result.Groups, g => Assert.Equal((1, false), (g.Count, g.CountIsCapped)));
    }

    [Fact]
    public async Task An_arrest_or_citation_outside_the_callers_read_scope_is_absent()
    {
        var myArrest = await ArrestAsync("OWN-A0001");
        var myCitation = await CitationAsync("OWN-C0001");
        ActAs(Colleague, AgencyA);
        await ArrestAsync("OWN-A0002");
        await CitationAsync("OWN-C0002");

        ActAs(UserA, AgencyA);
        ActWith(Officer, new Dictionary<string, PermissionScope>
        {
            [Permissions.ArrestRead] = PermissionScope.Own, [Permissions.CitationRead] = PermissionScope.Own,
        });
        var result = await SearchAsync("OWN-");
        Assert.Equal([myArrest.Id], IdsOf(result, SearchKinds.Arrest));
        Assert.Equal([myCitation.Id], IdsOf(result, SearchKinds.Citation));
    }

    [Fact]
    public async Task A_report_outside_the_callers_read_scope_is_absent()
    {
        var mine = await IncidentAsync("SCOPE-0001");
        ActAs(Colleague, AgencyA);
        await IncidentAsync("SCOPE-0002");

        ActAs(UserA, AgencyA);
        ActWith(Officer, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        var result = await SearchAsync("SCOPE-");
        Assert.Equal([mine.Id], IdsOf(result, SearchKinds.Incident));
        Assert.Equal(1, GroupOf(result, SearchKinds.Incident)!.Count);
    }

    [Fact]
    public async Task A_case_whose_incident_was_voided_or_deleted_is_not_found_and_the_voided_incident_is()
    {
        var voided = await IncidentAsync("CASEV-0001");
        await Send(new OpenCaseCommand(voided.Id));
        await Send(new VoidIncidentCommand(voided.Id, "Duplicate of another report"));
        var deleted = await IncidentAsync("CASED-0001");
        await Send(new OpenCaseCommand(deleted.Id));
        // An opened incident cannot be deleted through the application; this covers one deleted some other way.
        await using (var db = CreateDb())
        {
            (await db.Incidents.SingleAsync(i => i.Id == deleted.Id)).SoftDelete(UserA);
            await db.SaveChangesAsync();
        }

        var result = await SearchAsync("CASEV-0001");
        Assert.Equal([voided.Id], IdsOf(result, SearchKinds.Incident));
        Assert.Null(GroupOf(result, SearchKinds.Case));
        Assert.Empty((await SearchAsync("CASED-0001")).Groups);
    }

    [Fact]
    public async Task Without_a_types_read_its_group_is_neither_searched_nor_shown()
    {
        await CitationAsync("CT-NOREAD-1");
        await LocationAsync("Noread Ln", "Plano", number: "12");
        await VehicleAsync(2020, "FORD", "Noreadster");
        await PropertyAsync("26", "Noreadco", "X1");
        Assert.Equal(4, (await SearchAsync("NOREAD")).Groups.Count);

        ActWith(new HashSet<string>(Officer.Except([Permissions.CitationRead, Permissions.LocationRead, Permissions.VehicleRead, Permissions.PropertyRead])));
        var result = await SearchAsync("NOREAD");
        Assert.Empty(result.Groups);
        Assert.DoesNotContain(SearchKinds.Citation, result.SearchedKinds);
        Assert.DoesNotContain(SearchKinds.Location, result.SearchedKinds);
        Assert.DoesNotContain(SearchKinds.Vehicle, result.SearchedKinds);
        Assert.DoesNotContain(SearchKinds.Property, result.SearchedKinds);
        Assert.Empty((await SearchAsync("Noreadster", SearchKinds.Vehicle)).SearchedKinds);

        var asked = await SearchAsync("CT-NOREAD-1", SearchKinds.Citation);
        Assert.Empty(asked.Groups);
        Assert.Empty(asked.SearchedKinds);
    }

    [Fact]
    public async Task Without_records_read_the_search_is_refused_and_audited_as_denied()
    {
        ActWith(new HashSet<string>(Officer.Except([Permissions.RecordsRead])));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SearchAsync("26-H00001"));

        Assert.Equal(AuditOutcomes.Denied, Assert.Single(await SearchRowsAsync()).Outcome);
    }

    [Fact]
    public async Task A_user_working_in_no_agency_gets_no_report_or_name_group_no_agency_only_vehicle_or_item_and_no_other_jurisdictions_location()
    {
        await IncidentAsync("ELMNA-0001");
        var ours = await LocationAsync("Elmna", "Plano", number: "7");
        await LocationAsync("Elmna", "Plano", number: "7", jurisdictionId: Guid.NewGuid());
        var identified = await VehicleAsync(2019, "TOYT", "Elmnacar", ownerApplied: "EL-0001", agencyId: AgencyA);
        var agencyOnly = await VehicleAsync(2018, "TOYT", "Elmnacar", agencyId: AgencyA);
        var identifiable = await PropertyAsync("26", "Elmnaco", serial: "EL-77001", agencyId: AgencyA);
        var cannotBeToldApart = await PropertyAsync("77", "Elmnaco", identifiable: false, agencyId: AgencyA);

        Assert.Equal([ours.Id], IdsOf(await SearchAsync("Elmna"), SearchKinds.Location));
        Assert.Equal([agencyOnly.Id, identified.Id], IdsOf(await SearchAsync("Elmna"), SearchKinds.Vehicle));
        Assert.Equal([cannotBeToldApart.Id, identifiable.Id], IdsOf(await SearchAsync("Elmna"), SearchKinds.Property));

        ActAs(UserA, Guid.Empty);
        var result = await SearchAsync("ELMNA");
        Assert.Equal([SearchKinds.Location, SearchKinds.Vehicle, SearchKinds.Property], result.SearchedKinds);
        Assert.Equal([ours.Id], IdsOf(result, SearchKinds.Location));
        Assert.Equal([identified.Id], IdsOf(result, SearchKinds.Vehicle));
        Assert.Equal(1, GroupOf(result, SearchKinds.Vehicle)!.Count);
        Assert.Equal([identifiable.Id], IdsOf(result, SearchKinds.Property));
        Assert.Equal(1, GroupOf(result, SearchKinds.Property)!.Count);
        Assert.Null(GroupOf(await SearchAsync(agencyOnly.RecordNumber.ToString()), SearchKinds.Vehicle));
    }

    [Fact]
    public async Task Another_agencys_vehicle_or_item_that_cannot_be_told_apart_is_absent_and_uncounted_and_its_identified_ones_are_found()
    {
        var ours = await VehicleAsync(2019, "TOYT", "Quokkamobile");
        var shared = await VehicleAsync(2018, "TOYT", "Quokkamobile", ownerApplied: "QK-0001", agencyId: AgencyB);
        var theirs = await VehicleAsync(2017, "TOYT", "Quokkamobile", agencyId: AgencyB);
        var ourItem = await PropertyAsync("77", "Quokkabank", identifiable: false);
        var sharedItem = await PropertyAsync("26", "Quokkabank", serial: "QB-77812", agencyId: AgencyB);
        var theirItem = await PropertyAsync("77", "Quokkabank", identifiable: false, agencyId: AgencyB);

        var result = await SearchAsync("quokka");
        var vehicles = GroupOf(result, SearchKinds.Vehicle)!;
        Assert.Equal([shared.Id, ours.Id], vehicles.Items.Select(i => i.RecordId));
        Assert.Equal((2, false), (vehicles.Count, vehicles.CountIsCapped));
        var items = GroupOf(result, SearchKinds.Property)!;
        Assert.Equal([sharedItem.Id, ourItem.Id], items.Items.Select(i => i.RecordId));
        Assert.Equal((2, false), (items.Count, items.CountIsCapped));
        Assert.Null(GroupOf(await SearchAsync(theirs.RecordNumber.ToString()), SearchKinds.Vehicle));
        Assert.Null(GroupOf(await SearchAsync(theirItem.RecordNumber.ToString()), SearchKinds.Property));

        // The agency that entered them finds them.
        ActAs(UserB, AgencyB);
        Assert.Equal([theirs.Id, shared.Id], IdsOf(await SearchAsync("quokka"), SearchKinds.Vehicle));
    }

    [Fact]
    public async Task Another_jurisdictions_vehicle_its_plates_and_its_items_are_found_by_no_reading()
    {
        var other = Guid.NewGuid();
        var vehicle = await VehicleAsync(2016, "NISS", "Altimaxa", vin: "1N4AL3AP8GC123456", ownerApplied: "OJ-55120",
            plate: "OJX5512", pastPlate: "OJP4410", jurisdictionId: other);
        var item = await PropertyAsync("26", "Sonyx", "Bravia", serial: "OJS-99187", ownerApplied: "OJ-77123", jurisdictionId: other);
        await using (var db = CreateDb())
        {
            Assert.True(await db.VehicleReadModels.IgnoreQueryFilters().AnyAsync(v => v.Id == vehicle.Id));
            Assert.True(await db.PropertyItemReadModels.IgnoreQueryFilters().AnyAsync(p => p.Id == item.Id));
        }

        foreach (var term in new[]
                 {
                     "OJX5512", "OJP4410", "OJX55*", "1N4AL3AP8GC123456", "GC123456", "OJ-55120", "Nissan Altimaxa",
                     "OJS99187", "OJ-77123", "Sonyx Bravia", vehicle.RecordNumber.ToString(), item.RecordNumber.ToString(),
                 })
            Assert.Empty((await SearchAsync(term)).Groups);
    }

    [Fact]
    public async Task A_word_only_in_a_description_finds_nothing()
    {
        await IncidentAsync("26-DESC-001", description: "Zebracorn taken from the garage");

        Assert.Empty((await SearchAsync("Zebracorn")).Groups);
    }

    // ---- Audit ----

    [Fact]
    public async Task Each_search_writes_its_own_row_naming_every_row_shown_with_an_identifier_run_tokenized()
    {
        var incident = await IncidentAsync("AUD-0001");
        var location = await LocationAsync("Audley", "Plano", number: "300");
        var vehicle = await VehicleAsync(2021, "TOYT", "Audax");
        var item = await PropertyAsync("26", "Audiotech", "A1");
        var person = await CreateNameAsync("Audsley", "Mara");
        var business = await CreateNameAsync("Audio Works", null, nameType: NameTypes.Business);

        await SearchAsync("AUD");
        await SearchAsync("AUD");

        var rows = await SearchRowsAsync();
        Assert.Equal(2, rows.Count);
        await using (var db = CreateDb())
        {
            foreach (var row in rows)
            {
                Assert.Equal((nameof(AuditKind.Search), AuditOutcomes.Succeeded), (row.Category, row.Outcome));
                var subjects = await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(s => s.AuditEntryId == row.Id)
                    .Select(s => new { s.RecordType, s.RecordId }).ToListAsync();
                Assert.Equal(
                    new[]
                    {
                        (AuditSubjects.Incident, incident.Id), (AuditSubjects.Location, location.Id),
                        (AuditSubjects.Name, person), (AuditSubjects.Name, business),
                        (AuditSubjects.PropertyItem, item.Id), (AuditSubjects.Vehicle, vehicle.Id),
                    }.OrderBy(s => s.Item1, StringComparer.Ordinal).ThenBy(s => s.Item2),
                    subjects.Select(s => (s.RecordType, s.RecordId!.Value))
                        .OrderBy(s => s.RecordType, StringComparer.Ordinal).ThenBy(s => s.Value));
            }
        }

        await SearchAsync("123-45-6789");
        var shaped = (await SearchRowsAsync()).Last();
        IdentifierLeakAssert.NotInJson(shaped.Payload!, "6789", "123-45");
    }

    // ---- Waiting for a rebuild (A6) ----

    [Fact]
    public async Task A_search_waits_for_a_rebuild_of_the_read_models_and_then_answers()
    {
        Task<SearchAllResult> search;
        using (RebuildReadModelsHandler.Begin(JurisdictionId))
        {
            search = SearchAsync("WAIT-0001");
            // Written while the rebuild runs: found only by a search that waited for it to end.
            await IncidentAsync("WAIT-0001");
        }

        Assert.Single(IdsOf(await search, SearchKinds.Incident));
    }
}

using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Queries.SearchLocations;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Roadmap 1.12 PR 4 through the real pipeline on SQLite: every way a location is saved gives it its match keys (D31), what each filter
/// of the Locations list finds (D13), and that a protected person's own place is found by no name of its own for a caller who may not
/// see theirs, in the list, its export, the older search and the search box (the field contact search's part is
/// <c>FieldContactSearchTests</c>'). PostgreSQL's translation is <c>PostgresQuerySweepTests</c>' and its plans <c>PostgresSearchAllTests</c>'.
/// </summary>
public sealed class LocationSearchFlowTests : MasterIndexHarness
{
    private const string Surname = "Pseudovictim";
    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private async Task<Guid> CreateAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
    }

    private async Task<(int? Number, string? Street, string? Cross, string? City, string? Unit, string Names)> KeysAsync(Guid id)
    {
        await using var db = CreateDb();
        var record = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == id);
        var row = await db.LocationReadModels.AsNoTracking().SingleAsync(l => l.Id == id);
        Assert.Equal((record.StreetNumberValue, record.StreetKey, record.CrossStreetKey), (row.StreetNumberValue, row.StreetKey, row.CrossStreetKey));
        var names = await db.LocationPlaceNames.AsNoTracking().Where(n => n.LocationId == id).OrderBy(n => n.SortOrder).Select(n => n.NameKey).ToListAsync();
        return (record.StreetNumberValue, record.StreetKey, record.CrossStreetKey, record.CityKey, record.UnitKey, string.Join('|', names));
    }

    private async Task<List<Guid>> ListAsync(GetLocationsPageQuery query)
    {
        var page = await Send(query with { PageSize = 100 });
        Assert.Equal(page.Items.Count, page.TotalCount);
        return page.Items.Select(l => l.Id).ToList();
    }

    private async Task<HashSet<Guid>> FoundAsync(GetLocationsPageQuery query) => [.. await ListAsync(query)];

    // ---- The keys (D31) ----

    [Fact]
    public async Task Every_way_a_location_is_saved_gives_it_its_keys_and_a_rebuild_keeps_them()
    {
        var (north, street, avenue) = (await RoleAsync(PicklistTypes.Direction, "N"), await RoleAsync(PicklistTypes.StreetType, "St"), await RoleAsync(PicklistTypes.StreetType, "Ave"));

        var made = await CreateAsync(new CreateLocationCommand("Main", "San Jos\u00e9", "1234-1240", PreDirectionId: north, StreetTypeId: street,
            AptSuite: "Apt 4", Kind: LocationKinds.Address, PlaceNames: ["Joe's & Sons", "The Annex"]));
        Assert.Equal((1234, "N MAIN ST", null, "SAN JOSE", "4", "JOES AND SONS|THE ANNEX"), await KeysAsync(made));

        await Send(Versioned(new SaveLocationCommand(made, LocationKinds.Intersection, "15th", "Plano", StreetTypeId: street,
            CrossStreetName: "K", CrossStreetTypeId: avenue, PlaceNames: ["The Corner"])));
        Assert.Equal((null, "15TH ST", "K AVE", "PLANO", null, "THE CORNER"), await KeysAsync(made));

        var older = await CreateAsync(new CreateLocationCommand("Elm St", "Plano", "10"));
        await Send(Versioned(new UpdateLocationDetailsCommand(older, "north elm street", "Allen", "12B", CommonPlaceName: "Elm House")));
        Assert.Equal((12, "N ELM ST", null, "ALLEN", null, "ELM HOUSE"), await KeysAsync(older));

        var name = await CreateNameAsync("Sample", "John");
        await Send(new AcquireNameLockCommand(name));
        var scanned = await Send(new AddLicenseAddressToNameCommand(name, "77 Oak Street", "Apt 9", "Austin", null, null, null, null));
        Assert.True(scanned.LocationCreated);
        await using (var db = CreateDb())
        {
            var id = await db.Locations.Where(l => l.RecordNumber == scanned.LocationRecordNumber).Select(l => l.Id).SingleAsync();
            Assert.Equal((77, "OAK ST", null, "AUSTIN", "9", ""), await KeysAsync(id));
        }

        await Send(new RebuildReadModelsCommand());
        Assert.Equal((null, "15TH ST", "K AVE", "PLANO", null, "THE CORNER"), await KeysAsync(made));
        Assert.Equal((12, "N ELM ST", null, "ALLEN", null, "ELM HOUSE"), await KeysAsync(older));
    }

    // ---- The list's filters (D13) ----

    [Fact]
    public async Task The_address_box_finds_a_street_however_it_was_recorded_or_typed_and_an_intersection_by_either_or_both()
    {
        var (north, street, avenue) = (await RoleAsync(PicklistTypes.Direction, "N"), await RoleAsync(PicklistTypes.StreetType, "St"), await RoleAsync(PicklistTypes.StreetType, "Ave"));
        var items = await CreateAsync(new CreateLocationCommand("Main", "Plano", "100", PreDirectionId: north, StreetTypeId: street, Kind: LocationKinds.Address));
        var text = await CreateAsync(new CreateLocationCommand("North Main St.", "Plano", "200", Kind: LocationKinds.Address));
        var domain = await CreateAsync(new CreateLocationCommand("Domain", "Plano", "300", Kind: LocationKinds.Address));
        var corner = await CreateAsync(new CreateLocationCommand("15th", "Plano", StreetTypeId: street, Kind: LocationKinds.Intersection,
            CrossStreetName: "K", CrossStreetTypeId: avenue));
        var other = await CreateAsync(new CreateLocationCommand("15th", "Plano", StreetTypeId: street, Kind: LocationKinds.Intersection,
            CrossStreetName: "Avenue N"));

        foreach (var typed in new[] { "north main street", "N Main St", "n. main st", "N MAIN" })
            Assert.Equal([items, text], await FoundAsync(new(AddressContains: typed)));
        // Part of the text as ever, wherever it stands, and the number before the street.
        Assert.Equal([items, text, domain], await FoundAsync(new(AddressContains: "main")));
        Assert.Equal([text], await FoundAsync(new(AddressContains: "200 north main")));

        Assert.Equal([corner, other], await FoundAsync(new(AddressContains: "15TH STREET")));
        Assert.Equal([corner], await FoundAsync(new(AddressContains: "k ave")));
        foreach (var typed in new[] { "15th St & K Ave", "K Avenue and 15th Street", "k ave / 15th", "15th at K", "K Ave @ 15th St" })
            Assert.Equal([corner], await FoundAsync(new(AddressContains: typed)));
        Assert.Empty(await FoundAsync(new(AddressContains: "15th St & Main St")));
        // What LIKE takes for a wildcard is punctuation here.
        foreach (var wildcard in new[] { "%", "_", "1_th", "M%n" })
            Assert.Empty(await FoundAsync(new(AddressContains: wildcard)));
    }

    [Fact]
    public async Task A_range_of_street_numbers_is_on_the_street_alone_and_counts_by_the_leading_digits()
    {
        var ids = new Dictionary<string, Guid>();
        foreach (var number in new[] { "1198", "1200", "1234-1240", "1250B", "1251", "N54W16164" })
            ids[number] = await CreateAsync(new CreateLocationCommand("Main St", "Plano", number, Kind: LocationKinds.Address));
        ids["elsewhere"] = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "1210", Kind: LocationKinds.Address, PlaceNames: ["Main St Diner"]));
        ids["none"] = await CreateAsync(new CreateLocationCommand("Main St", "Plano", Kind: LocationKinds.Address));

        Assert.Equal([ids["1200"], ids["1234-1240"], ids["1250B"]], await FoundAsync(new(AddressContains: "main street", StreetNumberFrom: 1200, StreetNumberTo: 1250)));
        Assert.Equal([ids["1198"], ids["1200"]], await FoundAsync(new(AddressContains: "main", StreetNumberTo: 1200)));
        Assert.Equal([ids["1251"]], await FoundAsync(new(AddressContains: "main", StreetNumberFrom: 1251)));
        Assert.Contains(ids["elsewhere"], await FoundAsync(new(StreetNumberFrom: 1210, StreetNumberTo: 1210)));
        // Without a range the box also reads the place's names.
        Assert.Contains(ids["elsewhere"], await FoundAsync(new(AddressContains: "main st")));
    }

    [Fact]
    public async Task A_kind_a_cross_street_and_any_of_a_places_names_are_filters_of_their_own()
    {
        var corner = await CreateAsync(new CreateLocationCommand("15th St", "Plano", Kind: LocationKinds.Intersection, CrossStreetName: "K Ave"));
        var turned = await CreateAsync(new CreateLocationCommand("K Avenue", "Plano", Kind: LocationKinds.Intersection, CrossStreetName: "Legacy Dr"));
        var house = await CreateAsync(new CreateLocationCommand("K Ave", "Plano", "1520", Kind: LocationKinds.Address));
        var market = await CreateAsync(new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace,
            PlaceNames: ["Walmart Neighborhood Market", "Caf\u00e9 O'Lay"]));

        Assert.Equal([corner, turned], await FoundAsync(new(CrossStreet: "k ave")));
        Assert.Equal([corner], await FoundAsync(new(AddressContains: "15th", CrossStreet: "K Ave")));
        Assert.Equal([corner, turned], await FoundAsync(new(Kind: LocationKinds.Intersection)));
        Assert.Equal([house], await FoundAsync(new(AddressContains: "K Ave", Kind: LocationKinds.Address)));

        foreach (var typed in new[] { "walmart", "neighborhood-market", "cafe olay", "Caf\u00e9 O\u2019Lay" })
            Assert.Equal([market], await FoundAsync(new(PlaceName: typed)));
        Assert.Equal([market], await FoundAsync(new(AddressContains: "cafe")));
        // The common place name stays the first alone.
        Assert.Equal([market], await FoundAsync(new(CommonPlaceName: "WALMART")));
        Assert.Empty(await FoundAsync(new(CommonPlaceName: "cafe")));
    }

    [Fact]
    public async Task Around_a_point_the_places_within_the_distance_come_nearest_first()
    {
        async Task<Guid> AtAsync(double latitude, double longitude) => await CreateAsync(new CreateLocationCommand("", "", Kind: LocationKinds.CoordinatesOnly,
            Latitude: latitude, Longitude: longitude, CoordinateSource: "Gps"));
        // At this latitude 0.001 degrees are 111 m north to south and 93 m east to west.
        var here = await AtAsync(33.02, -96.7);
        var east = await AtAsync(33.02, -96.699);
        var north = await AtAsync(33.021, -96.7);
        // In the box of 120 m and out of its circle.
        var corner = await AtAsync(33.021, -96.699);
        var far = await AtAsync(33.03, -96.7);
        await CreateAsync(new CreateLocationCommand("Main St", "Plano", "1", Kind: LocationKinds.Address));

        var near = new GetLocationsPageQuery(SortField: LocationListSortFields.Distance, SortDescending: false, NearLatitude: 33.02, NearLongitude: -96.7, RadiusMeters: 120);
        Assert.Equal([here, east, north], await ListAsync(near));
        Assert.Equal([here, east, north, corner], await ListAsync(near with { RadiusMeters = 150 }));
        Assert.Equal([far, corner, north, east, here], await ListAsync(near with { RadiusMeters = 1_200, SortDescending = true }));
        Assert.Equal([here], await ListAsync(near with { RadiusMeters = 10 }));
        Assert.Equal([north, east, here], await ListAsync(near with { SortField = LocationListSortFields.RecordNumber, SortDescending = true }));
    }

    [Fact]
    public async Task The_older_search_ignores_case_and_reads_the_keys()
    {
        var id = await CreateAsync(new CreateLocationCommand("North Main St", "Plano", "200", Zip: "75074", Kind: LocationKinds.Address, PlaceNames: ["City Hall", "The Annex"]));

        foreach (var query in new SearchLocationsQuery[]
                 {
                     new(AddressContains: "n MAIN street"), new(AddressContains: "200 north main"), new(AddressContains: "annex"),
                     new(City: "PLANO", Zip: "750"), new(CommonPlaceName: "city hall"),
                 })
            Assert.Equal([id], (await Send(query)).Select(l => l.Id));
        Assert.Empty(await Send(new SearchLocationsQuery(AddressContains: "elm")));
    }

    // ---- A protected person's own place (1.27, 1.14 D12) ----

    private sealed record Home(Guid HomeId, Guid SceneId, Guid IncidentId);

    /// <summary>
    /// Alma Pseudovictim, who has a pseudonym on an incident at a place named for her family, and her home, whose second name is hers.
    /// Another place holds the same word and is nobody's.
    /// </summary>
    private async Task<Home> HomeAsync()
    {
        ActWith(Holder);
        var victim = await CreateNameAsync(Surname, "Alma", new DateTime(1980, 6, 1));
        await Send(new SaveNameAliasCommand(victim, null, null, "Quellinger", "Almie", null));
        await Send(new AcquireNameLockCommand(victim));
        var address = await Send(new AddLicenseAddressToNameCommand(victim, "4512 Harborview Ln", null, "Plano", null, null, null, null));
        Guid home;
        await using (var db = CreateDb())
            home = await db.Locations.Where(l => l.RecordNumber == address.LocationRecordNumber).Select(l => l.Id).SingleAsync();
        await Send(Versioned(new SaveLocationCommand(home, LocationKinds.Address, "Harborview Ln", "Plano", "4512",
            PlaceNames: ["The blue house", "Quellinger residence"])));

        var scene = await CreateAsync(new CreateLocationCommand("Lakeside Dr", "Plano", "9", Kind: LocationKinds.Address, PlaceNames: ["Pseudovictims' ranch"]));
        var incident = await CreateIncidentAsync(open: true, NextIncidentNumber("26-LSF"));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, scene));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return new(home, scene, incident);
    }

    /// <summary>What every search by a typed name finds: the list by each of its name filters, its export, the older search and the search box.</summary>
    private async Task<HashSet<Guid>> FoundByNameAsync(string typed)
    {
        var found = new HashSet<Guid>();
        foreach (var query in new GetLocationsPageQuery[] { new(PlaceName: typed), new(CommonPlaceName: typed), new(AddressContains: typed) })
        {
            found.UnionWith(await FoundAsync(query));
            found.UnionWith((await Send(new ExportLocationListCommand(query))).Records.Select(r => r.Id));
        }
        foreach (var query in new SearchLocationsQuery[] { new(CommonPlaceName: typed), new(AddressContains: typed) })
            found.UnionWith((await Send(query)).Select(l => l.Id));
        found.UnionWith(await BoxAsync(typed));
        return found;
    }

    private async Task<List<Guid>> BoxAsync(string typed) =>
        (await Send(new SearchAllQuery(typed, SearchKinds.Location, 1, 25))).Groups.SingleOrDefault(g => g.Kind == SearchKinds.Location)?.Items.Select(i => i.RecordId).ToList() ?? [];

    [Fact]
    public async Task A_protected_persons_place_is_found_by_no_name_of_theirs_and_still_by_its_street()
    {
        var home = await HomeAsync();
        var elsewhere = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "12", Kind: LocationKinds.Address, PlaceNames: ["Quellinger Elementary"]));
        // The holder finds both by name, so a miss below is the rule's.
        Assert.Equal([home.HomeId, elsewhere], await FoundByNameAsync("quellinger"));
        Assert.Equal([home.SceneId], await FoundByNameAsync("Pseudovictim"));
        Assert.Equal([home.HomeId], await FoundByNameAsync("blue house"));

        ActWith(NonHolder);
        Assert.Equal([elsewhere], await FoundByNameAsync("quellinger"));
        Assert.Empty(await FoundByNameAsync("Pseudovictim"));
        Assert.Empty(await FoundByNameAsync("Quellinger residence"));
        // Not by another of the names either, which the page then shows beside hers.
        Assert.Empty(await FoundByNameAsync("blue house"));
        // The index stays open: its street finds it.
        Assert.Equal([home.HomeId], await FoundAsync(new(AddressContains: "harborview")));
        Assert.Equal([home.HomeId], await FoundAsync(new(AddressContains: "harborview", StreetNumberFrom: 4512, StreetNumberTo: 4512)));
        Assert.Equal([home.HomeId], await BoxAsync("4512 Harborview"));
        // But not with her name beside the street, which would confirm that it is hers.
        Assert.Empty(await BoxAsync("4512 Harborview Quellinger"));
        Assert.Empty(await FoundAsync(new(AddressContains: "harborview", PlaceName: "quellinger")));

        // An agency whose screens show true names, as one outside Texas may, leaves nothing out.
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "OK"));
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off));
            await db.SaveChangesAsync();
        }
        ActWith(NonHolder);
        Assert.Equal([home.HomeId, elsewhere], await FoundByNameAsync("quellinger"));
    }

    [Fact]
    public async Task What_a_holder_typed_is_kept_only_as_its_token_where_it_showed_such_a_place()
    {
        var home = await HomeAsync();
        var plain = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "12", Kind: LocationKinds.Address, PlaceNames: ["Zebra Diner"]));

        _audit.Clear();
        Assert.Equal([home.HomeId], await FoundAsync(new(PlaceName: "Quellinger")));
        Assert.Equal([home.HomeId], await BoxAsync("Quellinger"));
        Assert.Equal([home.HomeId], (await Send(new SearchLocationsQuery(AddressContains: "Quellinger"))).Select(l => l.Id));
        Assert.Equal(3, _audit.Entries.Count);
        Assert.All(_audit.Entries, e => Assert.DoesNotContain("Quellinger", e.Payload + e.Message, StringComparison.OrdinalIgnoreCase));

        _audit.Clear();
        Assert.Equal([plain], await FoundAsync(new(PlaceName: "Zebra")));
        Assert.Equal([plain], await BoxAsync("Zebra"));
        Assert.All(_audit.Entries, e => Assert.Contains("Zebra", e.Payload));
    }

    [Fact]
    public async Task A_caller_in_no_agency_finds_no_place_by_its_name()
    {
        var named = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "12", Kind: LocationKinds.Address, PlaceNames: ["Zebra Diner"]));
        ActWith(NonHolder);
        Assert.Equal([named], await FoundAsync(new(PlaceName: "zebra")));

        ActAs(UserA, Guid.Empty);
        ActWith(NonHolder);
        Assert.Empty(await FoundAsync(new(PlaceName: "zebra")));
        Assert.Equal([named], await FoundAsync(new(AddressContains: "oak")));
    }
}

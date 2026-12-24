using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Locations.Queries.FindLocationMatches;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The location index's duplicate check through the real pipeline (roadmap 1.12, D12): what the search for matches finds and in what order,
/// what a save asks about and of whom, what its audit rows keep, and that neither tells a caller a protected person's name they may not
/// see. The rules themselves are <c>LocationMatcherTests</c>', PostgreSQL's translation <c>PostgresQuerySweepTests</c>'.
/// </summary>
public sealed class LocationDuplicateFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Without(Permissions.RecordsPseudonym);

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private static IReadOnlySet<string> Without(params string[] permissions) => Permissions.Agency.Except(permissions).ToHashSet();

    private static readonly CreateLocationCommand Main = new("N Main St", "Plano", "123", Zip: "75074", Kind: LocationKinds.Address);
    private static readonly CreateLocationCommand Park = new("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Haggard Park", "The Old Green"]);

    private async Task<Guid> CreateAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
    }

    private async Task<int> CountAsync()
    {
        await using var db = CreateDb();
        return await db.Locations.CountAsync();
    }

    private async Task<Guid> StateAsync(string code)
    {
        await using var db = CreateDb();
        var item = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.State, code, code, 1);
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    /// <summary>The ids that the change row of the location's last create or save says were confirmed as other places; null when it says nothing.</summary>
    private async Task<IReadOnlyList<Guid>?> ConfirmedOnTheRowAsync(Guid locationId)
    {
        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == locationId && a.RecordType == AuditSubjects.Location)
            .OrderByDescending(a => a.AggregateVersion).FirstAsync();
        using var payload = JsonDocument.Parse(row.Payload);
        return payload.RootElement.TryGetProperty(nameof(LocationCreatedDomainEvent.ConfirmedDifferentFrom), out var ids) && ids.ValueKind == JsonValueKind.Array
            ? [.. ids.EnumerateArray().Select(i => i.GetGuid())]
            : null;
    }

    private static string Codes(LocationMatchDto match) => string.Join(' ', match.Evidence.Select(e => e.Code));

    // ---- The search for matches ----

    [Fact]
    public async Task Matches_are_found_however_they_were_written_the_strong_ones_first()
    {
        var (north, street, avenue) = (await RoleAsync(PicklistTypes.Direction, "N"), await RoleAsync(PicklistTypes.StreetType, "St"), await RoleAsync(PicklistTypes.StreetType, "Ave"));
        var flat = await CreateAsync(Main with { AptSuite = "Apt 5" });
        var typed = await CreateAsync(Main with { StreetAddress = "north main street", City = "PLANO", Zip = "75074-1234" });
        var shop = await CreateAsync(Main with { Kind = LocationKinds.NamedPlace, PlaceNames = ["Joe's Diner"] });
        var parts = await CreateAsync(new CreateLocationCommand("Main", "Plano", "0123", PreDirectionId: north, StreetTypeId: street, Zip: "75023", Kind: LocationKinds.Address));
        await CreateAsync(Main with { StreetNumber = "123B" });
        await CreateAsync(Main with { City = "Allen", Zip = "75002" });

        var found = await Send(new FindLocationMatchesQuery(StreetNumber: "123", StreetAddress: "n. main st", City: "plano", Zip: "75074"));

        Assert.Equal([(typed, "SAME_ADDRESS"), (parts, "SAME_ADDRESS DIFFERENT_ZIP"), (flat, "SAME_BUILDING"), (shop, "SAME_STREET_ADDRESS")],
            found.Select(m => (m.LocationId, Codes(m))));
        Assert.Equal([MatchStrength.Strong, MatchStrength.Strong, MatchStrength.Supporting, MatchStrength.Supporting], found.Select(m => m.Strength));
        Assert.Equal([false, true, false, false], found.Select(m => m.HasConflicts));
        Assert.Equal(("0123 N Main St", null, "Plano", "75023", LocationKinds.Address), (found[1].StreetLine, found[1].Unit, found[1].City, found[1].Zip, found[1].Kind));
        Assert.Equal("Apt 5", found[2].Unit);
        Assert.Equal(["Joe's Diner"], found[3].PlaceNames);

        // The unit is the one of the building; the building itself is another location.
        Assert.Equal((flat, "SAME_ADDRESS"), (await Send(new FindLocationMatchesQuery(
            StreetNumber: "123", StreetAddress: "N Main St", UnitType: "APT", AptSuite: "#5", City: "Plano"))).Select(m => (m.LocationId, Codes(m))).First());

        // So is that of a grid number, which begins with a letter.
        var grid = await CreateAsync(Main with { StreetNumber = "N54W16164", AptSuite = "1" });
        Assert.Equal([(grid, "SAME_BUILDING")], (await Send(new FindLocationMatchesQuery(
            StreetNumber: "n54 w16164", StreetAddress: "N Main St", AptSuite: "2", City: "Plano"))).Select(m => (m.LocationId, Codes(m))));

        var corner = await CreateAsync(new CreateLocationCommand("15th", "Plano", StreetTypeId: street, Kind: LocationKinds.Intersection, CrossStreetName: "K", CrossStreetTypeId: avenue));
        Assert.Equal([(corner, "SAME_INTERSECTION")], (await Send(new FindLocationMatchesQuery(
            LocationKinds.Intersection, StreetAddress: "K Avenue", CrossStreetName: "15th Street", City: "Plano"))).Select(m => (m.LocationId, Codes(m))));

        // The one being edited is no duplicate of itself.
        Assert.Empty(await Send(new FindLocationMatchesQuery(LocationKinds.Intersection, StreetAddress: "K Avenue", CrossStreetName: "15th Street", City: "Plano", ExcludeLocationId: corner)));
        // Another jurisdiction has an index of its own.
        await using (var db = CreateDb())
            await db.Locations.Where(l => l.Id == corner).ExecuteUpdateAsync(s => s.SetProperty(l => l.JurisdictionId, Guid.NewGuid()));
        Assert.Empty(await Send(new FindLocationMatchesQuery(LocationKinds.Intersection, StreetAddress: "K Avenue", CrossStreetName: "15th Street", City: "Plano")));
    }

    [Fact]
    public async Task A_place_is_found_by_any_of_its_names_and_a_point_by_what_is_within_15_meters()
    {
        var park = await CreateAsync(Park with { Latitude = 33.0198, Longitude = -96.6989 });
        await CreateAsync(Park with { City = "Allen" });
        var office = await CreateAsync(Main with { PlaceNames = ["The Old Green"], StateId = await StateAsync("TX") });

        Assert.Equal([(park, "SAME_PLACE_NAME_AND_CITY"), (office, "SAME_PLACE_NAME")], (await Send(new FindLocationMatchesQuery(
            LocationKinds.NamedPlace, PlaceNames: ["Somewhere else", "the old green!"], City: "Plano"))).Select(m => (m.LocationId, Codes(m))));

        Assert.Equal([(park, "WITHIN_15_METERS")], (await Send(new FindLocationMatchesQuery(
            LocationKinds.CoordinatesOnly, Latitude: 33.0199, Longitude: -96.6989))).Select(m => (m.LocationId, Codes(m))));
        // In the box around the circle and not in the circle.
        Assert.Empty(await Send(new FindLocationMatchesQuery(LocationKinds.CoordinatesOnly, Latitude: 33.0199, Longitude: -96.69905)));
    }

    [Fact]
    public async Task A_building_with_more_units_than_a_lookup_reads_does_not_hide_the_match()
    {
        // Written before the match, so the lookup that reads the building meets these first.
        for (var unit = 1; unit <= 4; unit++)
            await CreateAsync(Main with { AptSuite = $"{unit}" });
        var building = await CreateAsync(Main);

        await using var scope = Provider.CreateAsyncScope();
        var finder = new LocationMatchFinder(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), JurisdictionId, maxCandidatesRead: 3);
        var found = await finder.FindAsync(new LocationContent { Kind = LocationKinds.Address, StreetNumber = "123", StreetAddress = "N Main St", City = "Plano" }, null, default);

        Assert.Equal((building, true), (found[0].Location.Id, found[0].Result.IsStrong));
        Assert.Equal(3, found.Skip(1).Count(m => !m.Result.IsStrong));
    }

    [Fact]
    public async Task A_deleted_location_is_offered_only_to_a_user_who_may_see_deleted_ones()
    {
        var gone = await CreateAsync(Main);
        await Send(new SoftDeleteLocationCommand(gone));
        var query = new FindLocationMatchesQuery(StreetNumber: "123", StreetAddress: "N Main St", City: "Plano");

        ActWith(Holder);
        var match = Assert.Single(await Send(query));
        Assert.Equal((gone, true, "N Main St"), (match.LocationId, match.IsDeleted, match.StreetLine.Replace("123 ", "", StringComparison.Ordinal)));
        Assert.True(Assert.Single((await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(Main with { CheckMatches = true }))).Matches).IsDeleted);

        ActWith(Without(Permissions.LocationDelete));
        Assert.Empty(await Send(query));
        await Send(Main with { CheckMatches = true });
        Assert.Equal(1, await CountAsync());
        // The one in use comes before the deleted one.
        ActWith(Holder);
        Assert.Equal([false, true], (await Send(query)).Select(m => m.IsDeleted));
    }

    // ---- The save that asks ----

    [Fact]
    public async Task A_create_that_can_ask_is_refused_until_the_user_says_that_it_is_another_place()
    {
        var there = await CreateAsync(Main);
        await CreateAsync(Main with { AptSuite = "Apt 5" });
        var again = Main with { StreetAddress = "North Main Street", CheckMatches = true };
        _audit.Clear();

        var refused = await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(again));

        var match = Assert.Single(refused.Matches);
        Assert.Equal((there, "SAME_ADDRESS"), (match.LocationId, Codes(match)));
        Assert.Contains($"No. {match.RecordNumber}.", refused.Message);
        Assert.DoesNotContain("Main", refused.Message);
        Assert.Equal(2, await CountAsync());
        // The refused create's row names the location it showed, and not the address (roadmap 1.4).
        var row = Assert.Single(_audit.Entries);
        Assert.Equal((nameof(CreateLocationCommand), AuditOutcomes.Rejected), (row.RequestName, row.Outcome));
        Assert.Contains(row.Subjects, s => s.RecordId == there);
        Assert.DoesNotContain("Main", row.Payload + row.Message);

        // An id nobody asked about answers nothing.
        await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(again with { ConfirmedDifferentFrom = [Guid.NewGuid()] }));
        var saved = await CreateAsync(again with { ConfirmedDifferentFrom = [there, Guid.NewGuid()] });
        Assert.Equal(3, await CountAsync());
        // Kept by id on the change row, those that were matches alone.
        Assert.Equal([there], await ConfirmedOnTheRowAsync(saved));

        // Both are there now, so a third is asked about each.
        Assert.Equal([there, saved], (await Assert.ThrowsAsync<PossibleDuplicateLocationException>(
            () => Send(again with { ConfirmedDifferentFrom = [there] }))).Matches.Select(m => m.LocationId));
    }

    [Fact]
    public async Task A_create_that_cannot_ask_and_an_agency_that_is_only_advised_are_never_refused()
    {
        var there = await CreateAsync(Main);
        Assert.Null(await ConfirmedOnTheRowAsync(await CreateAsync(Main)));
        Assert.Null(await ConfirmedOnTheRowAsync(await CreateAsync(new CreateLocationCommand("N Main St", "Plano", "123"))));
        // Nor one whose user may add a location and not read the index, which says nothing of it.
        ActWith(Without(Permissions.LocationRead));
        await Send(Main with { CheckMatches = true });

        ActWith(Holder);
        await SetAsync(ConfigurationKeys.LocationDuplicateOnCreate, LocationDuplicateOnCreateModes.Advise);
        Assert.Null(await ConfirmedOnTheRowAsync(await CreateAsync(Main with { CheckMatches = true })));
        // What the user said is kept, asked for or not.
        Assert.Equal([there], await ConfirmedOnTheRowAsync(await CreateAsync(Main with { CheckMatches = true, ConfirmedDifferentFrom = [there] })));
        Assert.Equal(6, await CountAsync());
    }

    [Fact]
    public async Task A_save_is_asked_about_only_where_it_changes_what_matches()
    {
        var there = await CreateAsync(Main);
        var other = await CreateAsync(Main with { StreetNumber = "125" });
        SaveLocationCommand Save(Guid id, string number, string? comments = null) => Versioned(new SaveLocationCommand(
            id, LocationKinds.Address, "N Main St", "Plano", number, Zip: "75074", Comments: comments, CheckMatches: true));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(Save(other, "123")));
        Assert.Equal([there], refused.Matches.Select(m => m.LocationId));
        await using (var db = CreateDb())
            Assert.Equal("125", (await db.Locations.SingleAsync(l => l.Id == other)).StreetNumber);

        await Send(Save(other, "123") with { ConfirmedDifferentFrom = [there] });
        Assert.Equal([there], await ConfirmedOnTheRowAsync(other));
        // Twice in the index now, and a comment on either is nobody's question.
        await Send(Save(other, "123", "Gate code at the office"));
        Assert.Null(await ConfirmedOnTheRowAsync(other));
        await Send(Save(there, "123", "Dog in the yard"));
        // Nor is what says the same of where it is: a county, the rest of a ZIP code, the street written another way.
        await Send(Save(there, "123") with { StreetAddress = "north MAIN street", County = "Collin", Zip = "75074-1234" });
        // A caller that cannot ask saves as before.
        await Send(Save(other, "0123") with { CheckMatches = false });

        // A named place is one by its name, so a new name is asked about.
        var park = await CreateAsync(Park);
        var field = await CreateAsync(Park with { PlaceNames = ["The Meadow"] });
        SaveLocationCommand Named(params string[] names) => Versioned(new SaveLocationCommand(field, LocationKinds.NamedPlace, City: "Plano", PlaceNames: names, CheckMatches: true));
        Assert.Equal([park], (await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(Named("The Meadow", "Old Green, The Old Green", "The old green")))).Matches.Select(m => m.LocationId));
        await Send(Named("The Meadow", "The New Green"));
        // Twice in the index now: the same names in another order or in other letters, or one fewer, match nothing new.
        await Send(Named("The Meadow", "The Old Green") with { ConfirmedDifferentFrom = [park] });
        await Send(Named("THE OLD GREEN", "The meadow"));
        await Send(Named("The Old Green"));
    }

    // ---- A protected person's name ----

    /// <summary>
    /// Alma Pseudovictim, also known as Quellinger, who has a pseudonym on an incident, and her home, a named place whose second name is hers.
    /// </summary>
    private async Task<Guid> HomeAsync()
    {
        ActWith(Holder);
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        await Send(new SaveNameAliasCommand(victim, null, null, "Quellinger", "Almie", null));
        await Send(new AcquireNameLockCommand(victim));
        var address = await Send(new AddLicenseAddressToNameCommand(victim, "4512 Harborview Ln", null, "Plano", null, null, null, null));
        Guid home;
        await using (var db = CreateDb())
            home = await db.Locations.Where(l => l.RecordNumber == address.LocationRecordNumber).Select(l => l.Id).SingleAsync();
        await Send(Versioned(new SaveLocationCommand(home, LocationKinds.NamedPlace, "Harborview Ln", "Plano", "4512",
            PlaceNames: ["The blue house", "Quellinger residence"])));
        var incident = await CreateIncidentAsync(open: true, NextIncidentNumber("26-LDF"));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return home;
    }

    private static FindLocationMatchesQuery ByName(string name) => new(LocationKinds.NamedPlace, PlaceNames: [name], City: "Plano");

    [Fact]
    public async Task No_match_and_no_refusal_tells_of_a_name_that_the_caller_may_not_see()
    {
        var home = await HomeAsync();
        var hers = new CreateLocationCommand("", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Quellinger residence"], CheckMatches: true);
        // A holder is told, so what follows is the rule's.
        Assert.Equal([home], (await Send(ByName("Quellinger residence"))).Select(m => m.LocationId));
        Assert.Contains("Quellinger residence", Assert.Single((await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(hers))).Matches).PlaceNames);

        ActWith(NonHolder);
        _audit.Clear();
        Assert.Empty(await Send(ByName("Quellinger residence")));
        // By its street it is found, as the index is open, and what is shown is what every screen shows: not her name, nor that it was typed.
        foreach (var names in new IReadOnlyList<string>?[] { null, ["Quellinger residence"] })
        {
            var match = Assert.Single(await Send(new FindLocationMatchesQuery(
                LocationKinds.NamedPlace, StreetNumber: "4512", StreetAddress: "Harborview Ln", City: "Plano", PlaceNames: names)));
            Assert.Equal((home, "SAME_STREET_ADDRESS"), (match.LocationId, Codes(match)));
            Assert.DoesNotContain("Quellinger", JsonSerializer.Serialize(match), StringComparison.OrdinalIgnoreCase);
        }
        var atHerDoor = await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(new CreateLocationCommand(
            "", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Quellinger residence", "The Blue House"], CheckMatches: true)));
        Assert.DoesNotContain("Quellinger", JsonSerializer.Serialize(atHerDoor.Matches), StringComparison.OrdinalIgnoreCase);

        // The create goes through as if nothing were there, and the row says nothing of a match.
        var saved = await CreateAsync(hers);
        Assert.Null(await ConfirmedOnTheRowAsync(saved));
        // Nor does the row of one that names it by a guess say that it was one.
        Assert.Equal([saved], await ConfirmedOnTheRowAsync(await CreateAsync(hers with { ConfirmedDifferentFrom = [home, saved] })));
    }

    [Fact]
    public async Task A_save_asks_the_same_of_a_right_and_a_wrong_guess_at_a_hidden_name()
    {
        var home = await HomeAsync();
        ActWith(NonHolder);
        // Another place with the name that is shown, so a save whose names change is asked about.
        var other = await CreateAsync(Park with { PlaceNames = ["The blue house"] });
        var shown = (await Send(new GetLocationByIdQuery(home)))!;
        Assert.Equal(["The blue house"], shown.PlaceNames);
        SaveLocationCommand Save(params string[] names) => new(home, LocationKinds.NamedPlace, "Harborview Ln", "Plano", "4512",
            PlaceNames: names, CheckMatches: true, ExpectedVersion: shown.Version);

        foreach (var guess in new[] { "Quellinger residence", "Bystanderson residence" })
        {
            var refused = await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(Save(guess, "The blue house")));
            Assert.Equal([other], refused.Matches.Select(m => m.LocationId));
        }
        // Nor does a full list of names say which of the two it had room for: she has one that is hidden.
        var fillers = Enumerable.Range(1, LocationPlaceName.MaxPerLocation - 2).Select(i => $"Unit {i} of the row").Prepend("The blue house").ToList();
        foreach (var guess in new[] { "Quellinger residence", "Bystanderson residence" })
        {
            var full = await Assert.ThrowsAnyAsync<DomainException>(() => Send(Save([.. fillers, guess]) with { CheckMatches = false }));
            Assert.Equal(("location.place-name", LocationRules.TooManyNames), (full.Code, full.Message));
        }
        // The names as they were shown are no change.
        await Send(Save("The blue house"));
        await using var db = CreateDb();
        Assert.Equal(["The blue house", "Quellinger residence"], await db.LocationPlaceNames.Where(n => n.LocationId == home).OrderBy(n => n.SortOrder).Select(n => n.Name).ToListAsync());
    }

    [Fact]
    public async Task A_deleted_home_is_offered_without_her_name_too()
    {
        // It has no row in the read model, by which the lists know a place's first name.
        var home = await HomeAsync();
        await Send(new SoftDeleteLocationCommand(home));
        Assert.Equal([home], (await Send(ByName("Quellinger residence"))).Select(m => m.LocationId));

        ActWith(NonHolder);
        Assert.Empty(await Send(ByName("Quellinger residence")));
        var match = Assert.Single(await Send(new FindLocationMatchesQuery(StreetNumber: "4512", StreetAddress: "Harborview Ln", City: "Plano")));
        Assert.Equal((home, true), (match.LocationId, match.IsDeleted));
        Assert.Equal(["The blue house"], match.PlaceNames);
    }

    [Fact]
    public async Task What_a_holder_typed_is_kept_only_as_its_token_where_it_showed_such_a_place()
    {
        await HomeAsync();
        await CreateAsync(Park);
        _audit.Clear();

        Assert.Single(await Send(ByName("Quellinger residence")));
        await Assert.ThrowsAsync<PossibleDuplicateLocationException>(() => Send(new CreateLocationCommand(
            "", "Plano", Kind: LocationKinds.NamedPlace, PlaceNames: ["Quellinger residence"], CheckMatches: true)));
        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, e => Assert.DoesNotContain("Quellinger", e.Payload + e.Message, StringComparison.OrdinalIgnoreCase));
        // Both showed her name, so both rows name her pseudonym, and the sentence a reader of the log sees does not.
        Assert.All(_audit.Entries, e => Assert.Single(e.Subjects, s => s.RecordType == AuditSubjects.VictimPseudonym));
        Assert.All(_audit.Entries, e => Assert.DoesNotContain("pseudonym", e.Message, StringComparison.OrdinalIgnoreCase));

        _audit.Clear();
        Assert.Single(await Send(ByName("Haggard Park")));
        var row = Assert.Single(_audit.Entries);
        Assert.Equal((nameof(FindLocationMatchesQuery), AuditCategories.Search), (row.RequestName, row.Category));
        Assert.Contains("Haggard Park", row.Payload);
        Assert.Single(row.Subjects);
    }
}

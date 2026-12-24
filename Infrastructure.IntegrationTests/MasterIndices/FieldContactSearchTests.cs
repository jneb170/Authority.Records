using System.Text;
using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Finding field contacts by a person, a plate, a vehicle or a place, the contacts on a name, a vehicle and a location, and the
/// list's CSV export (roadmap 1.17, PR 4c), through the real pipeline on SQLite: what each finds and never looks in, whom a row
/// names and that it tells of nobody else (D9), who is refused, and that a pseudonym is never undone by a search.
/// </summary>
public sealed class FieldContactSearchTests : FieldContactHarness
{
    private static readonly DateTime SampleBorn = new(1990, 5, 20);
    private static readonly DateTime CompanionBorn = new(1988, 2, 2);

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    private AuditAccessEntry LastRow(string requestName) => _audit.Entries.Last(e => e.RequestName == requestName);
    private static AuditSubject Subject(string type, Guid id) => AuditSubject.ById(type, id);

    private Task<PagedResult<FieldContactListItemDto>> SearchAsync(SearchFieldContactsQuery query) => Send(query);
    private async Task<List<Guid>> FoundAsync(SearchFieldContactsQuery query) => (await SearchAsync(query)).Items.Select(i => i.Id).ToList();

    /// <summary>A stop of Jordan Sample driving a vehicle of the index, with Robin Companionname beside them, at a place of its own.</summary>
    private async Task<(Guid Id, Guid Driver, Guid Companion, Guid Vehicle, Guid Place)> StopOfTwoAsync()
    {
        As(Officer);
        var driver = await CreateNameAsync("Sample", "Jordan", dob: SampleBorn);
        var companion = await CreateNameAsync("Companionname", "Robin", dob: CompanionBorn);
        var vehicle = await VehicleAsync();
        var place = await CreateLocationAsync("Harborview", "Galveston");
        var entry = await EntryAsync(FieldContactKind.MotorVehicleStop, "Zebrabasis at the light",
            Named(driver, FieldContactPersonRole.Driver) with { VehicleNumber = 1, DescriptionAtTime = "Zebracoat" },
            Named(companion, FieldContactPersonRole.Passenger) with { VehicleNumber = 1 }) with
        {
            LocationId = place, LocationDetail = "Zebradetail", Narrative = "Zebranarrative",
            Vehicles = [new() { VehicleId = vehicle, Description = "Zebradent" }],
        };
        return ((await CreateAsync(entry)).Id, driver, companion, vehicle, place);
    }

    private static void NamesOnly(FieldContactListItemDto row, FieldContactPersonRole role, string name, params string[] others)
    {
        Assert.Equal((role, name, false), (row.Person!.Role, row.Person.Name, row.Person.NameWithheld));
        var said = JsonSerializer.Serialize(row);
        foreach (var other in others)
            Assert.DoesNotContain(other, said, StringComparison.OrdinalIgnoreCase);
    }

    // ---- The search ----

    [Fact]
    public async Task A_contact_is_found_by_whoever_is_on_it_and_the_row_names_the_one_who_matched()
    {
        var (id, driver, companion, vehicle, place) = await StopOfTwoAsync();
        await CreateAsync(); // someone else's, never found
        long companionNumber;
        await using (var db = CreateDb())
            companionNumber = (await db.Names.SingleAsync(n => n.Id == companion)).RecordNumber;

        foreach (var query in new SearchFieldContactsQuery[]
                 {
                     new(NameId: companion), new(Name: "companion rob"), new(Name: "Companionname, R"), new(Name: "Robin 2/2/1988"),
                     new(Name: $"{companionNumber}"), new(DateOfBirth: DateOnly.FromDateTime(CompanionBorn)),
                     new(NameId: companion, PlatePattern: "ABC1234", PlateStateCode: "TX", LocationId: place),
                 })
        {
            var row = Assert.Single((await SearchAsync(query)).Items);
            Assert.Equal(id, row.Id);
            NamesOnly(row, FieldContactPersonRole.Passenger, "Companionname, Robin", "Sample", "Jordan", "Driver", driver.ToString(), companion.ToString());
        }
        NamesOnly(Assert.Single((await SearchAsync(new(Name: "Jordan"))).Items), FieldContactPersonRole.Driver, "Sample, Jordan", "Companionname", "Robin", "Passenger");

        // By a plate, a vehicle or a place, the first person on it, as the list says it.
        foreach (var query in new SearchFieldContactsQuery[]
                 {
                     new(PlatePattern: "abc-1234"), new(PlatePattern: "AB?12*", PlateStateCode: "tx"), new(VehicleId: vehicle),
                     new(LocationId: place), new(AddressContains: "100 harbor, galv"),
                 })
            NamesOnly(Assert.Single((await SearchAsync(query)).Items), FieldContactPersonRole.Driver, "Sample, Jordan", "Companionname", "Robin", "Passenger");
    }

    [Fact]
    public async Task Everything_asked_has_to_fit_and_of_the_same_person_and_the_same_vehicle()
    {
        var (id, driver, companion, vehicle, place) = await StopOfTwoAsync();
        var otherPlace = await CreateLocationAsync("Elsewhere");
        Assert.Equal([id], await FoundAsync(new(Name: "Sample", DateOfBirth: DateOnly.FromDateTime(SampleBorn), VehicleId: vehicle, AddressContains: "Harborview")));

        foreach (var query in new SearchFieldContactsQuery[]
                 {
                     // Two people, each of whom fits half of it.
                     new(NameId: driver, Name: "Companionname"), new(Name: "Sample", DateOfBirth: DateOnly.FromDateTime(CompanionBorn)),
                     new(NameId: companion, DateOfBirth: DateOnly.FromDateTime(SampleBorn)),
                     new(VehicleId: vehicle, PlatePattern: "ZZZ9999"), new(PlatePattern: "ABC1234", PlateStateCode: "OK"),
                     new(NameId: driver, LocationId: otherPlace), new(LocationId: place, AddressContains: "Elsewhere"),
                     new(NameId: Guid.NewGuid()), new(VehicleId: Guid.NewGuid()), new(LocationId: Guid.NewGuid()),
                     // A date still to come is nobody's date of birth, whatever is typed beside it.
                     new(Name: "1/1/2999"), new(Name: "Sample 1/1/2999"), new(Name: "S 1/1/2999"),
                 })
            Assert.Empty(await FoundAsync(query));
    }

    [Fact]
    public async Task What_the_officer_wrote_is_never_searched()
    {
        var (id, driver, _, _, _) = await StopOfTwoAsync();
        foreach (var word in new[] { "Zebrabasis", "Zebranarrative", "Zebracoat", "Zebradetail", "Zebradent" })
        {
            Assert.Empty(await FoundAsync(new(Name: word)));
            Assert.Empty(await FoundAsync(new(AddressContains: word)));
        }
        Assert.Equal([id], await FoundAsync(new(NameId: driver)));
    }

    [Fact]
    public async Task The_days_are_the_agencys_and_the_newest_comes_first_a_page_at_a_time()
    {
        var name = await CreateNameAsync("Sample", "Jordan", dob: SampleBorn);
        var ids = new List<Guid>();
        for (var day = 0; day < 3; day++)
            ids.Add((await CreateAsync(await EntryAsync(persons: Named(name)) with { ContactedAt = ContactedAt.AddDays(-day) })).Id);

        // 22:30 on the 14th in Texas is the 15th in UTC.
        var july14 = new DateOnly(2026, 7, 14);
        Assert.Equal([ids[0]], await FoundAsync(new(NameId: name, From: july14)));
        Assert.Empty(await FoundAsync(new(NameId: name, From: july14.AddDays(1))));
        Assert.Equal([ids[1], ids[2]], await FoundAsync(new(NameId: name, To: july14.AddDays(-1))));
        Assert.Equal(ids, await FoundAsync(new(NameId: name, To: DateOnly.MaxValue)));

        var second = await SearchAsync(new(NameId: name, PageNumber: 2, PageSize: 2));
        Assert.Equal((3, 2, 2), (second.TotalCount, second.TotalPages, second.PageNumber));
        Assert.Equal([ids[2]], second.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Only_what_the_caller_may_see_is_found()
    {
        var name = await CreateNameAsync("Sample", "Jordan", dob: SampleBorn);
        var child = await CreateNameAsync("Young", "Sam", dob: DateTime.UtcNow.Date.AddYears(-15));
        var deleted = await CreateAsync(Named(name));
        var withChild = await CreateAsync(await EntryAsync(FieldContactKind.Consensual, null, Named(name), Named(child, FieldContactPersonRole.Companion)) with
        {
            Vehicles = [new() { PlateNumber = "KID4567", PlateStateCode = "TX" }],
        });
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(deleted.Id, "Entered twice"));

        Assert.Equal([withChild.Id], await FoundAsync(new(NameId: name)));
        Assert.Equal([withChild.Id], await FoundAsync(new(PlatePattern: "KID4567")));
        ActWith(Without(RoleNames.Supervisor, Permissions.RestrictedJuvenile));
        foreach (var query in new SearchFieldContactsQuery[] { new(NameId: name), new(NameId: child), new(Name: "Young"), new(PlatePattern: "KID4567"), new(AddressContains: "Main") })
            Assert.Empty(await FoundAsync(query));
        Assert.Empty((await Send(new GetFieldContactsForNameQuery(name)))!.Contacts.Items);

        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Admin);
        Assert.Empty(await FoundAsync(new(NameId: name)));
        Assert.Empty(await FoundAsync(new(AddressContains: "Main")));
        // The index is the jurisdiction's, so its record is there; the contacts are another agency's.
        var section = await Send(new GetFieldContactsForNameQuery(name));
        Assert.Equal((0, false), (section!.Contacts.TotalCount, section.Withheld));
    }

    [Fact]
    public async Task Each_index_searched_needs_its_own_permission_and_a_plate_only_the_contacts()
    {
        var (id, driver, _, vehicle, place) = await StopOfTwoAsync();
        async Task RefusedAsync(string permission, params IBaseRequest[] requests)
        {
            ActWith(OfficerWithout(permission));
            foreach (var request in requests)
                await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => SendAsync(request));
        }
        Task SendAsync(IBaseRequest request) => request switch
        {
            SearchFieldContactsQuery q => Send(q),
            GetFieldContactsForNameQuery q => Send(q),
            GetFieldContactsForVehicleQuery q => Send(q),
            GetFieldContactsForLocationQuery q => Send(q),
            _ => throw new InvalidOperationException(request.GetType().Name),
        };

        await RefusedAsync(Permissions.NameRead, new SearchFieldContactsQuery(NameId: driver), new SearchFieldContactsQuery(Name: "Sample"),
            new SearchFieldContactsQuery(DateOfBirth: DateOnly.FromDateTime(SampleBorn)), new SearchFieldContactsQuery(Name: "Sample", PlatePattern: "ABC1234"),
            new GetFieldContactsForNameQuery(driver));
        Assert.Equal([id], await FoundAsync(new(PlatePattern: "ABC1234")));
        await RefusedAsync(Permissions.VehicleRead, new SearchFieldContactsQuery(VehicleId: vehicle), new GetFieldContactsForVehicleQuery(vehicle));
        Assert.Equal([id], await FoundAsync(new(PlatePattern: "ABC1234")));
        await RefusedAsync(Permissions.LocationRead, new SearchFieldContactsQuery(LocationId: place), new SearchFieldContactsQuery(AddressContains: "Harborview"),
            new GetFieldContactsForLocationQuery(place));
        Assert.Null(Assert.Single((await SearchAsync(new(PlatePattern: "ABC1234"))).Items).Place);
        await RefusedAsync(Permissions.FieldContactRead, new SearchFieldContactsQuery(PlatePattern: "ABC1234"), new GetFieldContactsForNameQuery(driver),
            new GetFieldContactsForVehicleQuery(vehicle), new GetFieldContactsForLocationQuery(place));
    }

    // ---- Why the search is made (D21) ----

    [Fact]
    public async Task The_agency_can_require_a_purpose_which_the_trail_keeps_beside_what_was_masked()
    {
        var (id, _, _, _, _) = await StopOfTwoAsync();
        Assert.False((await Send(new GetFieldContactOptionsQuery())).SearchPurposeRequired);
        Assert.Equal([id], await FoundAsync(new(Name: "Sample")));

        await SetAsync(ConfigurationKeys.FieldContactSearchPurpose, FieldContactSearchPurposes.Required);
        Assert.True((await Send(new GetFieldContactOptionsQuery())).SearchPurposeRequired);
        foreach (var blank in new[] { null, "", "  " })
        {
            var refused = await Assert.ThrowsAsync<ValidationException>(() => SearchAsync(new(Name: "Sample", Purpose: blank)));
            Assert.Equal(nameof(SearchFieldContactsQuery.Purpose), Assert.Single(refused.Errors).PropertyName);
        }

        var found = await SearchAsync(new(Name: "Sample 5/20/1990", DateOfBirth: DateOnly.FromDateTime(SampleBorn), PlatePattern: "ABC1234", Purpose: "Burglary follow-up"));
        Assert.Equal([id], found.Items.Select(i => i.Id));
        var row = LastRow(nameof(SearchFieldContactsQuery));
        Assert.Equal((AuditOutcomes.Succeeded, nameof(AuditKind.Search)), (row.Outcome, row.ActionType));
        Assert.Equal([Subject(AuditSubjects.FieldContact, id)], row.Subjects);
        Assert.Contains("Burglary follow-up", row.Payload);
        foreach (var masked in new[] { "ABC1234", "1990-05-20" })
            Assert.DoesNotContain(masked, row.Payload);
    }

    // ---- The sections ----

    [Fact]
    public async Task A_name_a_vehicle_and_a_location_each_list_their_contacts_and_the_name_as_each_has_them()
    {
        var (id, driver, companion, vehicle, place) = await StopOfTwoAsync();
        var later = await CreateAsync(await EntryAsync(persons: [Described(), Named(companion, FieldContactPersonRole.Companion)]) with { ContactedAt = ContactedAt.AddDays(1), LocationId = place });

        var onName = (await Send(new GetFieldContactsForNameQuery(companion)))!;
        Assert.Equal([later.Id, id], onName.Contacts.Items.Select(i => i.Id));
        Assert.Equal((2, false), (onName.Contacts.TotalCount, onName.Withheld));
        NamesOnly(onName.Contacts.Items[0], FieldContactPersonRole.Companion, "Companionname, Robin", "green jacket");
        NamesOnly(onName.Contacts.Items[1], FieldContactPersonRole.Passenger, "Companionname, Robin", "Sample", "Jordan", driver.ToString());
        Assert.Equal(new[] { Subject(AuditSubjects.Name, companion), Subject(AuditSubjects.FieldContact, id), Subject(AuditSubjects.FieldContact, later.Id) }.ToHashSet(),
            LastRow(nameof(GetFieldContactsForNameQuery)).Subjects.ToHashSet());
        Assert.Equal([id], (await Send(new GetFieldContactsForNameQuery(companion, PageNumber: 2, PageSize: 1)))!.Contacts.Items.Select(i => i.Id));

        var onVehicle = (await Send(new GetFieldContactsForVehicleQuery(vehicle)))!;
        NamesOnly(Assert.Single(onVehicle.Items), FieldContactPersonRole.Driver, "Sample, Jordan", "Companionname", "Robin", "Passenger");
        Assert.Equal(new[] { Subject(AuditSubjects.Vehicle, vehicle), Subject(AuditSubjects.FieldContact, id) }.ToHashSet(),
            LastRow(nameof(GetFieldContactsForVehicleQuery)).Subjects.ToHashSet());

        var atPlace = (await Send(new GetFieldContactsForLocationQuery(place)))!;
        Assert.Equal([later.Id, id], atPlace.Items.Select(i => i.Id));
        Assert.Null(atPlace.Items[0].Person!.Name); // someone not identified, though someone else on it is
        Assert.Contains(Subject(AuditSubjects.Location, place), LastRow(nameof(GetFieldContactsForLocationQuery)).Subjects);

        // A record that is not there, or is another kind's, is not found rather than empty.
        foreach (var none in new[] { Guid.NewGuid(), id })
        {
            Assert.Null(await Send(new GetFieldContactsForNameQuery(none)));
            Assert.Null(await Send(new GetFieldContactsForVehicleQuery(none)));
            Assert.Null(await Send(new GetFieldContactsForLocationQuery(none)));
            // And is in the trail as asked for and not found.
            foreach (var asked in new[] { nameof(GetFieldContactsForNameQuery), nameof(GetFieldContactsForVehicleQuery), nameof(GetFieldContactsForLocationQuery) })
                Assert.Equal((AuditOutcomes.NotFound, none), (LastRow(asked).Outcome, Assert.Single(LastRow(asked).Subjects).RecordId!.Value));
        }
    }

    [Fact]
    public async Task A_lock_that_ran_out_is_not_shown_as_held_in_a_names_contacts()
    {
        var (id, driver, _, _, _) = await StopOfTwoAsync();
        await Send(new AcquireFieldContactLockCommand(id));
        Assert.True((await Send(new GetFieldContactsForNameQuery(driver)))!.Contacts.Items[0].IsLocked);
        await using (var db = CreateDb())
        {
            var longAgo = DateTime.UtcNow.AddDays(-1);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE FieldContacts SET LockedAtUtc = {longAgo}");
        }
        Assert.False((await Send(new GetFieldContactsForNameQuery(driver)))!.Contacts.Items[0].IsLocked);
    }

    // ---- A victim with a pseudonym on a linked incident (1.27) ----

    [Fact]
    public async Task A_victim_shown_by_a_pseudonym_is_not_found_by_who_they_are_or_what_they_were_in()
    {
        var (contact, incident, victim, other, _) = await VictimAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20));
        var ofDuplicate = await CreateAsync(await EntryAsync(persons: Named(duplicate)));
        await LinkAsync(ofDuplicate.Id, InvolvementOwnerTypes.Incident, incident);
        var stored = await StoredAsync(contact);
        var vehicle = stored.Vehicles.Single().VehicleId!.Value;

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        foreach (var query in new SearchFieldContactsQuery[]
                 {
                     new(NameId: victim), new(NameId: duplicate), new(Name: "Pseudovictim"), new(Name: "Alma 5/20/1990"),
                     new(DateOfBirth: new DateOnly(1990, 5, 20)), new(PlatePattern: "ABC1234"), new(VehicleId: vehicle),
                     // Nor by asking of the other person whether they were with that vehicle, which the hidden one drives.
                     new(NameId: other, PlatePattern: "ABC1234"),
                 })
        {
            var page = await SearchAsync(query);
            Assert.Equal((0, 0), (page.Items.Count, page.TotalCount));
        }

        // The other person is found, and their row says nothing of the victim, not even that a name is withheld.
        NamesOnly(Assert.Single((await SearchAsync(new(NameId: other))).Items), FieldContactPersonRole.Companion, "Sample, Jordan", "Pseudovictim", "Alma", "A.B.");
        // The place is on every screen beside the pseudonym, so it finds the contact, which names them by it.
        var atPlace = Assert.Single((await SearchAsync(new(LocationId: stored.LocationId))).Items);
        Assert.Equal(("A.B.", true), (atPlace.Person!.Pseudonym, atPlace.Person.NameWithheld));

        // The name's own page says that there is something, as its links do; the vehicle's says nothing.
        var onVictim = (await Send(new GetFieldContactsForNameQuery(victim)))!;
        Assert.Equal((0, true), (onVictim.Contacts.TotalCount, onVictim.Withheld));
        Assert.Equal((0, true), await Send(new GetFieldContactsForNameQuery(duplicate)) is { } d ? (d.Contacts.TotalCount, d.Withheld) : default);
        var onOther = (await Send(new GetFieldContactsForNameQuery(other)))!;
        Assert.Equal((1, false), (onOther.Contacts.TotalCount, onOther.Withheld));
        Assert.Equal(0, (await Send(new GetFieldContactsForVehicleQuery(vehicle)))!.TotalCount);
        var onPlace = Assert.Single((await Send(new GetFieldContactsForLocationQuery(stored.LocationId!.Value)))!.Items);
        Assert.Equal("A.B.", onPlace.Person!.Pseudonym);
        foreach (var said in new object[] { atPlace, onVictim, onOther, onPlace }.Select(o => JsonSerializer.Serialize(o, o.GetType())))
            foreach (var told in new[] { "Pseudovictim", "Alma" })
                Assert.DoesNotContain(told, said, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Whoever_may_see_the_true_name_finds_them_by_it_and_the_trail_says_so_without_the_name()
    {
        var (contact, _, victim, _, pseudonym) = await VictimAsync();
        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));

        foreach (var query in new SearchFieldContactsQuery[]
                 {
                     new(Name: "Pseudovictim, Alma", Purpose: "Call back Alma Pseudovictim"), new(NameId: victim), new(PlatePattern: "ABC1234"),
                 })
        {
            var row = Assert.Single((await SearchAsync(query)).Items);
            Assert.Equal((contact, "Pseudovictim, Alma", "A.B.", false), (row.Id, row.Person!.Name, row.Person.Pseudonym, row.Person.NameWithheld));
            var kept = LastRow(nameof(SearchFieldContactsQuery));
            Assert.Contains(Subject(AuditSubjects.VictimPseudonym, pseudonym), kept.Subjects);
            Assert.DoesNotContain("Pseudovictim", kept.Payload, StringComparison.OrdinalIgnoreCase);
        }

        var section = (await Send(new GetFieldContactsForNameQuery(victim)))!;
        Assert.Equal(("Pseudovictim, Alma", false), (Assert.Single(section.Contacts.Items).Person!.Name, section.Withheld));
        Assert.Contains(Subject(AuditSubjects.VictimPseudonym, pseudonym), LastRow(nameof(GetFieldContactsForNameQuery)).Subjects);
    }

    [Fact]
    public async Task A_vehicle_does_not_lead_to_a_contact_that_hides_someone_a_row_would_not_name()
    {
        var (contact, _, _, other, _) = await VictimAsync(victimFirst: false);
        var stored = await StoredAsync(contact);
        var vehicle = stored.Vehicles.Single().VehicleId!.Value;

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        foreach (var query in new SearchFieldContactsQuery[] { new(PlatePattern: "ABC1234"), new(VehicleId: vehicle), new(NameId: other, PlatePattern: "ABC1234") })
            Assert.Equal(0, (await SearchAsync(query)).TotalCount);
        Assert.Equal(0, (await Send(new GetFieldContactsForVehicleQuery(vehicle)))!.TotalCount);
        // Found by its place, the row names the first person, and says nothing of the other, hidden or not.
        NamesOnly(Assert.Single((await SearchAsync(new(LocationId: stored.LocationId))).Items), FieldContactPersonRole.Companion, "Sample, Jordan", "Pseudovictim", "Alma", "A.B.");

        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        Assert.Equal([contact], await FoundAsync(new(PlatePattern: "ABC1234")));
    }

    /// <summary>
    /// A right to true names on one's own reports covers a deleted one only for a reader of deleted reports. The contact is shown
    /// by that rule, so it has to be left out by it too, or the vehicle would lead to it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_right_to_true_names_on_own_reports_stops_at_a_deleted_one(bool victimFirst)
    {
        var (contact, incident, victim, _, _) = await VictimAsync(victimFirst, draftReport: true);
        var vehicle = (await StoredAsync(contact)).Vehicles.Single().VehicleId!.Value;
        SearchFieldContactsQuery[] queries = [new(NameId: victim), new(DateOfBirth: new DateOnly(1990, 5, 20)), new(PlatePattern: "ABC1234"), new(VehicleId: vehicle)];
        void AsItsAuthor(params string[] more)
        {
            As(Supervisor); // who wrote the report
            ActWith(With(RoleNames.Officer, [Permissions.RecordsPseudonym, .. more]),
                new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        }

        AsItsAuthor();
        foreach (var query in queries)
            Assert.Equal([contact], await FoundAsync(query));

        As(Supervisor);
        await Send(new SoftDeleteIncidentCommand(incident));
        AsItsAuthor();
        foreach (var query in queries)
            Assert.Equal(0, (await SearchAsync(query)).TotalCount);
        var onVictim = (await Send(new GetFieldContactsForNameQuery(victim)))!;
        Assert.Equal((0, true), (onVictim.Contacts.TotalCount, onVictim.Withheld));
        Assert.Equal(0, (await Send(new GetFieldContactsForVehicleQuery(vehicle)))!.TotalCount);

        AsItsAuthor(Permissions.IncidentDelete);
        foreach (var query in queries)
            Assert.Equal([contact], await FoundAsync(query));
    }

    [Fact]
    public async Task A_right_to_true_names_on_one_of_two_linked_reports_finds_nobody()
    {
        var (contact, _, victim, _, _) = await VictimAsync();
        var vehicle = (await StoredAsync(contact)).Vehicles.Single().VehicleId!.Value;
        void AsAuthorOfTheFirst()
        {
            As(Supervisor);
            ActWith(With(RoleNames.Officer, Permissions.RecordsPseudonym),
                new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        }
        SearchFieldContactsQuery[] queries = [new(NameId: victim), new(PlatePattern: "ABC1234"), new(VehicleId: vehicle)];
        AsAuthorOfTheFirst();
        foreach (var query in queries)
            Assert.Equal([contact], await FoundAsync(query));

        var (another, _) = await ReportOfVictimAsync(SecondSupervisor, victim);
        As(Officer);
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, another);
        AsAuthorOfTheFirst();
        foreach (var query in queries)
            Assert.Equal(0, (await SearchAsync(query)).TotalCount);
        var onVictim = (await Send(new GetFieldContactsForNameQuery(victim)))!;
        Assert.Equal((0, true), (onVictim.Contacts.TotalCount, onVictim.Withheld));
    }

    /// <summary>
    /// The name searches leave a protected victim out wherever they are, so this one does too: a contact with no tie to the
    /// incident shows its reader the true name, but does not answer to it.
    /// </summary>
    [Fact]
    public async Task The_contact_search_finds_nobody_the_name_search_does_not()
    {
        var (_, _, victim, other, _) = await VictimAsync();
        var apart = await CreateAsync(Named(victim));

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        async Task<HashSet<Guid>> NamesAsync(string typed) => (await Send(new SearchNamesQuery(NameContains: typed))).Select(n => n.Id).ToHashSet();
        Assert.Empty(await NamesAsync("Pseudovictim"));
        Assert.Empty(await FoundAsync(new(Name: "Pseudovictim")));
        Assert.Empty(await FoundAsync(new(NameId: victim)));
        Assert.Equal([other], await NamesAsync("Sample"));
        Assert.Single(await FoundAsync(new(Name: "Sample")));

        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        Assert.Equal([victim], await NamesAsync("Pseudovictim"));
        Assert.Contains(apart.Id, await FoundAsync(new(Name: "Pseudovictim")));
    }

    /// <summary>
    /// Roadmap 1.12 PR 4: the address box reads the names of places too, and answers with no contact to a name that says whose place it
    /// is, while the street still finds it.
    /// </summary>
    [Fact]
    public async Task The_address_box_finds_a_contact_at_a_protected_persons_place_by_its_street_and_not_by_its_name()
    {
        var (_, incident, _, other, _) = await VictimAsync();
        var place = new LocationFactory().Create(JurisdictionId, "Harborview", "Galveston", streetNumber: "4512", commonPlaceName: "Pseudovictim ranch");
        await using (var db = CreateDb())
        {
            db.Locations.Add(place);
            await db.SaveChangesAsync();
            await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, place.Id));
        }
        var there = await CreateAsync(await EntryAsync(persons: Named(other)) with { LocationId = place.Id });

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        Assert.Empty(await FoundAsync(new(AddressContains: "pseudovictim")));
        Assert.Empty(await FoundAsync(new(AddressContains: "harborview pseudovictim")));
        Assert.Equal([there.Id], await FoundAsync(new(AddressContains: "4512 harborview")));

        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        Assert.Equal([there.Id], await FoundAsync(new(AddressContains: "pseudovictim")));
        Assert.DoesNotContain("pseudovictim", LastRow(nameof(SearchFieldContactsQuery)).Payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task With_true_names_on_its_screens_an_agency_finds_a_victim_by_name()
    {
        var (contact, _, victim, _, _) = await VictimAsync();
        // Outside Texas an agency's screens may show true names (1.27).
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off);
        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        Assert.Equal("Pseudovictim, Alma", Assert.Single((await SearchAsync(new(Name: "Pseudovictim"))).Items).Person!.Name);
        Assert.Equal([contact], await FoundAsync(new(PlatePattern: "ABC1234")));
        Assert.False((await Send(new GetFieldContactsForNameQuery(victim)))!.Withheld);
        // A file that leaves still has the pseudonym.
        Assert.Contains("A.B. (pseudonym)", Lines(await ExportAsync())[1]);
    }

    // ---- The export ----

    private static string[] Lines(CsvExport export) =>
        Encoding.UTF8.GetString(export.Content, 3, export.Content.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Exports as someone who also holds records.export, whatever else they hold now.</summary>
    private Task<CsvExport> ExportAsync(GetFieldContactsPageQuery? query = null)
    {
        ActWith(new HashSet<string>(Acting.Permissions!) { Permissions.RecordsExport });
        return Send(new ExportFieldContactListCommand(query ?? new GetFieldContactsPageQuery()));
    }

    [Fact]
    public async Task The_export_holds_the_lists_rows_one_person_on_each_and_is_logged()
    {
        var (id, _, _, _, _) = await StopOfTwoAsync();
        var unidentified = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis) with { ContactedAt = ContactedAt.AddDays(-1) });

        var export = await ExportAsync();
        var lines = Lines(export);
        Assert.Equal("Record,When,Kind,Reason,Person,Role,Place,Officer,Status", lines[0]);
        Assert.Contains(",2026-07-14 22:30,Motor vehicle stop,", lines[1]);
        Assert.Contains("\"Sample, Jordan\",Driver,", lines[1]);
        Assert.Contains("Harborview", lines[1]);
        Assert.EndsWith(",Oscar Officer,Draft", lines[1]);
        Assert.Contains(",Detention,", lines[2]);
        Assert.Contains(",Not identified,", lines[2]);
        Assert.EndsWith(",Awaiting review", lines[2]);
        Assert.Equal([id, unidentified.Id], export.Records.Select(r => r.Id));
        var text = string.Join('\n', lines);
        foreach (var other in new[] { "Companionname", "Robin", "Passenger", "Zebra", "ABC1234", "green jacket" })
            Assert.DoesNotContain(other, text, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("field-contacts-", export.FileName);

        await ExportAsync(new(Kinds: [FieldContactKind.Detention], From: new DateOnly(2026, 7, 1)));
        await using var db = CreateDb();
        var logged = (await db.RecordOutputs.IgnoreQueryFilters().AsNoTracking().ToListAsync()).OrderBy(o => o.RowCount).ToList();
        Assert.Equal([RecordOutputs.FieldContactList, RecordOutputs.FieldContactList], logged.Select(o => o.OutputType));
        Assert.Equal((1, "kind \"Detention\"; from 2026-07-01; newest first"), (logged[0].RowCount, logged[0].FilterDescription));
        Assert.Equal(new[] { id, unidentified.Id }.ToHashSet(),
            _audit.Entries.First(e => e.RequestName == nameof(ExportFieldContactListCommand)).Subjects.Select(s => s.RecordId!.Value).ToHashSet());
    }

    [Fact]
    public async Task The_export_needs_its_own_permission_and_the_lists()
    {
        await CreateAsync();
        ActWith(OfficerWithout(Permissions.RecordsExport));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new ExportFieldContactListCommand(new())));
        ActWith(new HashSet<string> { Permissions.RecordsExport });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new ExportFieldContactListCommand(new())));
    }

    [Fact]
    public async Task A_file_names_a_victim_by_the_pseudonym_and_withholds_their_address_whoever_exports()
    {
        var (contact, _, victim, _, pseudonym) = await VictimAsync();
        await using (var db = CreateDb())
        {
            var home = (await StoredAsync(contact)).LocationId;
            db.Entry(await db.Names.SingleAsync(n => n.Id == victim)).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            await db.SaveChangesAsync();
        }
        Assert.Contains("Main St", Assert.Single((await Send(new GetFieldContactsPageQuery())).Items).Place);

        foreach (var held in new[] { OfficerWithout(Permissions.RecordsPseudonym), With(RoleNames.Officer, Permissions.RecordsPseudonym) })
        {
            ActWith(held);
            var export = await ExportAsync();
            var line = Lines(export)[1];
            Assert.Contains(",A.B. (pseudonym),Person contacted,Withheld,", line);
            foreach (var told in new[] { "Pseudovictim", "Alma", "Main St" })
                Assert.DoesNotContain(told, line, StringComparison.OrdinalIgnoreCase);
            // The file shows no true name, so the trail does not say that it did.
            Assert.DoesNotContain(_audit.Entries.Where(e => e.RequestName is nameof(ExportFieldContactListCommand) or nameof(GetFieldContactsPageQuery)),
                e => e.Subjects.Contains(Subject(AuditSubjects.VictimPseudonym, pseudonym)));
        }
    }

    [Fact]
    public async Task A_childs_row_is_withheld_from_the_file_and_counted_whatever_their_role()
    {
        // Only the roles the law fixes restrict a contact here, so a child who was a companion does not.
        await SetAsync(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "Contacted,Driver");
        var child = await CreateNameAsync("Young", "Sam", dob: ContactedAt.Date.AddYears(-15));
        var companion = await CreateAsync(Named(child, FieldContactPersonRole.Companion));
        var estimated = await CreateAsync(Described(12, 14, FieldContactPersonRole.Companion));
        var restricted = await CreateAsync(Named(child));
        var second = await CreateAsync(Described(), Described(12, 14)); // named by its first person, restricted for its second
        var adult = await CreateAsync();
        Assert.Equal((RecordRestrictions.None, RecordRestrictions.None), (await FlagsAsync(companion.Id), await FlagsAsync(estimated.Id)));
        Assert.Equal((RecordRestrictions.Juvenile, RecordRestrictions.Juvenile), (await FlagsAsync(restricted.Id), await FlagsAsync(second.Id)));

        As(Supervisor);
        Assert.Equal(5, (await Send(new GetFieldContactsPageQuery())).TotalCount);
        var export = await ExportAsync();
        Assert.Equal([adult.Id], export.Records.Select(r => r.Id));
        Assert.Equal((1, 4), (export.RowCount, export.WithheldCount));
        Assert.DoesNotContain("Young", string.Join('\n', Lines(export)));
        Assert.Contains(Lines(export), l => l.Contains("4 rows for persons under", StringComparison.Ordinal));
    }
}

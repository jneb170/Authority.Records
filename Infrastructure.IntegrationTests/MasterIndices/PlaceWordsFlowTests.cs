using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Locations.Queries.GetLocationById;
using Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;
using Modules.Records.Application.Locations.Queries.GetLocationsByJurisdiction;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Locations.Queries.SearchLocations;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Pins;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.RecentRecords;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Roadmap 1.12 and 1.27 through the real pipeline: what the screens show of a protected person's own place to a caller who may not see their
/// name (<c>PlaceWords</c>), wherever a place's words are read, and that no save by such a caller loses what they were not shown. What a
/// search finds is <see cref="LocationSearchFlowTests"/>'.
/// </summary>
public sealed class PlaceWordsFlowTests : MasterIndexHarness
{
    private const string Surname = "Quellinger";
    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private Guid _home, _victim, _incident, _pseudonym;

    /// <summary>
    /// Alma Quellinger, a victim with a pseudonym, and her home at 4512 Harborview Ln, where the report's incident also happened: its first name, its
    /// comments, its description and its one-line address name her. The caller then may not see her name.
    /// </summary>
    private async Task ProtectedHomeAsync(string kind = LocationKinds.Address, params string[] names)
    {
        ActWith(Holder);
        _home = await CreateAsync(new CreateLocationCommand("Harborview Ln", "Plano", "4512", Zip: "75074", Kind: kind,
            PlaceNames: names.Length > 0 ? names : ["Quellinger residence", "The blue house", "Dock 9"],
            PlaceDescription: "Behind the Quellinger barn", Comments: "Dog in yard. Alma Quellinger's mother lives next door.",
            Address: "Quellinger residence, 4512 Harborview Ln, Plano, TX 75074"));
        _victim = await CreateNameAsync(Surname, "Alma", new DateTime(1980, 6, 1));
        await Send(new AcquireNameLockCommand(_victim));
        await Send(new SaveNameAddressCommand(_victim, null, _home, null, null, null));
        await Send(new ReleaseNameLockCommand(_victim));

        _incident = await CreateIncidentAsync(open: true, NextIncidentNumber("26-PWF"));
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == _incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, _home).SetProperty(i => i.CFSNum, "CFS-77"));
            await db.IncidentReadModels.Where(i => i.Id == _incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, _home));
        }
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, _incident, _victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await using (var db = CreateDb())
            _pseudonym = await db.VictimPseudonyms.Select(p => p.Id).SingleAsync();
        ActWith(NonHolder);
    }

    private async Task<Guid> CreateAsync(CreateLocationCommand command)
    {
        var number = await Send(command);
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == number).Select(l => l.Id).SingleAsync();
    }

    private async Task<LocationDto> OpenAsync() => (await Send(new GetLocationByIdQuery(_home)))!;

    /// <summary>What is recorded, whoever acts.</summary>
    private async Task<(string Names, string? Description, string? Comments, string? Address)> RecordedAsync()
    {
        await using var db = CreateDb();
        var l = await db.Locations.AsNoTracking().Include(x => x.PlaceNames).SingleAsync(x => x.Id == _home);
        return (string.Join(" | ", l.AllPlaceNames), l.PlaceDescription, l.Comments, l.Address);
    }

    private static SaveLocationCommand Back(LocationDto l) => new(
        l.Id, l.Kind, l.StreetAddress, l.City, l.StreetNumber, Zip: l.Zip, PlaceDescription: l.PlaceDescription, PlaceNames: l.PlaceNames,
        Comments: l.Comments, Address: l.Address, ExpectedVersion: l.Version);

    private static string Json(object? answer) => JsonSerializer.Serialize(answer, answer?.GetType() ?? typeof(object));

    [Fact]
    public async Task Her_home_is_shown_by_its_other_names_and_its_street_and_without_her_name_in_its_texts()
    {
        await ProtectedHomeAsync();

        var shown = await OpenAsync();
        Assert.Equal(["The blue house", "Dock 9"], shown.PlaceNames);
        Assert.Equal("The blue house", shown.CommonPlaceName);
        Assert.Equal("4512 Harborview Ln", shown.StreetLine);
        Assert.Equal("4512 Harborview Ln, Plano, TX 75074", shown.Address);
        Assert.Equal("Behind the [Withheld] barn", shown.PlaceDescription);
        Assert.Equal("Dog in yard. [Withheld] mother lives next door.", shown.Comments);

        // A place of nobody's with the same word in its name is shown whole, and so is hers to whoever may see the name.
        var school = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "12", Kind: LocationKinds.Address, PlaceNames: ["Quellinger Elementary"]));
        Assert.Equal("Quellinger Elementary", (await Send(new GetLocationByIdQuery(school)))!.CommonPlaceName);
        ActWith(Holder);
        _audit.Clear();
        shown = await OpenAsync();
        Assert.Equal(["Quellinger residence", "The blue house", "Dock 9"], shown.PlaceNames);
        Assert.Equal("Dog in yard. Alma Quellinger's mother lives next door.", shown.Comments);
        // Which is written down, as wherever her true name is shown.
        Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, _pseudonym), Assert.Single(_audit.Entries).Subjects);
        _audit.Clear();
        await Send(new GetLocationByIdQuery(school));
        Assert.DoesNotContain(_audit.Entries, e => e.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, _pseudonym)));
    }

    [Theory]
    [InlineData(LocationKinds.NamedPlace)]
    [InlineData(LocationKinds.DescribedPlace)]
    public async Task Every_screen_that_shows_the_place_leaves_her_name_out(string kind)
    {
        await ProtectedHomeAsync(kind);
        ActWith(Holder);
        // Somebody else who lives there now, on another report.
        var lodger = await CreateNameAsync("Marblewick", "Rhea", new DateTime(1990, 6, 1));
        await Send(new AcquireNameLockCommand(lodger));
        await Send(new SaveNameAddressCommand(lodger, null, _home, null, null, null));
        await Send(new ReleaseNameLockCommand(lodger));
        var other = await CreateNameAsync("Dunmoregate", "Rhea", new DateTime(1990, 6, 1));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == lodger).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, _home));
        var report = await CreateIncidentAsync(open: true, NextIncidentNumber("26-PWG"));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, lodger, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var contact = await Send(new CreateFieldContactCommand(new FieldContactEntry
        {
            Kind = FieldContactKind.Consensual, ReasonId = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id,
            ContactedAt = DateTimeOffset.UtcNow.AddDays(-5), LocationId = _home,
            Persons = [new() { Role = FieldContactPersonRole.Contacted, NameId = lodger }],
        }));
        await Send(new PinRecordCommand(PinnedRecordTypes.Location, _home));
        await Send(new NoteRecentRecordCommand(PinnedRecordTypes.Location, _home, RecentRecordAct.Opened));
        await Send(new AcquireLocationLockCommand(_home));
        long number, lodgerNumber, otherNumber, incidentNumber;
        await using (var db = CreateDb())
        {
            number = await db.Locations.Where(l => l.Id == _home).Select(l => l.RecordNumber).SingleAsync();
            lodgerNumber = await db.Names.Where(l => l.Id == lodger).Select(l => l.RecordNumber).SingleAsync();
            otherNumber = await db.Names.Where(l => l.Id == other).Select(l => l.RecordNumber).SingleAsync();
            incidentNumber = await db.Incidents.Where(l => l.Id == _incident).Select(l => l.RecordNumber).SingleAsync();
        }

        async Task<Dictionary<string, string>> AnswersAsync() => new()
        {
            ["by id"] = Json(await Send(new GetLocationByIdQuery(_home))),
            ["by number"] = Json(await Send(new GetLocationByRecordNumberQuery(number))),
            ["by jurisdiction"] = Json(await Send(new GetLocationsByJurisdictionQuery())),
            ["list"] = Json(await Send(new GetLocationsPageQuery(AddressContains: "harborview"))),
            ["export"] = System.Text.Encoding.UTF8.GetString((await Send(new ExportLocationListCommand(new GetLocationsPageQuery(AddressContains: "harborview")))).Content),
            ["older search"] = Json(await Send(new SearchLocationsQuery(AddressContains: "harborview"))),
            ["search box"] = Json(await Send(new SearchAllQuery("harborview", SearchKinds.Location, 1, 25))),
            ["duplicate incidents"] = Json(await Send(new FindPossibleDuplicateIncidentsQuery("CFS-77"))),
            ["related, of the place"] = Json(await Send(new GetRecordRelationshipsQuery("Location", number))),
            ["related, of the incident"] = Json(await Send(new GetRecordRelationshipsQuery("Incident", incidentNumber))),
            ["name profile"] = Json(await Send(new GetNameProfileQuery(lodger))),
            ["report persons"] = Json(await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report))),
            ["contact"] = Json(await Send(new GetFieldContactByIdQuery(contact.Id))),
            ["contacts"] = Json(await Send(new GetFieldContactsPageQuery())),
            ["contacts file"] = System.Text.Encoding.UTF8.GetString((await Send(new ExportFieldContactListCommand(new GetFieldContactsPageQuery()))).Content),
            ["pins"] = Json(await Send(new GetMyPinsQuery())),
            ["recent"] = Json(await Send(new GetMyRecentRecordsQuery())),
            ["locks"] = Json(await Send(new GetMyLocksQuery())),
        };

        // Each shows the place, and to a holder her name, so a clean answer below is the rule's. The comparison before a merge does too, and is refused to anybody else.
        var compared = new GetNameMergePreviewQuery(lodgerNumber, otherNumber);
        Assert.Contains(Surname, Json(await Send(compared)), StringComparison.OrdinalIgnoreCase);
        Assert.All(await AnswersAsync(), a => Assert.True(a.Value.Contains(Surname, StringComparison.OrdinalIgnoreCase), a.Key + ": " + a.Value));
        ActWith(NonHolder);
        Assert.Equal("name.merge.pseudonym", (await Assert.ThrowsAsync<DomainException>(() => Send(compared))).Code);
        Assert.All(await AnswersAsync(), a =>
        {
            Assert.False(a.Value.Contains(Surname, StringComparison.OrdinalIgnoreCase), a.Key + ": " + a.Value);
            Assert.True(a.Value.Contains("Harborview", StringComparison.OrdinalIgnoreCase) || a.Value.Contains("The blue house", StringComparison.Ordinal), a.Key + ": " + a.Value);
        });
        // A mark beside a person who lives there would say who is protected. The description itself keeps it, and so do the copies a report and a contact took of the line.
        string[] texts = ["by id", "by number", "by jurisdiction", "list", "older search"];
        Assert.Equal(kind == LocationKinds.DescribedPlace ? [.. texts, "report persons", "contact"] : texts,
            (await AnswersAsync()).Where(a => a.Value.Contains(PseudonymText.Withheld, StringComparison.Ordinal)).Select(a => a.Key));
    }

    /// <summary>
    /// The line that says where a place is stands beside a person on their own page, where a mark told the reader that this is the one who is
    /// protected: a description that names her is left out of it, as a name of the place is.
    /// </summary>
    [Theory]
    [InlineData("Behind the Quellinger barn", "4512 Harborview Ln", "Described place, Plano")]
    [InlineData("Home of Alma Quellinger", "4512 Harborview Ln", "Described place, Plano")]
    // Nobody is named: as recorded, a mark that somebody typed included.
    [InlineData("Behind the [Withheld] barn", "Behind the [Withheld] barn, 4512 Harborview Ln", "Behind the [Withheld] barn, Plano")]
    public async Task On_her_own_page_a_place_described_by_her_name_is_shown_by_its_street_and_without_a_mark(string description, string withStreet, string withNone)
    {
        await ProtectedHomeAsync(LocationKinds.DescribedPlace);
        async Task RecordAsync(string? street, string? address)
        {
            await using var db = CreateDb();
            await db.Locations.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s.SetProperty(l => l.PlaceDescription, description)
                .SetProperty(l => l.StreetAddress, street ?? "").SetProperty(l => l.StreetNumber, street is null ? null : "4512").SetProperty(l => l.Address, address));
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s.SetProperty(l => l.PlaceDescription, description)
                .SetProperty(l => l.StreetAddress, street ?? "").SetProperty(l => l.StreetNumber, street is null ? null : "4512").SetProperty(l => l.Address, address));
        }
        // The page's Addresses card and header give the location's line; the profile, its own.
        async Task<(string Line, string? Profile)> ShownAsync() => (LocationAddressFormatter.ShortAddress(await OpenAsync()),
            Assert.Single((await Send(new GetNameProfileQuery(_victim)))!.Addresses).AddressText);

        await RecordAsync("Harborview Ln", null);
        Assert.Equal((withStreet + ", Plano", withStreet + ", Plano, 75074"), await ShownAsync());
        await RecordAsync(null, null);
        Assert.Equal((withNone, withNone + ", 75074"), await ShownAsync());
        // Its street in the one-line address alone.
        await RecordAsync(null, "4512 Harborview Ln, Plano, TX 75074");
        Assert.Equal((description.Contains(Surname) ? withStreet + ", Plano" : withNone, withStreet + ", Plano, TX 75074"), await ShownAsync());
        // A part with no house number can be what the home is called, and one that gives no street gives way to the street recorded.
        await RecordAsync(null, "Quellinger Place, Plano, TX 75074");
        Assert.Equal(withNone, (await ShownAsync()).Line);
        await RecordAsync("Harborview Ln", "Behind the Quellinger barn, Plano");
        Assert.Equal((withStreet + ", Plano", withStreet + ", Plano, 75074"), await ShownAsync());
        // A one-line address with more than a name of the place in front keeps what it plainly says.
        await RecordAsync("Harborview Ln", "4512 Harborview Ln, care of Quellinger, Plano, TX 75074");
        Assert.EndsWith("4512 Harborview Ln, Plano, TX 75074", (await ShownAsync()).Profile);
        Assert.Equal("4512 Harborview Ln, care of [Withheld], Plano, TX 75074", (await OpenAsync()).Address);

        // Whoever may see her name reads what is recorded.
        ActWith(Holder);
        await RecordAsync("Harborview Ln", null);
        Assert.Equal((description + ", 4512 Harborview Ln, Plano", description + ", 4512 Harborview Ln, Plano, 75074"), await ShownAsync());
    }

    /// <summary>A home called what a street is called, whose one-line address begins with that name, and somebody else who lives there.</summary>
    [Fact]
    public async Task A_home_named_as_a_street_is_shown_by_its_own_street_alone()
    {
        await ProtectedHomeAsync(LocationKinds.Address, "Quellinger Place");
        ActWith(Holder);
        await Send(Back(await OpenAsync()) with { Address = "Quellinger Place, 4512 Harborview Ln, Plano, TX 75074" });
        var lodger = await CreateNameAsync("Marblewick", "Rhea", new DateTime(1990, 6, 1));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == lodger).ExecuteUpdateAsync(s => s.SetProperty(n => n.PrimaryLocationId, _home));
        var report = await CreateIncidentAsync(open: true, NextIncidentNumber("26-PWH"));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, lodger, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        async Task<ReportPersonDto> LodgerAsync() => Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report))).People);
        Assert.StartsWith("Quellinger Place, ", (await LodgerAsync()).Snapshot!.Address);
        ActWith(NonHolder);

        Assert.Equal("4512 Harborview Ln, Plano, TX 75074", (await OpenAsync()).Address);
        Assert.Equal("4512 Harborview Ln, Plano, TX 75074", (await LodgerAsync()).Snapshot!.Address);
        // It comes back with the name in front of it.
        await Send(Back(await OpenAsync()));
        Assert.StartsWith("Quellinger Place, 4512", (await RecordedAsync()).Address);

        // The address no longer begins with it: the copy on the report differs now, in what this caller is not shown and is not told of.
        ActWith(Holder);
        await Send(Back(await OpenAsync()) with { Address = "4512 Harborview Ln, Plano, TX 75074" });
        Assert.True((await LodgerAsync()).NameRecordDiffers);
        ActWith(NonHolder);
        Assert.False((await LodgerAsync()).NameRecordDiffers);
    }

    [Fact]
    public async Task The_place_of_an_arrest_a_citation_or_a_contact_on_her_report_is_hers_too()
    {
        await ProtectedHomeAsync();
        ActWith(Holder);
        // Of other people, linked to the report that protects her.
        var other = await CreateNameAsync("Marblewick", "Rhea", new DateTime(1990, 6, 1));
        Task<Guid> PlaceAsync(string number) => CreateAsync(new CreateLocationCommand("Oak St", "Plano", number, Kind: LocationKinds.Address, PlaceNames: ["Quellinger house"]));
        var (atArrest, atCitation, atContact, nobodys) = (await PlaceAsync("1"), await PlaceAsync("2"), await PlaceAsync("3"), await PlaceAsync("4"));
        await using (var db = CreateDb())
        {
            var arrest = new Arrest(JurisdictionId, AgencyA, other, DateTime.UtcNow.AddDays(-2), NextIncidentNumber("AR-"), null);
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 6, 2), NextIncidentNumber("CT-"));
            db.AddRange(arrest, citation,
                new IncidentArrestLink(JurisdictionId, _incident, arrest.Id, UserA), new IncidentCitationLink(JurisdictionId, _incident, citation.Id, UserA));
            await db.SaveChangesAsync();
            await db.Arrests.Where(x => x.Id == arrest.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LocationId, atArrest));
            await db.Citations.Where(x => x.Id == citation.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LocationId, atCitation));
        }
        var contact = await Send(new CreateFieldContactCommand(new FieldContactEntry
        {
            Kind = FieldContactKind.Consensual, ReasonId = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id,
            ContactedAt = DateTimeOffset.UtcNow.AddDays(-5), LocationId = atContact,
            Persons = [new() { Role = FieldContactPersonRole.Contacted, NameId = other }],
        }));
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        await Send(new LinkFieldContactCommand(contact.Id, InvolvementOwnerTypes.Incident, _incident));
        async Task<IEnumerable<Guid>> ShownAsync() => (await Send(new GetLocationsPageQuery(AddressContains: "oak"))).Items
            .Where(l => l.CommonPlaceName is not null).Select(l => l.Id).Order();

        Assert.Equal(new[] { atArrest, atCitation, atContact, nobodys }.Order(), await ShownAsync());
        ActWith(NonHolder);
        Assert.Equal([nobodys], await ShownAsync());
    }

    [Fact]
    public async Task A_list_in_the_order_of_the_places_names_does_not_tell_where_hers_stands()
    {
        await ProtectedHomeAsync();
        ActWith(Holder);
        var (alpha, zebra) = (
            await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "1", Kind: LocationKinds.Address, PlaceNames: ["Rose Diner"])),
            await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "2", Kind: LocationKinds.Address, PlaceNames: ["Zebra Diner"])));
        async Task<List<Guid>> OrderedAsync(bool descending = false) =>
            (await Send(new GetLocationsPageQuery(SortField: LocationListSortFields.CommonPlace, SortDescending: descending))).Items.Select(l => l.Id).ToList();

        Assert.Equal([_home, alpha, zebra], await OrderedAsync());
        ActWith(NonHolder);
        // By "The blue house", which is what the list shows.
        Assert.Equal([alpha, _home, zebra], await OrderedAsync());
        Assert.Equal([zebra, _home, alpha], await OrderedAsync(descending: true));
    }

    [Fact]
    public async Task Whoever_was_not_shown_a_name_can_save_the_place_and_it_stays()
    {
        await ProtectedHomeAsync();
        var before = await RecordedAsync();

        // Sent back as shown: nothing changes.
        await Send(Back(await OpenAsync()));
        Assert.Equal(before, await RecordedAsync());

        // The names they were shown are theirs to change; hers keeps its place among them.
        await Send(Back(await OpenAsync()) with { PlaceNames = ["The red house", "Dock 9", "Pier"] });
        Assert.Equal("Quellinger residence | The red house | Dock 9 | Pier", (await RecordedAsync()).Names);
        Assert.Equal(["The red house", "Dock 9", "Pier"], (await OpenAsync()).PlaceNames);
        await Send(Back(await OpenAsync()) with { PlaceNames = [] });
        Assert.Equal("Quellinger residence", (await RecordedAsync()).Names);
        // A guess at it is no other name, and is not refused either.
        await Send(Back(await OpenAsync()) with { PlaceNames = ["quellinger residence", "Pier"] });
        Assert.Equal("Quellinger residence | Pier", (await RecordedAsync()).Names);

        // A new address begins with the place's name as the old one did.
        await Send(Back(await OpenAsync()) with { StreetNumber = "4514", Address = "4514 Harborview Ln, Plano, TX 75074" });
        Assert.Equal("Quellinger residence, 4514 Harborview Ln, Plano, TX 75074", (await RecordedAsync()).Address);
        Assert.Equal(before.Comments, (await RecordedAsync()).Comments);
        // Once, where they typed that name before it too.
        await Send(Back(await OpenAsync()) with { StreetNumber = "4516", Address = "quellinger residence, 4516 Harborview Ln, Plano" });
        Assert.Equal("Quellinger residence, 4516 Harborview Ln, Plano", (await RecordedAsync()).Address);
    }

    /// <summary>
    /// What a holder's audit row says of her: her pseudonym where the answer named her and nowhere else, and then not what was typed, whichever
    /// word of the place named her.
    /// </summary>
    [Fact]
    public async Task A_holders_row_names_her_where_the_answer_did_and_keeps_no_word_that_was_typed()
    {
        await ProtectedHomeAsync(LocationKinds.Address, "The blue house");
        ActWith(Holder);
        var hers = AuditSubject.ById(AuditSubjects.VictimPseudonym, _pseudonym);
        foreach (var search in new Func<Task<string>>[]
                 {
                     async () => Json(await Send(new GetLocationsPageQuery(AddressContains: "harborview"))),
                     async () => Json(await Send(new SearchLocationsQuery(AddressContains: "harborview"))),
                 })
        {
            _audit.Clear();
            Assert.Contains(Surname, await search());
            var row = Assert.Single(_audit.Entries);
            Assert.Contains(hers, row.Subjects);
            Assert.DoesNotContain("harborview", row.Payload, StringComparison.OrdinalIgnoreCase);
        }

        // A pin names an address by its one line alone.
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s.SetProperty(l => l.Address, "4512 Harborview Ln, Plano").SetProperty(l => l.CommonPlaceName, "Quellinger residence"));
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s.SetProperty(l => l.Address, "4512 Harborview Ln, Plano").SetProperty(l => l.CommonPlaceName, "Quellinger residence"));
        }
        await Send(new PinRecordCommand(PinnedRecordTypes.Location, _home));
        _audit.Clear();
        Assert.Contains("4512 Harborview Ln, Plano", Json(await Send(new GetMyPinsQuery())));
        Assert.DoesNotContain(_audit.Entries, e => e.Subjects.Contains(hers));
        // And whether a place is pinned shows none of its words.
        await using (var db = CreateDb())
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s.SetProperty(l => l.Address, "Quellinger residence, 4512 Harborview Ln, Plano"));
        Assert.True((await Send(new IsRecordPinnedQuery(PinnedRecordTypes.Location, _home))).Pinned);
        Assert.DoesNotContain(_audit.Entries, e => e.Subjects.Contains(hers));
        Assert.Contains(Surname, Json(await Send(new GetMyPinsQuery())));
        Assert.Contains(_audit.Entries, e => e.Subjects.Contains(hers));

        // The recent list says an address's own name under it, so its row names her too; noting the place shows nothing.
        _audit.Clear();
        await Send(new NoteRecentRecordCommand(PinnedRecordTypes.Location, _home, RecentRecordAct.Opened));
        Assert.DoesNotContain(_audit.Entries, e => e.Subjects.Contains(hers));
        await using (var db = CreateDb())
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s.SetProperty(l => l.Address, "4512 Harborview Ln, Plano"));
        Assert.Contains("Quellinger residence", Json(await Send(new GetMyRecentRecordsQuery())));
        Assert.Contains(_audit.Entries, e => e.Subjects.Contains(hers));
    }

    [Fact]
    public async Task A_text_with_her_name_replaced_is_not_changed_by_whoever_was_shown_it_so()
    {
        await ProtectedHomeAsync();
        var before = await RecordedAsync();
        var shown = await OpenAsync();

        async Task RefusedAsync(MediatR.IRequest save, string field)
        {
            var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(save));
            Assert.Equal((field, PseudonymScreens.TextWithheldMessage), refused.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Single());
        }

        await RefusedAsync(Back(shown) with { Comments = shown.Comments + " Gate code 12." }, "Comments");
        await RefusedAsync(Back(shown) with { PlaceDescription = null }, "PlaceDescription");
        await RefusedAsync(Back(shown) with { Comments = null }, "Comments");
        // The stored text too, so that a guess is not confirmed.
        await RefusedAsync(Back(shown) with { Comments = before.Comments }, "Comments");
        Assert.Equal(before, await RecordedAsync());

        ActWith(Holder);
        await Send(Back(await OpenAsync()) with { Comments = "Dog in yard." });
        Assert.Equal("Dog in yard.", (await RecordedAsync()).Comments);
    }

    /// <summary>The mark is longer than the name it stands for, so the text shown can be longer than what a location holds.</summary>
    [Fact]
    public async Task A_place_whose_comments_have_no_room_for_the_mark_can_still_be_saved()
    {
        await ProtectedHomeAsync();
        ActWith(Holder);
        // "Alma" is hers too, and shorter than the mark.
        var full = "Alma " + new string('m', 495);
        await Send(Back(await OpenAsync()) with { Comments = full, PlaceDescription = full });
        ActWith(NonHolder);

        var shown = await OpenAsync();
        Assert.Equal(("[Withheld] " + new string('m', 495), 506), (shown.Comments, shown.Comments!.Length));
        await Send(Back(shown) with { Zip = "75075" });
        await Send(Back(await OpenAsync()) with { Zip = "75076" });
        Assert.Equal((full, full), ((await RecordedAsync()).Comments, (await RecordedAsync()).Description));

        // Where nothing is withheld, a mark somebody types makes no room.
        var elsewhere = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "12", Kind: LocationKinds.Address));
        await Send(new AcquireLocationLockCommand(elsewhere));
        var form = Back((await Send(new GetLocationByIdQuery(elsewhere)))!) with { Comments = shown.Comments };
        Assert.Equal("Comments", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => Send(form))).Errors).PropertyName);
    }

    [Fact]
    public async Task A_form_opened_before_more_was_shown_is_refused_as_stale()
    {
        await ProtectedHomeAsync();
        var opened = await OpenAsync();
        ActWith(Holder);
        var full = await OpenAsync();
        // The versions differ, and neither says which is which.
        Assert.NotEqual(full.Version, opened.Version);
        Assert.Equal(full.Version.Version, opened.Version.Version);
        // The two high bits; the others of that digit are random.
        Assert.Equal(full.Version.Variant & 0xC, opened.Version.Variant & 0xC);

        // The pseudonym is withdrawn while the form is open: what it never held is not taken away.
        await Send(new WithdrawVictimPseudonymCommand(_pseudonym, await PseudonymVersionAsync(), "Entered by mistake"));
        ActWith(NonHolder);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Back(opened)));
        Assert.StartsWith("Quellinger residence | ", (await RecordedAsync()).Names);
        Assert.Equal(full.PlaceNames, (await OpenAsync()).PlaceNames);
        await Send(Back(await OpenAsync()));
    }

    [Fact]
    public async Task A_form_opened_before_a_name_was_hidden_is_refused_as_stale_and_takes_no_other_name_away()
    {
        await ProtectedHomeAsync();
        ActWith(Holder);
        // What anybody was shown before the pseudonym was recorded: the location's own version, and her name first.
        var opened = await OpenAsync();
        ActWith(NonHolder);
        var before = await RecordedAsync();

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Back(opened) with { Zip = "75075" }));
        Assert.Equal(before, await RecordedAsync());
        await Send(Back(await OpenAsync()) with { Zip = "75075" });
        Assert.Equal(before, await RecordedAsync());
    }

    [Fact]
    public async Task Her_name_is_replaced_at_the_end_of_a_long_text_and_in_coordinates_that_nobody_could_read()
    {
        await ProtectedHomeAsync();
        var notes = string.Concat(Enumerable.Repeat("Gate code at the desk. ", 16));
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Comments, notes + "Alma Quellinger lives here.").SetProperty(l => l.PlaceDescription, notes + "Quellinger.")
                .SetProperty(l => l.LegacyCoordinatesText, "Quellinger driveway"));
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Comments, notes + "Alma Quellinger lives here.").SetProperty(l => l.PlaceDescription, notes + "Quellinger.")
                .SetProperty(l => l.LegacyCoordinatesText, "Quellinger driveway"));
        }

        var shown = await OpenAsync();
        Assert.Equal((notes + "[Withheld] lives here.", notes + "[Withheld].", "[Withheld] driveway"), (shown.Comments, shown.PlaceDescription, shown.LegacyCoordinatesText));
        // A save says nothing of it, so it stays; a point takes its place.
        await Send(Back(shown));
        async Task<string?> CoordinatesAsync()
        {
            await using var db = CreateDb();
            return await db.Locations.Where(l => l.Id == _home).Select(l => l.LegacyCoordinatesText).SingleAsync();
        }
        Assert.Equal("Quellinger driveway", await CoordinatesAsync());
        // Nor is it taken away by who was not shown all of it.
        Assert.Equal("DismissUnreadCoordinates", Assert.Single(
            (await Assert.ThrowsAsync<ValidationException>(async () => await Send(Back(await OpenAsync()) with { DismissUnreadCoordinates = true }))).Errors).PropertyName);
        Assert.Equal("Quellinger driveway", await CoordinatesAsync());
        await Send(Back(await OpenAsync()) with { Latitude = 33.0198, Longitude = -96.6989 });
        Assert.Null(await CoordinatesAsync());
    }

    /// <summary>The unread text is looked at for her name by itself: this home has no name, comments, description or one-line address that would have it looked at.</summary>
    [Fact]
    public async Task Her_name_is_replaced_in_unread_coordinates_that_are_all_her_home_says()
    {
        await ProtectedHomeAsync();
        ActWith(Holder);
        await Send(Back(await OpenAsync()) with { PlaceNames = [], Comments = null, PlaceDescription = null, Address = null });
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.LegacyCoordinatesText, "Quellinger driveway").SetProperty(l => l.CoordinatesUnreadable, true));
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.LegacyCoordinatesText, "Quellinger driveway").SetProperty(l => l.CoordinatesUnreadable, true));
        }
        Assert.Equal("Quellinger driveway", (await OpenAsync()).LegacyCoordinatesText);
        Assert.Equal(("", null, null, null), await RecordedAsync());

        ActWith(NonHolder);
        Assert.Equal("[Withheld] driveway", (await OpenAsync()).LegacyCoordinatesText);
        await Assert.ThrowsAsync<ValidationException>(async () => await Send(Back(await OpenAsync()) with { DismissUnreadCoordinates = true }));

        // As a rollback and back leaves it until the next fill: a point given by the previous image, which does not know of the text.
        await using (var db = CreateDb())
        {
            await db.Locations.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Latitude, 33.0198).SetProperty(l => l.Longitude, -96.6989).SetProperty(l => l.CoordinatesUnreadable, false));
            await db.LocationReadModels.Where(l => l.Id == _home).ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Latitude, 33.0198).SetProperty(l => l.Longitude, -96.6989).SetProperty(l => l.CoordinatesUnreadable, false));
        }
        Assert.Equal("[Withheld] driveway", (await OpenAsync()).LegacyCoordinatesText);
    }

    private async Task<Guid> PseudonymVersionAsync()
    {
        await using var db = CreateDb();
        return await db.VictimPseudonyms.Where(p => p.Id == _pseudonym).Select(p => p.ContentVersion).SingleAsync();
    }

    [Fact]
    public async Task A_named_place_whose_only_name_is_hers_is_shown_by_its_street_and_can_be_saved_without_one()
    {
        await ProtectedHomeAsync(LocationKinds.NamedPlace, "Quellinger farm");

        var shown = await OpenAsync();
        Assert.Empty(shown.PlaceNames);
        Assert.Null(shown.CommonPlaceName);
        Assert.Equal("4512 Harborview Ln", shown.StreetLine);
        // What a sentence for a narrative says of it is the same for whoever is shown her name (roadmap 4.13, E18).
        Assert.Equal("4512 Harborview Ln", shown.Streets);
        ActWith(Holder);
        var seen = await OpenAsync();
        Assert.Equal(("Quellinger farm, 4512 Harborview Ln", "4512 Harborview Ln"), (seen.StreetLine, seen.Streets));
        ActWith(NonHolder);
        await Send(Back(shown) with { City = "Allen" });
        Assert.Equal("Quellinger farm", (await RecordedAsync()).Names);

        // Whoever was shown a name is asked for one, as at any place, and so is a place that is only now to be a named one.
        await Send(Back(await OpenAsync()) with { PlaceNames = ["The farm"] });
        async Task AskedAsync() => Assert.Equal("PlaceNames", Assert.Single(
            (await Assert.ThrowsAsync<ValidationException>(async () => await Send(Back(await OpenAsync()) with { Kind = LocationKinds.NamedPlace, PlaceNames = [] }))).Errors).PropertyName);
        await AskedAsync();
        Assert.Equal("Quellinger farm | The farm", (await RecordedAsync()).Names);
        ActWith(Holder);
        await Send(Back(await OpenAsync()) with { Kind = LocationKinds.Address, PlaceNames = ["Quellinger farm"] });
        ActWith(NonHolder);
        await AskedAsync();
    }

    /// <summary>
    /// A name she had, or one that was typed wrong, still names her home, and a place where she no longer lives is hers as well (roadmap 1.29, D17): whoever knew her then
    /// knows whose it is.
    /// </summary>
    [Fact]
    public async Task A_place_called_after_a_name_she_had_and_one_where_she_lived_are_hers_too()
    {
        await ProtectedHomeAsync(names: ["Formerlast residence", "The blue house"]);
        var cabin = await CreateAsync(new CreateLocationCommand("Oak St", "Plano", "12", Kind: LocationKinds.Address, PlaceNames: ["Quellinger cabin", "Formerlasts' place"],
            Comments: "Ask Ms. Formerlast for the key."));
        var school = await CreateAsync(new CreateLocationCommand("Elm St", "Plano", "3", Kind: LocationKinds.Address, PlaceNames: ["Formerlast Elementary"]));
        async Task<LocationDto> CabinAsync() => (await Send(new GetLocationByIdQuery(cabin)))!;
        // Neither is hers by what is on file so far.
        Assert.Equal(["Formerlast residence", "The blue house"], (await OpenAsync()).PlaceNames);
        Assert.Equal(["Quellinger cabin", "Formerlasts' place"], (await CabinAsync()).PlaceNames);

        ActWith(Holder);
        await EditNameAsync(_victim, c => c with { LastOrBusinessName = "Formerlast", PrimaryLocationId = cabin });
        await EditNameAsync(_victim, c => c with { LastOrBusinessName = Surname, PrimaryLocationId = _home });

        ActWith(NonHolder);
        var shown = await OpenAsync();
        Assert.Equal(["The blue house"], shown.PlaceNames);
        var former = await CabinAsync();
        Assert.Equal((0, "12 Oak St", "Ask Ms. [Withheld] for the key."), (former.PlaceNames.Count, former.StreetLine, former.Comments));
        Assert.Equal(["Formerlast Elementary"], (await Send(new GetLocationByIdQuery(school)))!.PlaceNames);
        // Saved by whoever was not shown it, it stays.
        await Send(Back(shown) with { PlaceNames = ["The red house"] });
        Assert.Equal("Formerlast residence | The red house", (await RecordedAsync()).Names);

        ActWith(Holder);
        Assert.Equal(["Quellinger cabin", "Formerlasts' place"], (await CabinAsync()).PlaceNames);
    }

    [Fact]
    public async Task A_caller_in_no_agency_is_shown_no_word_that_was_typed()
    {
        await ProtectedHomeAsync();
        ActAs(UserA, Guid.Empty);
        ActWith(NonHolder);
        var shown = await OpenAsync();
        Assert.Empty(shown.PlaceNames);
        Assert.Equal(("[Withheld]", "[Withheld]", "[Withheld], 4512 Harborview Ln, Plano, TX 75074"), (shown.PlaceDescription, shown.Comments, shown.Address));
        Assert.Equal("4512 Harborview Ln", shown.StreetLine);
    }

    [Fact]
    public async Task An_agency_whose_screens_show_true_names_leaves_nothing_out()
    {
        await ProtectedHomeAsync();
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "OK"));
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off));
            await db.SaveChangesAsync();
        }
        Assert.Equal("Quellinger residence", (await OpenAsync()).CommonPlaceName);
    }
}

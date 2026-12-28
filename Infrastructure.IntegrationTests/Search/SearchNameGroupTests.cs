using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Organizations;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Authority.Records.Testing;

namespace Infrastructure.IntegrationTests.Search;

/// <summary>
/// Roadmap 1.14 PR 3b, first part: the person and organization groups of the search box through the real pipeline on
/// SQLite, and the Names search and list, which match a name the same way (A8): each reading found and not found (a
/// last name, first and last, an alias, a compound surname's part, an accent typed without it, a middle name, a date or
/// a year of birth, another date of birth, a comma's surname), sounds-like on and off, the ranking, and what is never
/// found (a merged name, an unidentified name by its placeholder, another jurisdiction's name, a person by a report
/// number). The juvenile-only rule is in <c>JuvenileOnlyNameTests</c>; PostgreSQL's plans in <c>PostgresSearchAllTests</c>.
/// </summary>
public sealed class SearchNameGroupTests : MasterIndexHarness
{
    private static readonly DateTime Born = new(1980, 4, 2);

    private async Task<(Guid Id, long RecordNumber)> PersonAsync(
        string last, string? first, string? middle = null, DateTime? dob = null, bool unidentified = false,
        string nameType = NameTypes.Person)
    {
        var created = await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            nameType, last, first, middle, null, null, dob, null, null, null, null, null, null,
            null, null, null, null, null, false, null, IsUnidentified: unidentified));
        await using var db = CreateDb();
        return (await db.Names.Where(n => n.RecordNumber == created.RecordNumber).Select(n => n.Id).SingleAsync(), created.RecordNumber);
    }

    private Task<(Guid Id, long RecordNumber)> BusinessAsync(string name) => PersonAsync(name, null, nameType: NameTypes.Business);

    private Task<SearchAllResult> SearchAsync(string term, string? kind = null) => Send(new SearchAllQuery(term, kind, 1, 25));

    private static List<Guid> PersonsOf(SearchAllResult result) => IdsOf(result, SearchKinds.Person);

    private static IReadOnlyList<SearchResultItemDto> PersonRows(SearchAllResult result) =>
        result.Groups.Single(g => g.Kind == SearchKinds.Person).Items;

    private static List<Guid> IdsOf(SearchAllResult result, string kind) =>
        result.Groups.SingleOrDefault(g => g.Kind == kind)?.Items.Select(i => i.RecordId).ToList() ?? [];

    private async Task<List<Guid>> NamesListAsync(string contains, string? nameType = null) =>
        (await Send(new GetNamesPageQuery(new NameSearchCriteria(NameType: nameType, NameContains: contains), PageSize: 100)))
        .Items.Select(n => n.Id).ToList();

    [Fact]
    public async Task A_person_is_found_by_each_part_of_the_name_an_alias_and_an_accent_typed_without_it()
    {
        var jose = await PersonAsync("Garcia-Lopez", "José", "Ramon", Born);
        var mary = await PersonAsync("Smith", "Mary Ann", "Louise");
        var aliased = await PersonAsync("Quillon", "Peter");
        await Send(new SaveNameAliasCommand(aliased.Id, null, null, "Vantreese", "Pete", null));

        Assert.Equal([jose.Id], PersonsOf(await SearchAsync("garcia")));
        Assert.Equal([jose.Id], PersonsOf(await SearchAsync("Lopez")));
        Assert.Equal([jose.Id], PersonsOf(await SearchAsync("Jose Garcia Lopez")));
        Assert.Equal([jose.Id], PersonsOf(await SearchAsync("jose garcia-lopez")));
        Assert.Equal([jose.Id], PersonsOf(await SearchAsync("Ramon Garcia")));
        Assert.Equal([mary.Id], PersonsOf(await SearchAsync("Mary Ann Smith")));
        Assert.Equal([mary.Id], PersonsOf(await SearchAsync("ann smith")));
        Assert.Equal([mary.Id], PersonsOf(await SearchAsync("Louise Smith")));
        Assert.Equal([aliased.Id], PersonsOf(await SearchAsync("Vantreese")));
        Assert.Equal([aliased.Id], PersonsOf(await SearchAsync("pete vantreese")));

        // Every word must match the same name, and a word from inside a name is no start.
        Assert.Empty(PersonsOf(await SearchAsync("Mary Garcia")));
        Assert.Empty(PersonsOf(await SearchAsync("arcia")));

        var row = Assert.Single(PersonRows(await SearchAsync("garcia")));
        Assert.Equal(("Garcia-Lopez, José Ramon", "Name", false), (row.Title, row.MatchedOn, row.SoundsLike));
        Assert.Equal(["Born 4/2/1980"], row.Details);
    }

    [Fact]
    public async Task A_date_or_year_of_birth_narrows_the_name_and_another_date_of_birth_counts()
    {
        var older = await PersonAsync("Brannigan", "Ruth", dob: Born);
        var younger = await PersonAsync("Brannigan", "Rhea", dob: new DateTime(1995, 6, 30));
        await Send(new SaveNameAdditionalDateOfBirthCommand(younger.Id, null, new DateTime(1991, 1, 15)));

        Assert.Equal([older.Id], PersonsOf(await SearchAsync("Brannigan 4/2/1980")));
        Assert.Equal([younger.Id], PersonsOf(await SearchAsync("brannigan 1991-01-15")));
        Assert.Equal([younger.Id], PersonsOf(await SearchAsync("Brannigan 1995")));
        Assert.Equal([older.Id], PersonsOf(await SearchAsync("4/2/1980")));
        var row = Assert.Single(PersonRows(await SearchAsync("4/2/1980")));
        Assert.Equal("Date of birth", row.MatchedOn);
        // A year alone is no name.
        Assert.Empty(PersonsOf(await SearchAsync("1980")));
    }

    [Fact]
    public async Task Words_before_a_comma_are_the_surname()
    {
        var kevinDoyle = await PersonAsync("Doyle", "Kevin");
        var doyleKevin = await PersonAsync("Kevin", "Doyle");

        Assert.Equal([kevinDoyle.Id], PersonsOf(await SearchAsync("Doyle, Kevin")));
        Assert.Equal([doyleKevin.Id], PersonsOf(await SearchAsync("kevin,doyle")));
        Assert.Equal(2, PersonsOf(await SearchAsync("Doyle Kevin")).Count);
    }

    [Fact]
    public async Task A_name_that_sounds_like_the_word_follows_the_exact_matches_unless_the_agency_turns_it_off()
    {
        var smith = await PersonAsync("Smith", "Alden");
        var smyth = await PersonAsync("Smyth", "Alden");
        await BusinessAsync("Smyth Plumbing");

        var result = await SearchAsync("Smith Alden");
        Assert.Equal([smith.Id, smyth.Id], PersonsOf(result));
        var rows = Assert.Single(result.Groups, g => g.Kind == SearchKinds.Person).Items;
        Assert.Equal([("Name", false), ("Sounds like", true)], rows.Select(r => (r.MatchedOn, r.SoundsLike)));
        // An organization is never matched by how it sounds.
        Assert.Empty(IdsOf(await SearchAsync("Smith Plumbing"), SearchKinds.Organization));
        // The Names list and search list a sounds-like match after the others too, each part in its own order: the
        // list newest first, the search by last name.
        Assert.Equal([smith.Id, smyth.Id], await NamesListAsync("Smith"));
        Assert.Equal([smyth.Id, smith.Id],
            (await Send(new SearchNamesQuery(NameTypes.Person, "Smyth"))).Select(n => n.Id).ToList());

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.SearchSoundsLike, SearchSettings.Off));
        Assert.Equal([smith.Id], PersonsOf(await SearchAsync("Smith Alden")));
        Assert.Equal([smith.Id], await NamesListAsync("Smith"));
    }

    [Fact]
    public async Task A_name_every_word_of_which_is_a_key_ranks_before_one_the_words_only_begin()
    {
        var aaron = await PersonAsync("Aaron", "Leeann");
        var zimmer = await PersonAsync("Zimmer", "Lee");

        Assert.Equal([zimmer.Id, aaron.Id], PersonsOf(await SearchAsync("Lee")));
    }

    [Fact]
    public async Task A_word_of_one_or_two_letters_is_the_start_of_a_last_or_first_name_only()
    {
        // A5: "Vu T" finds Vu Tran, the exact surname first; a short word is never matched inside the name's text, so a
        // middle initial or a later word of a first name does not count.
        var tran = await PersonAsync("Vu", "Tran");
        var vuong = await PersonAsync("Vuong", "Thi");
        await PersonAsync("Vu", "Anh", "Thanh");
        await PersonAsync("Vu", "Mai Thu");

        Assert.Equal([tran.Id, vuong.Id], PersonsOf(await SearchAsync("Vu T")));
    }

    [Fact]
    public async Task A_business_is_in_the_organization_group_found_by_a_word_of_its_name()
    {
        var shop = await BusinessAsync("Joe's Auto Shop");
        var three = await BusinessAsync("3M Company");

        var result = await SearchAsync("auto shop");
        Assert.Equal([shop.Id], IdsOf(result, SearchKinds.Organization));
        Assert.Empty(PersonsOf(result));
        Assert.Equal("Joe's Auto Shop", Assert.Single(Assert.Single(result.Groups, g => g.Kind == SearchKinds.Organization).Items).Title);
        Assert.Equal([three.Id], IdsOf(await SearchAsync("3m company"), SearchKinds.Organization));

        // A year beside a business name is a word of the name, not a year of birth, which a business has none of.
        var club = await BusinessAsync("Club 2000 Fitness");
        await BusinessAsync("Club Sapphire");
        var member = await PersonAsync("Club", "Ada", dob: new DateTime(2000, 6, 1));
        var both = await SearchAsync("Club 2000");
        Assert.Equal([club.Id], IdsOf(both, SearchKinds.Organization));
        Assert.Equal([member.Id], PersonsOf(both));
        Assert.Equal([club.Id], await NamesListAsync("Club 2000", NameTypes.Business));
        Assert.Equal(new[] { club.Id, member.Id }.Order(), (await NamesListAsync("Club 2000")).Order());
    }

    [Fact]
    public async Task A_report_or_street_number_lists_no_person_and_digits_alone_are_a_record_number()
    {
        var person = await PersonAsync("Halvorsen", "Ingrid");
        await PersonAsync("Abc", "Plate");

        Assert.Empty(PersonsOf(await SearchAsync("2026-000123")));
        Assert.Empty(PersonsOf(await SearchAsync("1400")));
        // A plate holds letters, but a word with a digit is matched as typed, never by the key its letters make.
        Assert.Empty(PersonsOf(await SearchAsync("ABC1234")));
        var byNumber = Assert.Single(PersonRows(await SearchAsync(person.RecordNumber.ToString(), SearchKinds.Person)));
        Assert.Equal((person.Id, "Record number"), (byNumber.RecordId, byNumber.MatchedOn));
    }

    [Fact]
    public async Task A_merged_name_an_unidentified_name_by_its_placeholder_and_another_jurisdictions_name_are_not_found()
    {
        var survivor = await PersonAsync("Ostrowski", "Bartholomew", dob: Born);
        var retired = await PersonAsync("Ostrowski", "Bart", dob: Born);
        await Send(new MergeNamesCommand(survivor.Id, retired.Id, [], "Same person"));
        var unknown = await PersonAsync("Doe", "Unknownfellow", dob: new DateTime(1970, 1, 1), unidentified: true);

        Assert.Equal([survivor.Id], PersonsOf(await SearchAsync("Ostrowski")));
        Assert.Empty(PersonsOf(await SearchAsync("Unknownfellow")));
        Assert.Equal([unknown.Id], PersonsOf(await SearchAsync("1/1/1970")));
        Assert.Equal([unknown.Id], PersonsOf(await SearchAsync(unknown.RecordNumber.ToString(), SearchKinds.Person)));

        // Another jurisdiction's name with its read-model and key rows, which this jurisdiction's projections never
        // write (they cannot see the name), so the jurisdiction tests are what leave it out.
        var other = Guid.NewGuid();
        var stranger = new Name(other, Acting.AgencyId, NameTypes.Person, "Thistlewood", "Odile", null, null, null, Born,
            null, null, null, null, null, null, null, null, null, null, null, false, null);
        await using (var db = CreateDb())
        {
            db.Names.Add(stranger);
            await db.SaveChangesAsync();
            db.NameReadModels.Add(NameReadModel.From(stranger, null));
            db.NameMatchKeyReadModels.AddRange(NameMatchKeyReadModel.KeysFor(stranger, NameMatchKeyTypes.None));
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
        {
            Assert.True(await db.NameReadModels.IgnoreQueryFilters().AnyAsync(n => n.Id == stranger.Id && n.JurisdictionId == other));
            Assert.True(await db.NameMatchKeyReadModels.IgnoreQueryFilters().AnyAsync(k => k.NameId == stranger.Id));
        }

        foreach (var term in new[] { "Thistlewood", "odile thistlewood 4/2/1980", "Thistlewood, O", "Thistlewod", "Thistlewood 1980" })
        {
            Assert.Empty(PersonsOf(await SearchAsync(term)));
            Assert.Empty(await NamesListAsync(term));
        }
        Assert.Empty(PersonsOf(await SearchAsync(stranger.RecordNumber.ToString(), SearchKinds.Person)));
        Assert.Empty(PersonsOf(await SearchAsync("4/2/1980")).Where(id => id == stranger.Id));
    }

    [Fact]
    public async Task The_names_search_and_list_match_a_name_as_the_box_does()
    {
        var joanne = await PersonAsync("Pellegrino", "Joanne");
        var aliased = await PersonAsync("Quillon", "Peter");
        await Send(new SaveNameAliasCommand(aliased.Id, null, null, "Vantreese", "Pete", null));
        await BusinessAsync("Pellegrino Bakery");

        // A fragment from inside a name no longer matches (D4); an alias and a comma's surname now do.
        Assert.Empty(await NamesListAsync("anne"));
        Assert.Equal([aliased.Id], await NamesListAsync("vantreese"));
        Assert.Equal([joanne.Id], await NamesListAsync("Pellegrino, Jo"));
        Assert.Equal([joanne.Id], await NamesListAsync("pellegrino", NameTypes.Person));
        Assert.Equal(2, (await NamesListAsync("pellegrino")).Count);
        Assert.Equal([joanne.Id], (await Send(new SearchNamesQuery(NameType: NameTypes.Person, NameContains: "Joanne Pellegrino"))).Select(n => n.Id));
        Assert.Equal([joanne.Id], await NamesListAsync(joanne.RecordNumber.ToString()));
    }

    // ---- 1.14 PR 6: organizations from the organization index (1.13) ----

    private async Task<Guid> OrganizationAsync(
        string name, string? type = null, DateOnly? closedOn = null, Guid? premises = null,
        IReadOnlyList<OrganizationIdentifierInput>? identifiers = null)
    {
        var created = await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            NameTypes.Business, name, null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null, OrganizationType: type, PremisesLocationId: premises, Identifiers: identifiers));
        await using var db = CreateDb();
        var id = await db.Names.Where(n => n.RecordNumber == created.RecordNumber).Select(n => n.Id).SingleAsync();
        if (closedOn is { } day)
            await Send(Versioned(new SaveOrganizationDetailsCommand(id, type, day, null)));
        return id;
    }

    private Task<SearchAllResult> SearchOrganizationsAsync(string term, string? type = null, bool notRecorded = false) =>
        Send(new SearchAllQuery(term, SearchKinds.Organization, 1, 25, type, notRecorded));

    private static IReadOnlyList<SearchResultItemDto> OrganizationRows(SearchAllResult result) =>
        result.Groups.SingleOrDefault(g => g.Kind == SearchKinds.Organization)?.Items ?? [];

    [Fact]
    public async Task An_organization_is_found_without_its_legal_form_and_a_final_s_so_its_names_find_each_other()
    {
        var store = await OrganizationAsync("Walgreens #4412");
        var company = await OrganizationAsync("Walgreen Co.");
        var walgreen = await PersonAsync("Walgreen", "Ada");
        var telephone = await OrganizationAsync("AT&T Store");

        // 1.13 D9's organization name: "Walgreen Co." and "Walgreens #4412" are both WALGREEN, whichever is typed. Every word
        // equals one of their keys, so they rank together and are listed by name.
        foreach (var term in new[] { "Walgreen Co.", "Walgreens #4412", "walgreens", "The Walgreen Company" })
        {
            var result = await SearchAsync(term);
            Assert.Equal([company, store], IdsOf(result, SearchKinds.Organization));
            Assert.Equal([company, store], await NamesListAsync(term, NameTypes.Business));
        }

        // A person keeps the person's reading: the legal-form word is a word of the name to match, and no S is dropped, so
        // "Walgreens" finds the person only by how it sounds (D5).
        Assert.Equal([walgreen.Id], PersonsOf(await SearchAsync("Walgreen")));
        Assert.Empty(PersonsOf(await SearchAsync("Walgreen Co.")));
        Assert.True(Assert.Single(PersonRows(await SearchAsync("Walgreens")), r => r.RecordId == walgreen.Id).SoundsLike);

        // "&" is AND, as the organization's keys read it; a name of legal-form words only is matched by them.
        Assert.Equal([telephone], IdsOf(await SearchAsync("AT and T"), SearchKinds.Organization));
        Assert.Equal([telephone], IdsOf(await SearchAsync("AT&T"), SearchKinds.Organization));
        var theCompany = await OrganizationAsync("The Company Store");
        Assert.Equal([theCompany], IdsOf(await SearchAsync("The Company"), SearchKinds.Organization));

        // A word's organization form is matched whole, not as a start: "Ross" (ROS) finds neither Rosa's nor Rosewood.
        var ross = await OrganizationAsync("Ross Dress for Less");
        await OrganizationAsync("Rosa's Cafe");
        await OrganizationAsync("Rosewood Hotel");
        Assert.Equal([ross], IdsOf(await SearchAsync("Ross"), SearchKinds.Organization));
        Assert.Equal([ross], await NamesListAsync("Ross", NameTypes.Business));

        // A legal-form word is kept where the rest is too short to search by (A5): "The A" is not "A" alone.
        var alamo = await OrganizationAsync("The Alamo Grill");
        await OrganizationAsync("Acme Supply");
        Assert.Equal([alamo], IdsOf(await SearchAsync("The A"), SearchKinds.Organization));

        // The Names list of every type keeps the person's reading; a filter that keeps organizations alone reads the
        // organization's, as the list of organizations does.
        var everyType = await NamesListAsync("Walgreen Co.");
        Assert.Contains(company, everyType);
        Assert.DoesNotContain(store, everyType);
        Assert.Equal([company, store], (await Send(new GetNamesPageQuery(
            new NameSearchCriteria(NameContains: "Walgreen Co.", OrganizationTypeNotRecorded: true), PageSize: 100))).Items.Select(n => n.Id));
    }

    [Fact]
    public async Task An_organization_is_found_by_a_trade_name_of_several_words_typed_whole()
    {
        var holdings = await OrganizationAsync("JD Holdings LLC");
        await Send(new SaveNameAliasCommand(holdings, null, null, "Joe's Diner", null, null));
        var garage = await OrganizationAsync("Joe's Garage");

        // A business's alias is keyed by its joined forms only (1.13 PR 3b), so no word but the first starts one of its keys:
        // the words typed together start the plain joined form or equal the organization's.
        Assert.Equivalent(new[] { garage, holdings }, IdsOf(await SearchAsync("Joe's"), SearchKinds.Organization), strict: true);
        foreach (var term in new[] { "Joe's Diner", "Joes Diner LLC", "Joe Diner", "joe's din" })
        {
            Assert.Equal([holdings], IdsOf(await SearchAsync(term), SearchKinds.Organization));
            Assert.Equal([holdings], await NamesListAsync(term, NameTypes.Business));
        }

        // A person's reading has no joined form: the Names list of every type does not find the trade name's words apart.
        Assert.DoesNotContain(holdings, await NamesListAsync("Joe's Diner"));
    }

    [Fact]
    public async Task A_business_whose_keys_are_not_yet_rewritten_is_still_found_by_its_organization_name()
    {
        var store = await OrganizationAsync("Walgreens #4412");

        // An index from before 1.13 PR 3b's backfill: only the form names had before (WALGREENS), not WALGREEN (D10).
        await using (var db = CreateDb())
        {
            await db.NameMatchKeyReadModels.Where(k => k.NameId == store && k.LastNameKey == "WALGREEN").ExecuteDeleteAsync();
            Assert.Equal(["WALGREENS"], await db.NameMatchKeyReadModels.Where(k => k.NameId == store).Select(k => k.LastNameKey).ToListAsync());
        }

        Assert.Equal([store], IdsOf(await SearchAsync("Walgreen Co."), SearchKinds.Organization));
        Assert.Equal([store], IdsOf(await SearchAsync("Walgreens"), SearchKinds.Organization));
    }

    [Fact]
    public async Task A_closed_organization_follows_the_open_ones_it_ranks_with_and_its_row_carries_the_type_and_the_date()
    {
        var closedOn = new DateOnly(2025, 8, 31);
        var arcade = await OrganizationAsync("Plano Video Arcade", OrganizationTypes.Business, closedOn);
        var zone = await OrganizationAsync("Plano Video Zone", OrganizationTypes.Business);
        var unclassified = await OrganizationAsync("Plano Videoland");

        // Every word a key: the open Zone before the closed Arcade, though the Arcade comes first by name. Videoland's
        // name only begins with the word, so it ranks after both, open as it is.
        var rows = OrganizationRows(await SearchAsync("Plano Video"));
        Assert.Equal([zone, arcade, unclassified], rows.Select(r => r.RecordId));
        Assert.Equal((OrganizationTypes.Business, (DateOnly?)closedOn), (rows[1].OrganizationType, rows[1].ClosedOn));
        Assert.Equal((OrganizationTypes.Business, (DateOnly?)null), (rows[0].OrganizationType, rows[0].ClosedOn));
        Assert.Equal(((string?)null, (DateOnly?)null), (rows[2].OrganizationType, rows[2].ClosedOn));

        // A person's row carries neither.
        await PersonAsync("Plano", "Video");
        var person = Assert.Single(PersonRows(await SearchAsync("Plano Video")));
        Assert.Equal(((string?)null, (DateOnly?)null), (person.OrganizationType, person.ClosedOn));
    }

    [Fact]
    public async Task The_type_filter_narrows_the_organizations_alone_to_a_type_or_to_those_not_recorded()
    {
        var school = await OrganizationAsync("Plano Senior High School", OrganizationTypes.School);
        var pharmacy = await OrganizationAsync("Plano Pharmacy", OrganizationTypes.Business);
        var lanes = await OrganizationAsync("Plano Lanes");
        var person = await PersonAsync("Plano", "Ada");

        Assert.Equal([lanes, pharmacy, school], IdsOf(await SearchOrganizationsAsync("Plano"), SearchKinds.Organization));
        Assert.Equal([school], IdsOf(await SearchOrganizationsAsync("Plano", OrganizationTypes.School), SearchKinds.Organization));
        // The code is read in any letter case, as the Names list reads it.
        Assert.Equal([school], IdsOf(await SearchOrganizationsAsync("Plano", "school"), SearchKinds.Organization));
        Assert.Equal([lanes], IdsOf(await SearchOrganizationsAsync("Plano", notRecorded: true), SearchKinds.Organization));
        Assert.Empty(IdsOf(await SearchOrganizationsAsync("Plano", OrganizationTypes.Religious), SearchKinds.Organization));

        // Without a kind the filter narrows the organizations group and leaves every other group as it was: a person, whose
        // type is never recorded, is not among the organizations "not recorded" and is still among the persons.
        var all = await Send(new SearchAllQuery("Plano", null, 1, 25, OrganizationTypeNotRecorded: true));
        Assert.Equal([lanes], IdsOf(all, SearchKinds.Organization));
        Assert.Equal([person.Id], PersonsOf(all));
    }

    [Fact]
    public async Task An_organization_row_names_no_premises_identifier_or_other_record()
    {
        var premises = await CreateLocationAsync("Spring Creek Pkwy", "Plano");
        var fein = await RoleAsync(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein);
        var store = await OrganizationAsync("Kessler Hardware", OrganizationTypes.Business, premises: premises,
            identifiers: [new OrganizationIdentifierInput(fein, "74-6031823", "IRS")]);

        var row = Assert.Single(OrganizationRows(await SearchAsync("Kessler Hardware")));
        Assert.Equal((store, "Kessler Hardware", "Name"), (row.RecordId, row.Title, row.MatchedOn));
        Assert.Empty(row.Details);
        Assert.Null(row.Date);
        Assert.Null(row.Status);
        var json = System.Text.Json.JsonSerializer.Serialize(row);
        Assert.DoesNotContain("Spring Creek", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(premises.ToString(), json, StringComparison.OrdinalIgnoreCase);
        IdentifierLeakAssert.NotInJson(json, "6031823");
    }
}

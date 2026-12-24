using System.Globalization;
using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.Search;

/// <summary>
/// Field contacts in the search box (roadmap 1.17, PR 9, D22), through the real pipeline on SQLite: one is found by its record
/// number and by nothing on it, its row and the search's audit row tell of nobody on it, protected or not, and a contact the
/// caller may not see is absent and uncounted, for a caller who reads contacts and for one who does not.
/// </summary>
public sealed class SearchFieldContactTests : FieldContactHarness
{
    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    private Task<SearchAllResult> SearchAsync(string term, string? kind = null) => Send(new SearchAllQuery(term, kind));
    private Task<SearchAllResult> SearchAsync(long number, string? kind = null) => SearchAsync(number.ToString(CultureInfo.InvariantCulture), kind);

    private async Task<SearchResultItemDto> RowAsync(long number)
    {
        var group = Assert.Single((await SearchAsync(number)).Groups, g => g.Kind == SearchKinds.FieldContact);
        Assert.Equal((1, false), (group.Count, group.CountIsCapped));
        return Assert.Single(group.Items);
    }

    /// <summary>The number finds no contact, among every kind and asked for alone, and the trail names none.</summary>
    private async Task AssertAbsentAsync(FieldContactSavedDto contact)
    {
        foreach (var kind in new[] { null, SearchKinds.FieldContact })
        {
            var result = await SearchAsync(contact.RecordNumber, kind);
            Assert.DoesNotContain(result.Groups, g => g.Kind == SearchKinds.FieldContact);
            Assert.DoesNotContain(LastSearch().Subjects, s => s.RecordType == AuditSubjects.FieldContact);
            Assert.DoesNotContain(contact.Id.ToString(), JsonSerializer.Serialize(result), StringComparison.OrdinalIgnoreCase);
        }
    }

    private AuditAccessEntry LastSearch() => _audit.Entries.Last(e => e.RequestName == nameof(SearchAllQuery));

    [Fact]
    public async Task A_contact_is_found_by_its_number_and_shows_its_kind_reason_day_and_where_it_stands()
    {
        var entry = await EntryAsync(FieldContactKind.Detention, Basis);
        var reason = (await OptionsAsync()).Reasons.Single(r => r.Id == entry.ReasonId).Label;
        var contact = await CreateAsync(entry);

        var draft = await RowAsync(contact.RecordNumber);
        Assert.Equal((SearchKinds.FieldContact, contact.Id, contact.RecordNumber, $"#{contact.RecordNumber}", "Draft", "Record number"),
            (draft.Kind, draft.RecordId, draft.RecordNumber, draft.Title, draft.Status, draft.MatchedOn));
        Assert.Equal(["Detention", reason], draft.Details);
        // Half past ten at night at the agency, already the 15th in UTC.
        Assert.Equal(new DateOnly(2026, 7, 14), draft.Date);

        // Its own row in the trail, by its number too; and it is asked for alone as well.
        Assert.Equal(contact.Id, Assert.Single(Assert.Single((await SearchAsync(contact.RecordNumber, SearchKinds.FieldContact)).Groups).Items).RecordId);
        Assert.Equal([new AuditSubject(AuditSubjects.FieldContact, contact.Id, contact.RecordNumber)], LastSearch().Subjects);

        // A detention goes to the agency's reviewers by default.
        await SubmitAsync(contact.Id);
        Assert.Equal("Awaiting review", (await RowAsync(contact.RecordNumber)).Status);
        As(Supervisor);
        await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)));
        Assert.Equal("Reviewed", (await RowAsync(contact.RecordNumber)).Status);
    }

    [Fact]
    public async Task A_stop_shows_the_reason_its_stop_data_gives_as_the_list_does()
    {
        var stop = await StoredAsync(await DraftStopAsync());

        Assert.Equal(["Motor vehicle stop", "Moving traffic violation"], (await RowAsync(stop.RecordNumber)).Details);
    }

    [Fact]
    public async Task A_contact_comes_with_the_reports_first_for_a_number_and_a_part_of_its_number_does_not_find_it()
    {
        var contact = await CreateAsync(Described());
        var number = contact.RecordNumber.ToString(CultureInfo.InvariantCulture);

        Assert.Equal(
            [SearchKinds.Incident, SearchKinds.Arrest, SearchKinds.Citation, SearchKinds.FieldContact, SearchKinds.Case],
            (await SearchAsync(number)).SearchedKinds.Take(5));
        foreach (var part in new[] { number[..^1], number[1..], number + "0" })
            Assert.DoesNotContain((await SearchAsync(part)).Groups, g => g.Kind == SearchKinds.FieldContact);
    }

    /// <summary>D9: whoever knows somebody on it, the plate, the place or the officer's words is not told that there is a contact.</summary>
    [Fact]
    public async Task Nothing_on_a_contact_finds_it_and_its_row_names_nobody()
    {
        var driver = await CreateNameAsync("Zebraname", "Jordan", dob: new DateTime(1990, 5, 20));
        var vehicle = await VehicleAsync();
        var contact = await CreateAsync(await EntryAsync(FieldContactKind.MotorVehicleStop, "Zebrabasis at the light",
            Named(driver, FieldContactPersonRole.Driver) with { VehicleNumber = 1, DescriptionAtTime = "Zebracoat" }) with
        {
            LocationId = await CreateLocationAsync("Zebrastreet", "Galveston"), LocationDetail = "Zebradetail", Narrative = "Zebranarrative",
            Vehicles = [new() { VehicleId = vehicle, Description = "Zebradent" }],
        });

        foreach (var term in new[]
                 {
                     "Zebraname", "Zebraname, Jordan", "5/20/1990", "ABC1234", "1HGCM82633A004352", "Zebrastreet", "Galveston", "Zebrabasis", "Zebracoat",
                     "Zebradetail", "Zebranarrative", "Zebradent", "Detention", "Motor vehicle stop",
                 })
        {
            Assert.DoesNotContain((await SearchAsync(term)).Groups, g => g.Kind == SearchKinds.FieldContact);
            Assert.Empty((await SearchAsync(term, SearchKinds.FieldContact)).Groups);
        }

        var row = JsonSerializer.Serialize(await RowAsync(contact.RecordNumber));
        foreach (var said in new[] { "Zebra", "Jordan", "Galveston", "ABC1234", "1HGCM82633A004352", driver.ToString(), vehicle.ToString() })
            Assert.DoesNotContain(said, row, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 1.27: a contact with a protected victim on it reads the same for whoever may see the true name and whoever may not, and the
    /// trail does not say that anyone was shown one; so its row gives neither the name, the vehicle nor that something is hidden.
    /// </summary>
    [Fact]
    public async Task A_contact_that_hides_a_protected_victim_reads_the_same_to_everyone()
    {
        var (contact, incident, victim, _, _) = await VictimAsync();
        var stored = await StoredAsync(contact);

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        var hidden = JsonSerializer.Serialize(await RowAsync(stored.RecordNumber));
        var hiddenSubjects = LastSearch().Subjects;
        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        var shown = JsonSerializer.Serialize(await RowAsync(stored.RecordNumber));

        Assert.Equal(shown, hidden);
        foreach (var told in new[] { "Pseudovictim", "Alma", "A.B.", "ABC1234", victim.ToString(), incident.ToString() })
            Assert.DoesNotContain(told, hidden, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([new AuditSubject(AuditSubjects.FieldContact, contact, stored.RecordNumber)], hiddenSubjects);
        Assert.Equal(hiddenSubjects, LastSearch().Subjects);

        // Nor does what the victim was in, or who they are, lead to it.
        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        foreach (var term in new[] { "Pseudovictim", "Alma Pseudovictim", "ABC1234", "5/20/1990" })
            Assert.DoesNotContain((await SearchAsync(term)).Groups, g => g.Kind == SearchKinds.FieldContact);
    }

    [Fact]
    public async Task A_restricted_sealed_or_deleted_contact_and_another_agencys_are_absent_and_uncounted()
    {
        var juvenile = await CreateAsync(Described(low: 13, high: 15));
        var sealedContact = await CreateAsync(Described());
        await SealAsync(RestrictableRecordTypes.FieldContact, sealedContact.Id);
        var deleted = await CreateAsync(Described());
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(deleted.Id, "Entered twice"));

        // A colleague who qualifies for no restriction; the contact's author does for a juvenile's (1.3), and nobody of them for a seal.
        As(Colleague);
        ActWith(OfficerWithout(Permissions.RestrictedJuvenile));
        await AssertAbsentAsync(juvenile);
        await AssertAbsentAsync(sealedContact);
        await AssertAbsentAsync(deleted);
        As(Officer);
        Assert.Equal(juvenile.Id, (await RowAsync(juvenile.RecordNumber)).RecordId);
        await AssertAbsentAsync(sealedContact);

        // Deleted contacts are the list's to find, for those who may see them, as deleted reports are (1.14 D8).
        As(Supervisor);
        Assert.Contains(Permissions.FieldContactDelete, RolePermissions.For(RoleNames.Supervisor));
        await AssertAbsentAsync(deleted);

        // Another agency of the jurisdiction, whatever its user holds.
        ActAs(UserB, AgencyB);
        ActWith(Permissions.All.ToHashSet());
        foreach (var contact in new[] { juvenile, sealedContact, deleted })
            await AssertAbsentAsync(contact);
    }

    [Fact]
    public async Task A_contact_outside_the_callers_read_scope_is_absent()
    {
        var mine = await CreateAsync(Described());
        As(Colleague);
        var theirs = await CreateAsync(Described());

        As(Officer);
        ActWith(RolePermissions.For(RoleNames.Officer), new Dictionary<string, PermissionScope> { [Permissions.FieldContactRead] = PermissionScope.Own });
        Assert.Equal(mine.Id, (await RowAsync(mine.RecordNumber)).RecordId);
        await AssertAbsentAsync(theirs);
    }

    [Fact]
    public async Task Without_the_contacts_read_or_an_agency_they_are_neither_searched_nor_named_among_the_kinds()
    {
        var contact = await CreateAsync(Described());
        void WithoutTheRead() =>
            ActWith(RolePermissions.For(RoleNames.Officer).Where(p => !p.StartsWith("fieldcontact.", StringComparison.Ordinal)).ToHashSet());
        void InNoAgency() => ActAs(Officer, Guid.Empty);

        foreach (var become in new Action[] { WithoutTheRead, InNoAgency })
        {
            become();
            Assert.DoesNotContain(SearchKinds.FieldContact, (await SearchAsync(contact.RecordNumber)).SearchedKinds);
            Assert.Empty((await SearchAsync(contact.RecordNumber, SearchKinds.FieldContact)).SearchedKinds);
            await AssertAbsentAsync(contact);
        }
    }
}

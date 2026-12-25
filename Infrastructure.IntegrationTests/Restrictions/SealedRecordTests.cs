using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Mugshots.Queries.GetMugshotContent;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Search;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.20 PR 7a (3.3 D18, D25): what a seal closes beyond the record itself (<c>RestrictedRecordSurfaceTests.Sealed</c>): an access
/// list, the names only it shows, what was learned from it (a name's details, a vehicle's people, a photograph), and what the
/// auditor reads of it. Nothing seals a record before PR 7b: the mark is written as its executor will write it.
/// </summary>
public sealed partial class SealedRecordTests : MasterIndexHarness
{
    private static readonly Guid Reader = Guid.NewGuid();
    private static readonly Guid Custodian = Guid.NewGuid();
    private static readonly Guid Listed = Guid.NewGuid();
    private static readonly Guid Member = Guid.NewGuid();

    /// <summary>Everything any role could be given but the custodian's own permission.</summary>
    private static readonly IReadOnlySet<string> AllButTheCustodians = Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet();

    private readonly Organizations _organization = new();

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IUserOrganization>(_organization);

    private void AsReader() { ActAs(Reader, AgencyA); ActWith(AllButTheCustodians); }

    private void AsAuthor() { ActAs(UserA, AgencyA); ActWith(AllButTheCustodians); }

    private void AsCustodian() { ActAs(Custodian, AgencyA); ActWith(Permissions.All.ToHashSet()); }

    /// <summary>The custodian of another agency of the jurisdiction, who shares the indices: no custodian of this one's records.</summary>
    private void AsAnotherAgencysCustodian() { ActAs(UserB, AgencyB); ActWith(Permissions.All.ToHashSet()); }

    private static DateTime YearsAgo(int years) => new DateTime(2026, 1, 15).AddYears(-years);

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];

    private async Task<Guid> OnReportAsync(Guid incidentId, string last, string first, string role = "Suspect")
    {
        var name = await CreateNameAsync(last, first, YearsAgo(40));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, name, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));
        return name;
    }

    /// <summary>An adult's arrest with no incident.</summary>
    private async Task<(Guid Id, long Number)> ArrestOfAsync(Guid nameId)
    {
        var number = await Send(new CreateArrestCommand(nameId, new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Unspecified), [], NextIncidentNumber("AR-")));
        await using var db = CreateDb();
        return (await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync(), number);
    }

    private async Task<bool> SeesNameAsync(Guid nameId, string first)
    {
        var byId = await Send(new GetNameByIdQuery(nameId)) is not null;
        Assert.Equal(byId, (await Send(new SearchNamesQuery(NameContains: first))).Any(n => n.Id == nameId));
        Assert.Equal(byId, (await Send(new GetNamesPageQuery(PageSize: 100))).Items.Any(n => n.Id == nameId));
        Assert.Equal(byId, await Send(new GetNameProfileQuery(nameId)) is not null);
        return byId;
    }

    /// <summary>#509: a list names people and units, and a unit's default adds one, all of whom a seal closes the record to.</summary>
    [Fact]
    public async Task No_access_list_opens_a_sealed_report()
    {
        AsAuthor();
        var incidentId = await CreateIncidentAsync();
        Guid unitId;
        await using (var db = CreateDb())
        {
            var unit = OrgUnit.Create(JurisdictionId, AgencyA, "Investigations", "INV", OrgUnitKind.Division, null, null);
            db.OrgUnits.Add(unit);
            await db.SaveChangesAsync();
            unitId = unit.Id;
        }
        _organization.Covering[Member] = [unitId];
        UserAgencies[Listed] = AgencyA;
        UserAgencies[UserA] = AgencyA;
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Officer-involved shooting."));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, incidentId, [UserA, Listed], [unitId]));

        async Task<bool> SeesAsync(Guid user)
        {
            ActAs(user, AgencyA);
            ActWith(RolePermissions.For(RoleNames.Officer));
            return await Send(new GetIncidentByIdQuery(incidentId)) is not null;
        }
        Assert.True(await SeesAsync(Listed));
        Assert.True(await SeesAsync(Member));

        await SealAsync(RestrictableRecordTypes.Incident, incidentId);
        Assert.False(await SeesAsync(Listed));
        Assert.False(await SeesAsync(Member));
        Assert.False(await SeesAsync(UserA));

        await SealAsync(RestrictableRecordTypes.Incident, incidentId, sealedNow: false);
        Assert.True(await SeesAsync(Listed));
        Assert.True(await SeesAsync(Member));
        Assert.False(await SeesAsync(Reader));
    }

    /// <summary>Everybody on a sealed report, not only its suspects, and only while no open record shows them.</summary>
    [Fact]
    public async Task A_name_that_only_a_sealed_report_shows_is_the_custodians_until_another_record_shows_it()
    {
        AsAuthor();
        var sealedReport = await CreateIncidentAsync();
        var openReport = await CreateIncidentAsync();
        var suspect = await OnReportAsync(sealedReport, "SUTTER", "ONLYHERE");
        var victim = await OnReportAsync(sealedReport, "SUTTER", "HARMED", "Victim");
        var both = await OnReportAsync(sealedReport, "SUTTER", "TWICE");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, openReport, both, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        Assert.True(await SeesNameAsync(suspect, "ONLYHERE"));

        await SealAsync(RestrictableRecordTypes.Incident, sealedReport);

        foreach (var become in new Action[] { AsReader, AsAuthor })
        {
            become();
            Assert.False(await SeesNameAsync(suspect, "ONLYHERE"));
            Assert.False(await SeesNameAsync(victim, "HARMED"));
            Assert.True(await SeesNameAsync(both, "TWICE"));
        }
        // Another agency of the jurisdiction, which shares the index, sees no more, and nor does its own custodian.
        AsAnotherAgencysCustodian();
        Assert.False(await SeesNameAsync(suspect, "ONLYHERE"));

        AsCustodian();
        Assert.True(await SeesNameAsync(suspect, "ONLYHERE"));
        Assert.True(await SeesNameAsync(victim, "HARMED"));

        // Put on an open record since, a name is everybody's again; and so are the rest once the seal is lifted.
        AsCustodian();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, openReport, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        AsReader();
        Assert.True(await SeesNameAsync(victim, "HARMED"));
        Assert.False(await SeesNameAsync(suspect, "ONLYHERE"));
        await SealAsync(RestrictableRecordTypes.Incident, sealedReport, sealedNow: false);
        AsReader();
        Assert.True(await SeesNameAsync(suspect, "ONLYHERE"));
    }

    [Fact]
    public async Task A_persons_details_learned_from_a_sealed_arrest_are_left_out_whole_and_find_nobody()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "DEXTER", "Witness");
        var arrest = await ArrestOfAsync(person);
        const string from = InvolvementOwnerTypes.Arrest;
        await Send(new SaveNameAliasCommand(person, null, null, "QUILLFEATHER", "DEX", null, from, arrest.Id));
        await Send(new SaveNameAliasCommand(person, null, null, "MARLOWE", "DEXTER", null));
        await Send(new SaveNameAdditionalDateOfBirthCommand(person, null, YearsAgo(38), from, arrest.Id));
        await Send(new SaveNameEmailCommand(person, null, "dex@example.test", from, arrest.Id));
        await Send(new SaveNameEmployerCommand(person, null, "Example Freight", null, "Driver", null, null, from, arrest.Id));
        await Send(new SaveNameAddressCommand(person, null, await CreateLocationAsync("Sealed St"), null, null, null, from, arrest.Id));
        await Send(new SaveNameScarMarkTattooCommand(person, null, null, null, "Anchor, left forearm", from, arrest.Id));
        await Send(new RecordNameDescriptorsCommand(person, new DateTime(2026, 12, 1), 70, 180, null, null, null, from, arrest.Id));

        // A field contact of theirs, which the search of the contacts finds by what the caller knows of the person.
        var reason = (await Send(new GetFieldContactOptionsQuery())).Reasons[0].Id;
        var contact = (await Send(new CreateFieldContactCommand(new FieldContactEntry
        {
            Kind = FieldContactKind.Consensual, ReasonId = reason, LocationId = await CreateLocationAsync(),
            ContactedAt = new DateTimeOffset(2026, 7, 14, 22, 30, 0, TimeSpan.FromHours(-5)),
            Persons = [new() { Role = FieldContactPersonRole.Contacted, NameId = person }],
        }))).Id;

        static int Rows(NameProfileDto p) => p.Aliases.Count + p.AdditionalDatesOfBirth.Count + p.Emails.Count + p.Employers.Count
            + p.Addresses.Count + p.ScarsMarksTattoos.Count + p.DescriptorHistory.Count;
        async Task<bool> FoundAsync(string text) =>
            (await Send(new SearchNamesQuery(NameContains: text))).Any(n => n.Id == person)
            | (await Send(new SearchAllQuery(text))).Groups.SelectMany(g => g.Items).Any(i => i.RecordId == person);
        async Task<bool> MatchedAsync() =>
            (await Send(new FindNameMatchesQuery(NameTypes.Person, "QUILLFEATHER", "DEX", YearsAgo(38)))).Any(m => m.NameId == person);

        async Task<bool> OnContactAsync(SearchFieldContactsQuery search) => (await Send(search)).Items.Any(c => c.Id == contact);

        AsReader();
        var before = Rows((await Send(new GetNameProfileQuery(person)))!);
        Assert.Equal(8, before);
        Assert.True(await FoundAsync("QUILLFEATHER"));
        Assert.True(await MatchedAsync());
        Assert.True(await OnContactAsync(new(Name: "QUILLFEATHER")));

        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);

        foreach (var become in new Action[] { AsReader, AsAuthor, AsAnotherAgencysCustodian })
        {
            become();
            var shown = (await Send(new GetNameProfileQuery(person)))!;
            Assert.Equal("MARLOWE", Assert.Single(shown.Aliases).LastOrBusinessName);
            Assert.Equal(1, Rows(shown));
            Assert.False(await FoundAsync("QUILLFEATHER"));
            Assert.True(await FoundAsync("MARLOWE"));
            Assert.False(await MatchedAsync());
            Assert.False(await OnContactAsync(new(Name: "QUILLFEATHER")));
            Assert.False(await OnContactAsync(new(DateOfBirth: DateOnly.FromDateTime(YearsAgo(38)))));
        }
        AsReader();
        Assert.True(await OnContactAsync(new(Name: "MARLOWE")));

        AsCustodian();
        Assert.True(await OnContactAsync(new(Name: "QUILLFEATHER")));
        Assert.True(await OnContactAsync(new(DateOfBirth: DateOnly.FromDateTime(YearsAgo(38)))));
        var whole = (await Send(new GetNameProfileQuery(person)))!;
        Assert.Equal(before, Rows(whole));
        Assert.Equal(arrest.Id, whole.Emails.Single().Provenance.SourceOwnerId);
        Assert.True(await FoundAsync("QUILLFEATHER"));
        Assert.True(await MatchedAsync());
    }

    [Fact]
    public async Task A_vehicles_link_to_a_person_learned_from_a_sealed_arrest_is_left_out_on_both_pages()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "GRETA", "Witness");
        var arrest = await ArrestOfAsync(person);
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
        }))).Id;
        var link = await Send(new LinkVehiclePersonCommand(vehicle, person, VehiclePersonRoles.KnownUser, VehiclePersonBases.Report,
            SourceOwnerType: InvolvementOwnerTypes.Arrest, SourceOwnerId: arrest.Id));

        async Task<bool> LinkedAsync()
        {
            var onVehicle = (await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!.Any(l => l.NameId == person && !l.IsRemoved);
            Assert.Equal(onVehicle, (await Send(new GetVehiclesPageQuery(PersonNameId: person))).Items.Any(v => v.Id == vehicle));
            return onVehicle;
        }
        AsReader();
        Assert.True(await LinkedAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);
        Assert.False(await LinkedAsync());
        AsAuthor();
        Assert.False(await LinkedAsync());
        // Nor can it be changed by an id noted before.
        foreach (var refused in new Func<Task>[]
                 {
                     () => Send(new EndVehiclePersonLinkCommand(vehicle, link, new DateTime(2026, 12, 2))),
                     () => Send(new RemoveVehiclePersonLinkCommand(vehicle, link)),
                 })
            Assert.Equal("Person link not found.", (await Assert.ThrowsAsync<InvalidOperationException>(refused)).Message);
        AsCustodian();
        Assert.True(await LinkedAsync());
        await Send(new RemoveVehiclePersonLinkCommand(vehicle, link));
        Assert.False(await LinkedAsync());
    }

    [Fact]
    public async Task A_sealed_arrests_photograph_is_the_custodians_and_no_names_primary_photograph()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "IRIS", "Witness");
        var arrest = await ArrestOfAsync(person);
        var older = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, person, "older.png", "image/png", Png));
        var booking = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, arrest.Id, "booking.png", "image/png", Png, MakePrimary: true));
        // The same photograph on the person's name record, as their primary one.
        await using (var db = CreateDb())
        {
            db.MugshotLinks.Add(new MugshotLink(JurisdictionId, booking, MugshotOwnerTypes.Name, person, UserA, isPrimary: false, 1));
            await db.SaveChangesAsync();
        }
        await Send(new SetPrimaryMugshotCommand(booking, MugshotOwnerTypes.Name, person));

        async Task<string?> PrimaryAsync() => (await Send(new GetNamesPageQuery(PageSize: 100))).Items.Single(n => n.Id == person).PrimaryMugshotUrl;
        async Task<List<Guid>> ListedAsync() =>
            (await Send(new GetMugshotsByOwnerQuery(MugshotOwnerTypes.Name, person))).Select(m => m.Id).Order().ToList();
        AsReader();
        Assert.Contains(booking.ToString("N"), (await PrimaryAsync())!, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await Send(new GetMugshotContentQuery(booking)));

        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);

        foreach (var become in new Action[] { AsReader, AsAuthor, AsAnotherAgencysCustodian })
        {
            become();
            Assert.Contains(older.ToString("N"), (await PrimaryAsync())!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal([older], await ListedAsync());
            Assert.Null(await Send(new GetMugshotContentQuery(booking)));
            Assert.NotNull(await Send(new GetMugshotContentQuery(older)));
            // An id the reader is not shown is one that is not there.
            Assert.Equal("Mugshot link not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new SetPrimaryMugshotCommand(booking, MugshotOwnerTypes.Name, person)))).Message);
            Assert.Equal("Mugshot link not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Send(new UnlinkMugshotFromOwnerCommand(booking, MugshotOwnerTypes.Name, person)))).Message);
        }

        AsCustodian();
        Assert.NotNull(await Send(new GetMugshotContentQuery(booking)));
        Assert.Equal(new[] { older, booking }.Order(), await ListedAsync());
        // The row every reader's list is made of is one row, so it shows the custodian no more.
        Assert.Contains(older.ToString("N"), (await PrimaryAsync())!, StringComparison.OrdinalIgnoreCase);

        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id, sealedNow: false);
        AsReader();
        Assert.Contains(booking.ToString("N"), (await PrimaryAsync())!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>3.3 D25: who, when and what kind of act, and "a sealed record" for the rest; and no filter that says more finds the row.</summary>
    [Fact]
    public async Task The_auditor_reads_that_a_sealed_record_was_touched_and_not_which()
    {
        AsAuthor();
        var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", "OTTO", "Witness");
        var arrest = await ArrestOfAsync(person);
        var other = await ArrestOfAsync(person);
        // Its row is the name's own, and says what it was learned from.
        await Send(new SaveNameAliasCommand(person, null, null, "QUILLFEATHER", "OTTO", null, InvolvementOwnerTypes.Arrest, arrest.Id));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);
        AsCustodian();
        Assert.NotNull(await Send(new GetArrestByIdQuery(arrest.Id)));

        async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(AuditLogSearchRequest? asked = null) =>
            (await Send(new GetJurisdictionAuditLogsQuery((asked ?? new AuditLogSearchRequest()) with { PageSize = 200 }))).Items;
        var stamped = new HashSet<Guid>();
        await using (var db = CreateDb())
            stamped.UnionWith(await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.AggregateId == arrest.Id || a.RestrictedRecordId == arrest.Id).Select(a => a.Id).ToListAsync());
        var aliasRow = (await RowsAsync()).Single(r => r.AggregateId == person && r.Payload.Contains(arrest.Id.ToString(), StringComparison.Ordinal)).Id;
        Assert.Contains(aliasRow, stamped);

        var custodians = (await RowsAsync()).Where(r => stamped.Contains(r.Id)).ToList();
        Assert.Contains(custodians, r => r.RecordType == RestrictableRecordTypes.Arrest && r.AggregateId == arrest.Id && r.RecordNumber == arrest.Number);

        AsReader();
        var rows = (await RowsAsync()).Where(r => stamped.Contains(r.Id)).ToList();
        Assert.Equal(custodians.Select(r => r.Id).Order(), rows.Select(r => r.Id).Order());
        Assert.All(rows, r =>
        {
            Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedRecordType, r.Category), (r.RecordType, r.EventType, r.ActionType));
            Assert.Equal(AuditLogQueryExecutor.SealedMessage, r.Message);
            Assert.True(r.RecordRestricted);
            Assert.Null(r.RecordNumber);
            Assert.Null(r.NavigationUrl);
            Assert.Null(r.CorrelationId);
            Assert.Null(r.AccessOutcome);
            Assert.Equal((Guid.Empty, 0L, string.Empty), (r.AggregateId, r.AggregateVersion, r.Payload));
        });
        Assert.Contains(rows, r => r.UserId == UserA);
        Assert.Contains(rows, r => r.UserId == Custodian);

        // To the custodian of another agency, who holds every permission there is, no more.
        AsAnotherAgencysCustodian();
        Assert.All((await RowsAsync()).Where(r => stamped.Contains(r.Id)), r =>
            Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedMessage), (r.RecordType, r.Message)));
        Assert.Contains(await RowsAsync(), r => stamped.Contains(r.Id));
        Assert.DoesNotContain(await RowsAsync(new(RecordType: RestrictableRecordTypes.Arrest)), r => stamped.Contains(r.Id));
        AsReader();

        // Not by the record's type, its number, the act's name, the request it was part of, or its text; nor by the number of the person
        // the row is about, or its place among the others.
        var personNumber = await NumberOfNameAsync(person);
        var correlation = custodians.Select(r => r.CorrelationId).First(c => c is not null);
        foreach (var asked in new AuditLogSearchRequest[]
                 {
                     new(RecordType: RestrictableRecordTypes.Arrest), new(RecordNumber: arrest.Number),
                     new(RecordNumber: arrest.Number, SubjectRecordType: RestrictableRecordTypes.Arrest),
                     new(ActionType: custodians.First(r => r.AggregateId == arrest.Id).ActionType), new(CorrelationId: correlation),
                     new(RecordNumber: personNumber), new(RecordNumber: personNumber, SubjectRecordType: AuditSubjects.Name),
                     new(SortField: AuditLogSortFields.RecordType), new(SortField: AuditLogSortFields.ActionType, SortDescending: false),
                     new(SortField: AuditLogSortFields.EventType),
                     new(SearchText: "arrest", FromUtc: DateTime.UtcNow.AddDays(-1), ToUtc: DateTime.UtcNow.AddDays(1)),
                 })
            Assert.DoesNotContain(await RowsAsync(asked), r => stamped.Contains(r.Id));
        Assert.Contains(await RowsAsync(new(RecordNumber: personNumber)), r => r.AggregateId == person);
        // A row written before a name's rows were stamped is still not found by a number.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.Id == aliasRow)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.RestrictedRecordId, (Guid?)null)));
        Assert.DoesNotContain(await RowsAsync(new(RecordNumber: personNumber)), r => r.Id == aliasRow);
        // Another record of the type is still found, and what the page does show of the row still finds it.
        Assert.Contains(await RowsAsync(new(RecordType: RestrictableRecordTypes.Arrest)), r => r.AggregateId == other.Id);
        Assert.Contains(await RowsAsync(new(UserId: Custodian)), r => stamped.Contains(r.Id));
    }

    /// <summary>
    /// Beside roadmap 1.27: while a victim's pseudonym is in force, a reader who does not hold <c>records.pseudonym</c> is shown every name's
    /// rows alike. A filter or an order that left out the row of a detail learned from a sealed record would say which name has one.
    /// </summary>
    [Fact]
    public async Task No_filter_of_the_audit_log_tells_which_name_a_sealed_record_told_of()
    {
        AsAuthor();
        var incident = await CreateIncidentAsync();
        await OnReportAsync(incident, "HOLLAND", "VERA", "Victim");
        Guid victim;
        await using (var db = CreateDb())
            victim = await db.NameInvolvements.Where(i => i.OwnerId == incident).Select(i => i.Id).SingleAsync();
        await Send(new RecordVictimPseudonymCommand(victim, "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var people = new List<(Guid Id, long Number)>();
        foreach (var first in new[] { "OTTO", "IRIS" })
        {
            var person = await OnReportAsync(await CreateIncidentAsync(), "MARLOW", first, "Witness");
            var arrest = await ArrestOfAsync(person);
            await Send(new SaveNameAliasCommand(person, null, null, "QUILLFEATHER", first, null, InvolvementOwnerTypes.Arrest, arrest.Id));
            people.Add((person, await NumberOfNameAsync(person)));
            if (people.Count == 1)
                await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);
        }

        ActAs(Reader, AgencyA);
        ActWith(AllButTheCustodians.Except([Permissions.RecordsPseudonym]).ToHashSet());
        async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(AuditLogSearchRequest asked) =>
            (await Send(new GetJurisdictionAuditLogsQuery(asked with { PageSize = 200 }))).Items;
        async Task<(int OfSealed, int OfOpen)> CountedAsync(Func<int, AuditLogSearchRequest> asked)
        {
            var counts = new List<int>();
            for (var i = 0; i < people.Count; i++)
                counts.Add((await RowsAsync(asked(i))).Count(r => r.AggregateId == people[i].Id));
            return (counts[0], counts[1]);
        }
        var plain = await CountedAsync(_ => new());
        Assert.True(plain.OfSealed > 1);
        Assert.Equal(plain.OfSealed, plain.OfOpen);
        var action = (await RowsAsync(new())).First(r => r.AggregateId == people[0].Id).ActionType;
        foreach (var asked in new Func<int, AuditLogSearchRequest>[]
                 {
                     _ => new(RecordType: AuditSubjects.Name), i => new(RecordNumber: people[i].Number),
                     i => new(RecordNumber: people[i].Number, SubjectRecordType: AuditSubjects.Name),
                     _ => new(SortField: AuditLogSortFields.RecordType), _ => new(SortField: AuditLogSortFields.EventType),
                     _ => new(SortField: AuditLogSortFields.ActionType, SortDescending: false),
                 })
            Assert.Equal(plain, await CountedAsync(asked));
        var byAction = await CountedAsync(_ => new(ActionType: action));
        Assert.Equal(byAction.OfOpen, byAction.OfSealed);
        // The sealed arrest's own rows are still found by none of them.
        Assert.DoesNotContain(await RowsAsync(new(RecordType: RestrictableRecordTypes.Arrest)), r => r.RecordType == AuditLogQueryExecutor.SealedRecordType);
    }

    /// <summary>Opening one, and being refused one, are recorded as for any restricted record, by the permission that opens it.</summary>
    [Fact]
    public async Task Opening_a_sealed_record_and_being_refused_it_are_recorded()
    {
        AsAuthor();
        var arrest = await ArrestOfAsync(await CreateNameAsync("MARLOW", "ADA", YearsAgo(33)));
        await SealAsync(RestrictableRecordTypes.Arrest, arrest.Id);

        AsReader();
        Assert.Null(await Send(new GetArrestByIdQuery(arrest.Id)));
        AsCustodian();
        Assert.NotNull(await Send(new GetArrestByIdQuery(arrest.Id)));
        await DrainRefusalChecksAsync();

        await using var db = CreateDb();
        var events = await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync();
        var opened = Assert.Single(events, e => e.EventType == IRestrictedRecordAccessLog.Opened && e.UserId == Custodian);
        Assert.Contains(Permissions.RestrictedSealed, opened.Payload, StringComparison.Ordinal);
        var refused = Assert.Single(events, e => e.EventType == IRestrictedRecordAccessLog.Refused && e.UserId == Reader);
        Assert.Contains(nameof(RecordRestrictions.Sealed), refused.Message, StringComparison.Ordinal);
    }

    private sealed class Organizations : IUserOrganization
    {
        public Dictionary<Guid, Guid[]> Covering { get; } = [];

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
        {
            if (!Covering.TryGetValue(userId, out var units))
                return UserOrganization.Unassigned(agencyId, userId, on);
            var set = new HashSet<Guid>(units);
            return new UserOrganization(agencyId, userId, on, null, set, new HashSet<Guid>(), set, new HashSet<Guid>(), set, set);
        }

        public DateOnly TodayIn(Guid agencyId) => DateOnly.FromDateTime(DateTime.UtcNow);

        public FieldContactCutoffs FieldContactCutoffs(Guid agencyId) => Modules.Records.Domain.FieldContacts.FieldContactCutoffs.Never;

        public void Invalidate(Guid agencyId) { }
    }
}

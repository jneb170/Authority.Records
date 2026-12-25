using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// A field contact linked to an arrest or a citation and not to the incident that record is on (the owner's rulings of 23 and 24 December
/// 2026): the victim that incident protects by a pseudonym is hidden on it, with their vehicle, on every surface and in every save as on one
/// linked to the incident itself; and whoever is not shown them takes neither the contact off the record nor the record off the incident to
/// read the name.
/// </summary>
public sealed class FieldContactLinkedRecordPseudonymTests : FieldContactHarness
{
    private const string Plate = "ABC1234";
    private const string Arrest = InvolvementOwnerTypes.Arrest;
    private const string Citation = InvolvementOwnerTypes.Citation;

    private readonly CapturingAuditWriter _audit = new();
    private readonly SavesDuringAnUnlink _otherSaves = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
        services.ConfigureDbContext<SqliteTestAppDbContext>(o => o.AddInterceptors(_otherSaves));
    }

    private static readonly IReadOnlySet<string> Everything = Permissions.All.ToHashSet();

    private void AsHolder() => ActWith(Everything);
    private void AsReader(params string[] without) => ActWith(Everything.Except([Permissions.RecordsPseudonym, .. without]).ToHashSet());

    /// <param name="Type">What <paramref name="Record"/> is, an arrest or a citation.</param>
    private sealed record Case(Guid Contact, string Type, Guid Record, Guid Incident, Guid Victim, Guid Other, Guid Vehicle, Guid Pseudonym);

    /// <summary>
    /// The contact of <see cref="FieldContactHarness.VictimAsync"/> with the victim in the vehicle, linked to the other person's arrest, or to a
    /// citation, on the victim's incident and to nothing else.
    /// </summary>
    /// <param name="primary">The incident is the arrest's primary one, with no link of its own.</param>
    private async Task<Case> CaseAsync(string type, bool primary = false)
    {
        var (contact, incident, victim, other, pseudonym) = await VictimAsync();
        AsHolder();
        var entry = await AsItIsAsync(contact);
        await SaveAsync(contact, entry with { Persons = [entry.Persons[0] with { VehicleNumber = 1 }, entry.Persons[1]] });
        var record = await RecordOnAsync(type, incident, other, primary);
        await LinkAsync(contact, type, record);
        await UnlinkAsync(contact, InvolvementOwnerTypes.Incident, incident);
        return new(contact, type, record, incident, victim, other, (await StoredAsync(contact)).Vehicles.Single().VehicleId!.Value, pseudonym);
    }

    /// <summary>An arrest of <paramref name="name"/>, or a citation, on the incident.</summary>
    private async Task<Guid> RecordOnAsync(string type, Guid incident, Guid name, bool primary = false)
    {
        var record = type == Arrest ? await ArrestAsync(name) : await CitationAsync();
        await using var db = CreateDb();
        if (type == Citation)
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, incident, record, Officer));
        else if (primary)
            await db.Arrests.Where(a => a.Id == record).ExecuteUpdateAsync(a => a.SetProperty(x => x.PrimaryIncidentId, incident));
        else
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incident, record, Officer));
        await db.SaveChangesAsync();
        return record;
    }

    private Task TakeOffAsync(string type, Guid record, Guid incident) =>
        type == Arrest ? Send(new UnlinkArrestFromIncidentCommand(record, incident)) : Send(new UnlinkCitationFromIncidentCommand(record, incident));

    /// <summary>As <see cref="TakeOffAsync"/>, by saving the record's page.</summary>
    /// <param name="replacedBy">The arrest's new primary incident, in place of one with no link of its own.</param>
    private async Task TakeOffByPageAsync(string type, Guid record, Guid incident, Guid? replacedBy = null)
    {
        await using var db = CreateDb();
        Guid[] removed = replacedBy is null ? [incident] : [];
        if (type == Citation)
        {
            var citation = await db.Citations.AsNoTracking().SingleAsync(c => c.Id == record);
            await Send(new SaveCitationPageCommand(record, citation.DefendantNameId, citation.Description, citation.IssueDate, citation.CourtId,
                citation.CitationNum ?? string.Empty, IncidentIdsToRemove: removed, ExpectedVersion: citation.ContentVersion));
            return;
        }
        var arrest = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == record);
        await Send(new SaveArrestPageCommand(record, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum ?? string.Empty,
            PrimaryIncidentId: replacedBy, IncidentIdsToRemove: removed, ExpectedVersion: arrest.ContentVersion));
    }

    private static string HeldCode(string type) => type == Arrest ? ArrestPseudonyms.HeldCode : CitationPseudonyms.HeldCode;
    private static string ContactHeldMessage(string type) => type == Arrest ? ArrestPseudonyms.ContactHeldMessage : CitationPseudonyms.ContactHeldMessage;
    private static string UnseenHeldMessage(string type) => type == Arrest ? ArrestPseudonyms.UnseenHeldMessage : CitationPseudonyms.UnseenHeldMessage;

    private async Task<FieldContactDto> ViewAsync(Guid contact) =>
        await Send(new GetFieldContactByIdQuery(contact)) ?? throw new InvalidOperationException("The contact is not shown.");

    private async Task<bool> IsOnAsync(Guid record, Guid incident)
    {
        await using var db = CreateDb();
        return await db.IncidentArrestLinks.AnyAsync(l => l.ArrestId == record && l.IncidentId == incident)
            || await db.IncidentCitationLinks.AnyAsync(l => l.CitationId == record && l.IncidentId == incident);
    }

    private static void TellsOfNobody(Case held, params object?[] answers)
    {
        foreach (var said in answers.Select(a => JsonSerializer.Serialize(a, a?.GetType() ?? typeof(object))))
            foreach (var told in new[] { "Pseudovictim", "Alma", "5550144", Plate, held.Victim.ToString(), held.Vehicle.ToString() })
                Assert.DoesNotContain(told, said, StringComparison.OrdinalIgnoreCase);
    }

    private bool Recorded(string request, Guid pseudonym) =>
        _audit.Entries.Last(e => e.RequestName == request).Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym));

    // ---- What is shown ----

    [Theory]
    [InlineData(Arrest, false)]
    [InlineData(Arrest, true)]
    [InlineData(Citation, false)]
    public async Task The_victim_and_their_vehicle_are_hidden_on_every_surface(string type, bool primary)
    {
        var held = await CaseAsync(type, primary);

        AsReader();
        var view = await ViewAsync(held.Contact);
        Assert.Equal((null, "A.B.", true), (view.Persons[0].NameId, view.Persons[0].Pseudonym, view.Persons[0].NameWithheld));
        Assert.Equal(((Guid?)held.Other, false), (view.Persons[1].NameId, view.Persons[1].NameWithheld));
        Assert.Equal((true, null, null, "[A.B.] drives it"),
            (view.Vehicles[0].VehicleWithheld, view.Vehicles[0].VehicleId, view.Vehicles[0].PlateNumber, view.Vehicles[0].Description));
        Assert.Equal("Spoke with [A.B.] about it", view.Narrative);
        var row = Assert.Single((await Send(new GetFieldContactsPageQuery())).Items);
        var onRecord = Assert.Single(await Send(new GetFieldContactsOnRecordQuery(type, held.Record)));
        var atPlace = Assert.Single((await Send(new SearchFieldContactsQuery(LocationId: (await StoredAsync(held.Contact)).LocationId))).Items);
        Assert.All(new[] { row, onRecord, atPlace }, r => Assert.Equal(("A.B.", true), (r.Person!.Pseudonym, r.Person.NameWithheld)));
        TellsOfNobody(held, view, row, onRecord, atPlace);

        // Nothing leads to it from the victim or the vehicle.
        foreach (var query in new SearchFieldContactsQuery[]
                 {
                     new(NameId: held.Victim), new(Name: "Pseudovictim"), new(DateOfBirth: new DateOnly(1990, 5, 20)), new(PlatePattern: Plate), new(VehicleId: held.Vehicle),
                 })
            Assert.Empty((await Send(query)).Items);
        var onVictim = (await Send(new GetFieldContactsForNameQuery(held.Victim)))!;
        Assert.Equal((0, true), (onVictim.Contacts.TotalCount, onVictim.Withheld));
        Assert.Equal(0, (await Send(new GetFieldContactsForVehicleQuery(held.Vehicle)))!.TotalCount);
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(held.Victim)), l => l.RecordType == NameLinkRecordTypes.FieldContactPerson);
        Assert.Contains(await Send(new GetNameLinksQuery(held.Other)), l => l.RecordType == NameLinkRecordTypes.FieldContactPerson);

        // Whoever may see the name sees all of it, and the trail says so.
        AsHolder();
        view = await ViewAsync(held.Contact);
        Assert.Equal(((Guid?)held.Victim, "A.B.", false), (view.Persons[0].NameId, view.Persons[0].Pseudonym, view.Persons[0].NameWithheld));
        Assert.Equal((false, (Guid?)held.Vehicle, Plate), (view.Vehicles[0].VehicleWithheld, view.Vehicles[0].VehicleId, view.Vehicles[0].PlateNumber));
        Assert.True(Recorded(nameof(GetFieldContactByIdQuery), held.Pseudonym));
        Assert.Equal(held.Contact, Assert.Single((await Send(new SearchFieldContactsQuery(NameId: held.Victim))).Items).Id);
        Assert.True(Recorded(nameof(SearchFieldContactsQuery), held.Pseudonym));
        Assert.Equal(1, (await Send(new GetFieldContactsForVehicleQuery(held.Vehicle)))!.TotalCount);
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_record_on_no_protected_incident_hides_nobody(string type)
    {
        var held = await CaseAsync(type);
        var (contact, elsewhere) = (await CreateAsync(Named(held.Victim)), await RecordOnAsync(type, await CreateIncidentAsync(), held.Other));
        await LinkAsync(contact.Id, type, elsewhere);

        AsReader();
        var view = await ViewAsync(contact.Id);
        Assert.Equal(((Guid?)held.Victim, false, false), (view.Persons[0].NameId, view.Persons[0].NameWithheld, Assert.Single(view.Links).HeldByPseudonym));
        await UnlinkAsync(contact.Id, type, elsewhere);
        Assert.Empty((await ViewAsync(contact.Id)).Links);
    }

    /// <summary>What everyone else on the contact is called is kept apart from the victim's name, and what its copy calls the victim is replaced on all the incident shows.</summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task The_contacts_own_people_count_in_what_the_pseudonym_replaces(string type)
    {
        var held = await CaseAsync(type);
        var relative = await CreateNameAsync("Pseudovictim", "John", dob: new DateTime(1985, 3, 3));
        var contact = await CreateAsync((await EntryAsync(FieldContactKind.Consensual, null, Named(held.Victim), Named(relative, FieldContactPersonRole.Companion))) with
        {
            Narrative = "John Pseudovictim said he pushed Alma Pseudovictim. Ms. Pseudovictim left.",
        });
        await LinkAsync(contact.Id, type, held.Record);

        AsReader();
        Assert.Equal("John Pseudovictim said he pushed [A.B.]. Ms. [Withheld] left.", (await ViewAsync(contact.Id)).Narrative);

        // A name only that contact's copy has for them, in a text of another contact, on the incident itself.
        await SetCopyAsync(held.Contact, 0, nameof(FieldContactPerson.Snapshot.FirstName), "Almira");
        AsHolder();
        var onIncident = await CreateAsync((await EntryAsync(FieldContactKind.Consensual, null, Named(held.Other))) with { Narrative = "Almira Pseudovictim called." });
        await LinkAsync(onIncident.Id, InvolvementOwnerTypes.Incident, held.Incident);
        AsReader();
        Assert.Equal("[A.B.] called.", (await ViewAsync(onIncident.Id)).Narrative);
    }

    /// <summary>Changes what the contact's copy says of the person at <paramref name="index"/>, as if it had been taken so.</summary>
    private async Task SetCopyAsync(Guid contact, int index, string field, string value)
    {
        await using var db = CreateDb();
        var line = (await db.FieldContacts.SingleAsync(c => c.Id == contact)).Persons.OrderBy(p => p.Sequence).ElementAt(index);
        db.Entry(line).Reference(p => p.Snapshot).TargetEntry!.Property(field).CurrentValue = value;
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_file_names_the_victim_by_the_pseudonym_whoever_exports(string type)
    {
        await CaseAsync(type);
        foreach (var act in new Action[] { () => AsReader(), AsHolder })
        {
            act();
            var file = System.Text.Encoding.UTF8.GetString((await Send(new ExportFieldContactListCommand(new GetFieldContactsPageQuery()))).Content);
            Assert.Contains(",A.B. (pseudonym),", file);
            Assert.DoesNotContain("Pseudovictim", file, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task The_audit_viewer_withholds_the_contacts_rows(string type)
    {
        var held = await CaseAsync(type);
        async Task<List<AuditLogEntryDto>> RowsAsync() => (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            FromUtc: DateTime.UtcNow.AddDays(-2), ToUtc: DateTime.UtcNow.AddDays(2), PageSize: 200)))).Items.Where(r => r.AggregateId == held.Contact).ToList();

        var rows = await RowsAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.False(r.VictimPseudonymWithheld));
        AsReader();
        Assert.Equal(rows.Select(r => r.Id).Order(), (await RowsAsync()).Select(r => r.Id).Order());
        Assert.All(await RowsAsync(), r => Assert.Equal((true, string.Empty), (r.VictimPseudonymWithheld, r.Payload)));
    }

    /// <summary>The viewer of every jurisdiction reads them from another tenant, whose filters would find neither the contact nor what it is linked to.</summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task So_does_the_viewer_of_every_jurisdiction(string type)
    {
        var held = await CaseAsync(type);
        using var scope = Provider.CreateScope();
        await using var db = new SqliteTestAppDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<SqliteTestAppDbContext>>(),
            new TestTenantProvider(Guid.NewGuid()), new TestDomainEventDispatcher());

        var rows = (await new GetSuperAuditLogsHandler(db, scope.ServiceProvider.GetRequiredService<IUserLookupService>()).Handle(
            new GetSuperAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)), CancellationToken.None)).Items.Where(r => r.AggregateId == held.Contact).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal((true, string.Empty), (r.VictimPseudonymWithheld, r.Payload)));
    }

    // ---- What a save and a change of the links may do ----

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_guess_at_the_hidden_person_or_vehicle_is_never_confirmed(string type)
    {
        var held = await CaseAsync(type);
        var stranger = await CreateNameAsync("Wrong", "Guess", dob: new DateTime(1970, 1, 1));
        AsReader();
        var line = (await ViewAsync(held.Contact)).Persons[0].LineId;
        var entry = await AsItIsAsync(held.Contact);
        var answers = new List<string>();
        foreach (var guess in new[] { held.Victim, stranger })
        {
            var sent = entry with { Persons = [entry.Persons[0] with { NameId = guess }, entry.Persons[1]] };
            answers.Add(Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(held.Contact, sent))).Errors).ErrorMessage);
        }
        Assert.Equal([FieldContactPseudonyms.PeopleWithheldMessage], answers.Distinct());
        var plate = entry with { Persons = [entry.Persons[0] with { NameId = null }, entry.Persons[1]] };
        Assert.Equal(FieldContactPseudonyms.VehiclesWithheldMessage,
            Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(held.Contact, plate))).Errors).ErrorMessage);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.FieldContactPerson, line, held.Victim, stranger, "Wrong person linked")));
        Assert.Equal((Guid?)held.Victim, (await PersonsAsync(held.Contact))[0].NameId);
    }

    /// <param name="another">What the second record on the incident is.</param>
    [Theory]
    [InlineData(Arrest, Arrest)]
    [InlineData(Arrest, Citation)]
    [InlineData(Citation, Arrest)]
    [InlineData(Citation, Citation)]
    public async Task The_link_to_the_record_is_held_while_nothing_else_hides_the_victim(string type, string another)
    {
        var held = await CaseAsync(type);
        AsReader();
        Assert.True(Assert.Single((await ViewAsync(held.Contact)).Links).HeldByPseudonym);
        var refused = await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(held.Contact, type, held.Record));
        Assert.Equal(FieldContactPseudonyms.RecordTieHeldMessage, refused.Message);

        // With another record on the incident either may go, and the one left is held.
        var second = await RecordOnAsync(another, held.Incident, held.Other);
        await LinkAsync(held.Contact, another, second);
        Assert.All((await ViewAsync(held.Contact)).Links, l => Assert.False(l.HeldByPseudonym));
        await UnlinkAsync(held.Contact, type, held.Record);
        await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(held.Contact, another, second));

        // With the incident itself the record may go, and never the incident.
        await LinkAsync(held.Contact, InvolvementOwnerTypes.Incident, held.Incident);
        Assert.Equal([(second, false), (held.Incident, true)], (await ViewAsync(held.Contact)).Links.Select(l => (l.RecordId, l.HeldByPseudonym)));
        await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(held.Contact, InvolvementOwnerTypes.Incident, held.Incident));
        await UnlinkAsync(held.Contact, another, second);
        Assert.True((await ViewAsync(held.Contact)).Persons[0].NameWithheld);

        AsHolder();
        await UnlinkAsync(held.Contact, InvolvementOwnerTypes.Incident, held.Incident);
        Assert.Empty((await ViewAsync(held.Contact)).Links);
    }

    /// <summary>Whoever cannot open the incident is told of no pseudonym there (1.27, D26): neither by the contact nor by the refusal.</summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task Whoever_cannot_open_the_incident_is_told_only_that_a_name_is_withheld(string type)
    {
        var held = await CaseAsync(type);
        AsReader(Permissions.IncidentRead);
        var view = await ViewAsync(held.Contact);
        Assert.Equal((null, true, "Name withheld"), (view.Persons[0].Pseudonym, view.Persons[0].NameWithheld, view.Persons[0].Snapshot!.LastOrBusinessName));
        var refused = await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(held.Contact, type, held.Record));
        Assert.DoesNotContain("A.B.", JsonSerializer.Serialize(view));

        // Nor by what refuses a save: another record for someone, another plate, a text of theirs changed, their line left out, somebody moved.
        var shown = SentBack(view);
        var messages = new List<string> { refused.Message };
        foreach (var (field, sent) in new[]
                 {
                     ("Persons[1].NameId", shown with { Persons = [shown.Persons[0], shown.Persons[1] with { NameId = held.Vehicle }] }),
                     ("Vehicles[0].PlateNumber", shown with { Vehicles = [shown.Vehicles[0] with { PlateNumber = "QRS4567" }] }),
                     ("Narrative", shown with { Narrative = "Something else" }),
                     ("Persons", shown with { Persons = [shown.Persons[1]] }),
                 })
        {
            var error = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(held.Contact, sent))).Errors);
            Assert.Equal($"Details.{field}", error.PropertyName);
            messages.Add(error.ErrorMessage);
        }
        messages.Add((await RefusedAsync(FieldContactPseudonyms.HeldCode, () => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.FieldContactPerson, view.Persons[1].LineId, held.Other, held.Victim, "Wrong person linked")))).Message);
        Assert.Equal(5, messages.Distinct().Count()); // a move is refused in the words that refuse another record for someone
        foreach (var told in new[] { "pseudonym", "victim", "incident", "report", "A.B." })
            Assert.All(messages, said => Assert.DoesNotContain(told, said, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The tie says nothing of the incident by itself: a contact that keeps nothing from the reader is not held, whether or not they can open it.</summary>
    [Theory]
    [InlineData(Arrest, false)]
    [InlineData(Arrest, true)]
    [InlineData(Citation, false)]
    [InlineData(Citation, true)]
    public async Task A_contact_that_keeps_nothing_from_the_reader_is_not_held(string type, bool opensTheIncident)
    {
        var held = await CaseAsync(type);
        var contact = await CreateAsync(Named(held.Other));
        AsReader(opensTheIncident ? [] : [Permissions.IncidentRead]);
        await LinkAsync(contact.Id, type, held.Record);
        var view = await ViewAsync(contact.Id);
        Assert.False(Assert.Single(view.Links).HeldByPseudonym);
        Assert.DoesNotContain("A.B.", JsonSerializer.Serialize(view));
        await UnlinkAsync(contact.Id, type, held.Record);
        Assert.Empty((await ViewAsync(contact.Id)).Links);
    }

    /// <summary>A citation issued to the victim names them on its own screens (the owner's ruling of 6 December 2026), and never on the contact.</summary>
    [Fact]
    public async Task A_citation_issued_to_the_victim_keeps_the_true_name_and_the_contact_does_not()
    {
        var held = await CaseAsync(Citation);
        var issued = (await Send(new GetCitationByIdQuery(held.Record)))!;
        await Send(new SaveCitationPageCommand(held.Record, held.Victim, issued.Description, issued.IssueDate, null, issued.CitationNum, ExpectedVersion: issued.Version));

        AsReader();
        Assert.Equal(held.Victim, (await Send(new GetCitationByIdQuery(held.Record)))!.DefendantNameId);
        Assert.True((await ViewAsync(held.Contact)).Persons[0].NameWithheld);
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_deleted_record_still_hides_the_victim(string type)
    {
        var held = await CaseAsync(type);
        await (type == Arrest ? Send(new SoftDeleteArrestCommand(held.Record)) : Send(new SoftDeleteCitationCommand(held.Record)));

        AsReader();
        Assert.True((await ViewAsync(held.Contact)).Persons[0].NameWithheld);
        await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(held.Contact, type, held.Record));
    }

    // ---- The arrest or citation taken off the incident ----

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task Whoever_is_not_shown_the_victim_does_not_take_the_record_off_the_incident(string type)
    {
        var held = await CaseAsync(type);
        async Task RefusedWithAsync(string message)
        {
            var refused = await RefusedAsync(HeldCode(type), () => TakeOffAsync(type, held.Record, held.Incident));
            Assert.Equal(message, refused.Message);
            Assert.True(await IsOnAsync(held.Record, held.Incident));
        }

        AsReader();
        await RefusedWithAsync(ContactHeldMessage(type));
        // That there is a contact is not told to someone who cannot see it.
        AsReader(Permissions.FieldContactRead);
        await RefusedWithAsync(UnseenHeldMessage(type));
        AsReader();
        await Send(new SoftDeleteFieldContactCommand(held.Contact, "Entered twice"));
        await RefusedWithAsync(UnseenHeldMessage(type)); // it may be restored

        AsHolder();
        await Send(new RestoreFieldContactCommand(held.Contact));
        AsReader();
        var form = await ViewAsync(held.Contact);
        AsHolder();
        await TakeOffAsync(type, held.Record, held.Incident);
        Assert.False(await IsOnAsync(held.Record, held.Incident));
        AsReader();
        Assert.Equal((Guid?)held.Victim, (await ViewAsync(held.Contact)).Persons[0].NameId);
        // The form that showed the pseudonym is stale, or its texts would be saved over the record's.
        var sent = (await AsItIsAsync(held.Contact)) with { Narrative = form.Narrative };
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => WithLockAsync(held.Contact,
            () => Send(new UpdateFieldContactCommand(held.Contact, sent, null, form.Version))));
    }

    [Theory]
    [InlineData(Arrest, "person")]
    [InlineData(Arrest, "vehicle")]
    [InlineData(Arrest, "text")]
    [InlineData(Arrest, "phone")]
    [InlineData(Arrest, "address")]
    [InlineData(Arrest, null)]
    [InlineData(Citation, "person")]
    [InlineData(Citation, null)]
    public async Task Any_one_thing_of_the_victims_on_the_contact_keeps_the_record_there_and_nothing_does_not(string type, string? what)
    {
        var held = await CaseAsync(type);
        var housemate = await CreateNameAsync("Quarles", "Drew", dob: new DateTime(1979, 9, 9), phone: what == "phone" ? "9725550144" : null);
        var entry = await EntryAsync(FieldContactKind.Consensual, null, what switch
        {
            "person" => Named(held.Victim),
            "phone" or "address" => Named(housemate),
            _ => Named(held.Other),
        });
        var contact = await CreateAsync(entry with
        {
            Narrative = what == "text" ? "Asked after Alma Pseudovictim" : "Nothing to report",
            Vehicles = what == "vehicle" ? [new() { VehicleId = held.Vehicle }] : [],
        });
        if (what == "address")
            // Not the victim's address: one whose words name them, which is shown in part.
            await SetCopyAsync(contact.Id, 0, nameof(FieldContactPerson.Snapshot.Address), "c/o Alma Pseudovictim, 900 Elm St");
        var record = await RecordOnAsync(type, held.Incident, held.Other);
        await LinkAsync(contact.Id, type, record);

        AsReader();
        if (what is not null)
            await RefusedAsync(HeldCode(type), () => TakeOffAsync(type, record, held.Incident));
        else
            await TakeOffAsync(type, record, held.Incident);
        Assert.Equal(what is not null, await IsOnAsync(record, held.Incident));
    }

    /// <summary>The officer's lock on the contact, taken over by the supervisor for <paramref name="reason"/> and released. The officer acts after.</summary>
    private async Task TakenOverAsync(Guid contact, string reason)
    {
        AsHolder();
        await Send(new AcquireFieldContactLockCommand(contact));
        ActAs(Supervisor, AgencyA);
        ActInRole(RoleNames.Supervisor, Everything);
        await Send(new TakeOverFieldContactLockCommand(contact, reason));
        await Send(new ReleaseFieldContactLockCommand(contact));
        As(Officer);
    }

    /// <summary>
    /// Why the contact's lock was taken over is told to whoever lost it, and kept in the audit log, under the incident's pseudonyms (roadmap
    /// 1.27). With nothing else on the contact that names the victim, that alone keeps the contact on the record and the record on the
    /// incident; a reason that names nobody, on another contact linked to the same record, keeps neither.
    /// </summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task So_does_the_reason_the_contacts_lock_was_taken_over_for(string type)
    {
        var held = await CaseAsync(type);
        var record = await RecordOnAsync(type, held.Incident, held.Other);
        var (contact, another) = ((await CreateAsync(Named(held.Other))).Id, (await CreateAsync(Named(held.Other))).Id);
        foreach (var id in new[] { contact, another })
            await LinkAsync(id, type, record);
        await TakenOverAsync(contact, "Alma Pseudovictim is waiting on it.");
        await TakenOverAsync(another, "Finishing it before the shift ends.");
        async Task<string> ToldAsync() => (await Send(new GetLockTakeoverNoticeQuery(contact)))!.Reason;

        AsReader();
        Assert.Equal("[A.B.] is waiting on it.", await ToldAsync());
        Assert.Equal((true, false),
            (Assert.Single((await ViewAsync(contact)).Links).HeldByPseudonym, Assert.Single((await ViewAsync(another)).Links).HeldByPseudonym));
        await UnlinkAsync(another, type, record);
        Assert.Equal(ContactHeldMessage(type), (await RefusedAsync(HeldCode(type), () => TakeOffAsync(type, record, held.Incident))).Message);
        Assert.Equal(ContactHeldMessage(type), (await RefusedAsync(HeldCode(type), () => TakeOffByPageAsync(type, record, held.Incident))).Message);
        Assert.True(await IsOnAsync(record, held.Incident));

        // Off the incident, which one who may see the name decides, the officer is told all of it.
        AsHolder();
        await TakeOffAsync(type, record, held.Incident);
        AsReader();
        Assert.Equal("Alma Pseudovictim is waiting on it.", await ToldAsync());
    }

    /// <summary>
    /// The contact's own link to the record is held by it as well, in words that tell one who cannot open the incident of no victim. A contact linked
    /// to the incident as well goes on hiding it, so the link is free.
    /// </summary>
    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task The_link_to_the_record_is_held_by_the_reason_of_a_lock_takeover_too(string type)
    {
        var held = await CaseAsync(type);
        var contact = (await CreateAsync(Named(held.Other))).Id;
        await LinkAsync(contact, type, held.Record);
        await TakenOverAsync(contact, "Alma Pseudovictim is waiting on it.");

        AsReader(Permissions.IncidentRead);
        var refused = await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(contact, type, held.Record));
        Assert.Equal(FieldContactPseudonyms.RecordTieHeldMessage, refused.Message);

        AsReader();
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, held.Incident);
        await UnlinkAsync(contact, type, held.Record);
        Assert.Equal(held.Incident, Assert.Single((await ViewAsync(contact)).Links).RecordId);
    }

    /// <summary>
    /// Why a contact was put on hold, or let go, is shown on its page and in the retention queue under the incident's pseudonyms (roadmap 1.17,
    /// D19), so with nothing else on it that names the victim, that alone holds the link and keeps the record on the incident.
    /// </summary>
    [Theory]
    [InlineData(Arrest, false)]
    [InlineData(Arrest, true)]
    [InlineData(Citation, false)]
    [InlineData(Citation, true)]
    public async Task So_does_the_reason_of_a_hold_or_of_its_release(string type, bool released)
    {
        const string Naming = "Alma Pseudovictim asked for it.";
        var held = await CaseAsync(type);
        var record = await RecordOnAsync(type, held.Incident, held.Other);
        var contact = (await CreateAsync(Named(held.Other))).Id;
        await LinkAsync(contact, type, record);
        var hold = (await Send(new PlaceFieldContactHoldCommand(contact, released ? "Asked for." : Naming, new DateOnly(2027, 1, 15)))).HoldId;
        if (released)
            await Send(new ReleaseFieldContactHoldCommand(contact, hold, Naming));
        async Task<string?> ShownAsync()
        {
            var shown = Assert.Single((await ViewAsync(contact)).Retention!.Holds);
            return released ? shown.ReleaseReason : shown.Reason;
        }

        AsReader();
        Assert.Equal("[A.B.] asked for it.", await ShownAsync());
        Assert.True(Assert.Single((await ViewAsync(contact)).Links).HeldByPseudonym);
        await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(contact, type, record));
        Assert.Equal(ContactHeldMessage(type), (await RefusedAsync(HeldCode(type), () => TakeOffAsync(type, record, held.Incident))).Message);
        Assert.True(await IsOnAsync(record, held.Incident));

        // Off the incident, which one who may see the name decides, the reason is shown as it was typed.
        AsHolder();
        await TakeOffAsync(type, record, held.Incident);
        AsReader();
        Assert.Equal(Naming, await ShownAsync());
    }

    /// <summary>The record's page takes it off an incident too: by the link, and an arrest's by another primary incident in place of one with no link.</summary>
    [Theory]
    [InlineData(Arrest, false)]
    [InlineData(Arrest, true)]
    [InlineData(Citation, false)]
    public async Task Nor_by_saving_the_records_page(string type, bool primary)
    {
        var held = await CaseAsync(type, primary);
        Guid? another = primary ? await CreateIncidentAsync() : null;
        Task SavePageAsync() => TakeOffByPageAsync(type, held.Record, held.Incident, another);

        AsReader();
        Assert.Equal(ContactHeldMessage(type), (await RefusedAsync(HeldCode(type), SavePageAsync)).Message);
        Assert.True((await ViewAsync(held.Contact)).Persons[0].NameWithheld);
        AsHolder();
        await SavePageAsync();
        AsReader();
        Assert.Equal((Guid?)held.Victim, (await ViewAsync(held.Contact)).Persons[0].NameId);
    }

    /// <summary>
    /// A refusal would tell one who cannot see that primary incident that there is one and that it protects a victim. The arrest stays on it by
    /// a link instead (roadmap 1.27), so the contact goes on hiding them.
    /// </summary>
    [Fact]
    public async Task A_hidden_primary_incident_put_aside_goes_on_hiding_the_victim()
    {
        var held = await CaseAsync(Arrest, primary: true);
        // Only a draft can be deleted.
        await using (var draft = CreateDb())
            await draft.Incidents.Where(i => i.Id == held.Incident).ExecuteUpdateAsync(i => i.SetProperty(x => x.Status, RecordStatus.Draft));
        await Send(new SoftDeleteIncidentCommand(held.Incident));
        var another = await CreateIncidentAsync();

        AsReader(Permissions.IncidentDelete);
        await TakeOffByPageAsync(Arrest, held.Record, held.Incident, another);
        Assert.True(await IsOnAsync(held.Record, held.Incident));
        var shown = await ViewAsync(held.Contact);
        Assert.True(shown.Persons[0].NameWithheld);
        TellsOfNobody(held, shown);
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_contact_that_something_else_ties_to_the_incident_does_not_keep_the_record_there(string type)
    {
        var held = await CaseAsync(type);
        await LinkAsync(held.Contact, InvolvementOwnerTypes.Incident, held.Incident);
        var version = (await StoredAsync(held.Contact)).ContentVersion;

        AsReader();
        await TakeOffAsync(type, held.Record, held.Incident);
        Assert.False(await IsOnAsync(held.Record, held.Incident));
        Assert.True((await ViewAsync(held.Contact)).Persons[0].NameWithheld);
        Assert.Equal(version, (await StoredAsync(held.Contact)).ContentVersion); // what it shows has not changed
    }

    /// <summary>
    /// No one of them is refused: the contact is not linked to the second record when its unlink asks, or has another tie then, and by the time
    /// it saves the other tie is gone. Between them they would show the name.
    /// </summary>
    /// <param name="linkedMeanwhile">The contact is linked to the second record at that moment too, and not before.</param>
    /// <param name="byPage">The second record is taken off the incident by saving its page.</param>
    [Theory]
    [InlineData(Arrest, Arrest, true, false)]
    [InlineData(Arrest, Arrest, false, false)]
    [InlineData(Arrest, Citation, true, false)]
    [InlineData(Arrest, Citation, false, false)]
    [InlineData(Citation, Arrest, false, false)]
    [InlineData(Citation, Citation, true, true)]
    [InlineData(Citation, Citation, false, true)]
    public async Task The_last_of_two_ties_is_not_lost_to_two_requests_at_once(string type, string another, bool linkedMeanwhile, bool byPage)
    {
        var held = await CaseAsync(type);
        var second = await RecordOnAsync(another, held.Incident, held.Other);

        AsReader();
        if (!linkedMeanwhile)
            await LinkAsync(held.Contact, another, second);
        _otherSaves.Next = async () =>
        {
            if (linkedMeanwhile)
                await LinkAsync(held.Contact, another, second);
            await UnlinkAsync(held.Contact, type, held.Record);
        };
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => byPage
            ? TakeOffByPageAsync(another, second, held.Incident) : TakeOffAsync(another, second, held.Incident));
        Assert.Null(_otherSaves.Next);
        Assert.True(await IsOnAsync(second, held.Incident));
        var view = await ViewAsync(held.Contact);
        Assert.Equal((second, true), (Assert.Single(view.Links).RecordId, view.Persons[0].NameWithheld));
    }

    [Theory]
    [InlineData(Arrest)]
    [InlineData(Citation)]
    public async Task A_form_opened_before_the_pseudonym_was_withdrawn_is_stale(string type)
    {
        var held = await CaseAsync(type);
        AsReader();
        var form = await ViewAsync(held.Contact);
        AsHolder();
        await Send(new WithdrawVictimPseudonymCommand(held.Pseudonym, null, "The victim withdrew the request."));
        AsReader();
        var sent = (await AsItIsAsync(held.Contact)) with { Narrative = form.Narrative };
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => WithLockAsync(held.Contact,
            () => Send(new UpdateFieldContactCommand(held.Contact, sent, null, form.Version))));
        Assert.Equal("Spoke with Alma Pseudovictim about it", (await ViewAsync(held.Contact)).Narrative);
    }
}

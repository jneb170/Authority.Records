using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Reading field contacts through the real pipeline on SQLite (roadmap 1.17, PR 4b): one contact with everyone on it, the list and
/// its filters, a reviewer's queue, the contacts on a report, a name's links and the merge preview; who is shown a contact at
/// all, by which of those; that no row says there was anyone else (D9); what is said to be there and hidden; and a pseudonym
/// victim of a linked incident, by the pseudonym everywhere. What writes them is <see cref="FieldContactFlowTests"/>'s.
/// </summary>
public sealed class FieldContactReadTests : FieldContactHarness
{
    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    /// <summary>What the request's last row in the audit trail names.</summary>
    private IReadOnlyList<AuditSubject> LastRowNames(string requestName) => _audit.Entries.Last(e => e.RequestName == requestName).Subjects;

    private static HashSet<string> Without(string role, params string[] permissions) => [.. RolePermissions.For(role).Except(permissions)];
    private static HashSet<string> With(string role, params string[] permissions) => [.. RolePermissions.For(role), .. permissions];
    private static HashSet<string> OfficerWithout(params string[] permissions) => Without(RoleNames.Officer, permissions);

    private async Task<FieldContactDto> ViewAsync(Guid id) =>
        await Send(new GetFieldContactByIdQuery(id)) ?? throw new InvalidOperationException("The contact is not shown.");

    private async Task<List<Guid>> ListedAsync(GetFieldContactsPageQuery? query = null) =>
        (await Send(query ?? new GetFieldContactsPageQuery())).Items.Select(i => i.Id).ToList();

    private async Task<List<Guid>> QueueAsync() => (await Send(new GetFieldContactReviewQueueQuery())).Items.Select(i => i.Id).ToList();

    private async Task<List<Guid>> OnRecordAsync(string type, Guid recordId) =>
        (await Send(new GetFieldContactsOnRecordQuery(type, recordId))).Select(i => i.Id).ToList();

    /// <summary>The name's links that are field contacts, as someone who merges names and otherwise holds what is held now is told of them.</summary>
    private async Task<List<NameLinkDto>> ContactLinksAsync(Guid nameId)
    {
        var held = Acting.Permissions!;
        ActWith(new HashSet<string>(held) { Permissions.NameMerge });
        try
        {
            return (await Send(new GetNameLinksQuery(nameId))).Where(l => l.RecordType == NameLinkRecordTypes.FieldContactPerson).ToList();
        }
        finally
        {
            ActWith(held);
        }
    }

    /// <summary>A stop with a named driver, a passenger nobody identified, a vehicle of the index and a frisk.</summary>
    private async Task<(Guid Id, Guid Driver, Guid Vehicle, FieldContactEntry Entry)> StopAsync()
    {
        As(Officer);
        var driver = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1990, 5, 20), phone: "9725550144");
        var vehicle = await VehicleAsync();
        var entry = await EntryAsync(FieldContactKind.MotorVehicleStop, "Ran the stop sign", Named(driver, FieldContactPersonRole.Driver) with { VehicleNumber = 1 },
            Described(role: FieldContactPersonRole.Passenger) with { VehicleNumber = 1 }) with
        {
            Vehicles = [new() { VehicleId = vehicle, Description = "Dent in the left door" }],
            Actions = [new(await ActionAsync(FieldContactActions.Frisk), "Bulge in his waistband")],
            LocationDetail = "North curb", Narrative = "Released with a warning", Officers = [Assisting(Colleague)],
            EndedAt = ContactedAt.AddMinutes(12),
        };
        return ((await CreateAsync(entry)).Id, driver, vehicle, entry);
    }

    /// <summary>What a form that loaded <paramref name="view"/> sends back: every line, and nothing the view did not show.</summary>
    private static FieldContactEntry SentBack(FieldContactDto view) => new()
    {
        Kind = view.Kind, ReasonId = view.ReasonId, ContactedAt = view.ContactedAt, EndedAt = view.EndedAt, LocationId = view.LocationId,
        LocationDetail = view.LocationDetail, LegalBasis = view.LegalBasis, Narrative = view.Narrative,
        Persons = view.Persons.Select(p => new FieldContactPersonEntry
        {
            LineId = p.LineId, Role = p.Role, NameId = p.NameId, EstimatedAgeLow = p.EstimatedAgeLow, EstimatedAgeHigh = p.EstimatedAgeHigh,
            DescriptionAtTime = p.DescriptionAtTime, VehicleNumber = p.VehicleNumber,
        }).ToList(),
        Vehicles = view.Vehicles.Select(v => new FieldContactVehicleEntry
        {
            LineId = v.LineId, VehicleId = v.VehicleId, PlateNumber = v.PlateNumber, PlateStateCode = v.PlateStateCode, Description = v.Description,
        }).ToList(),
        Actions = view.Actions.Select(a => new FieldContactActionInput(a.ActionId, a.Basis)).ToList(),
    };

    // ---- One contact ----

    [Fact]
    public async Task A_contact_is_read_whole_by_its_id_and_by_its_number()
    {
        var (id, driver, vehicle, entry) = await StopAsync();
        var view = await ViewAsync(id);

        Assert.Equal((FieldContactKind.MotorVehicleStop, FieldContactStatus.Draft, false, false), (view.Kind, view.Status, view.IsReviewed, view.AwaitsReview));
        Assert.Equal((ContactedAt, ContactedAt.AddMinutes(12), "America/Chicago"), (view.ContactedAt, view.EndedAt!.Value, view.TimeZoneId));
        Assert.Equal(TimeSpan.FromHours(-5), view.ContactedAt.Offset);
        Assert.Equal((entry.LocationId, false, "North curb"), (view.LocationId, view.LocationHidden, view.LocationDetail));
        Assert.Contains("Main St", view.Place);
        Assert.Equal((entry.ReasonId, (await OptionsAsync()).Reasons[0].Label), (view.ReasonId, view.Reason));
        Assert.Equal(("Ran the stop sign", "Released with a warning", false), (view.LegalBasis, view.Narrative, view.TextWithheld));

        Assert.Equal([FieldContactPersonRole.Driver, FieldContactPersonRole.Passenger], view.Persons.Select(p => p.Role));
        var (first, second) = (view.Persons[0], view.Persons[1]);
        Assert.Equal(((Guid?)driver, false, (int?)36, (int?)1), (first.NameId, first.NameHidden, first.Age, first.VehicleNumber));
        Assert.Equal(("Sample, Jordan", new DateTime(1990, 5, 20)), (first.Snapshot!.DisplayName, first.Snapshot.DateOfBirth!.Value));
        Assert.Equal((null, false, null, (int?)30, (int?)40, "Tall, green jacket"),
            (second.NameId, second.NameHidden, second.Snapshot, second.EstimatedAgeLow, second.EstimatedAgeHigh, second.DescriptionAtTime));
        Assert.Equal((await PersonsAsync(id)).Select(p => p.Id), view.Persons.Select(p => p.LineId));

        var car = Assert.Single(view.Vehicles);
        Assert.Equal(((Guid?)vehicle, false, "ABC1234", "TX", "Dent in the left door"), (car.VehicleId, car.VehicleHidden, car.PlateNumber, car.PlateStateCode, car.Description));
        Assert.Equal(("1HGCM82633A004352", (int?)2003, "Accord"), (car.Snapshot!.Vin, car.Snapshot.ModelYear, car.Snapshot.Model));
        var frisk = Assert.Single(view.Actions);
        Assert.Equal((FieldContactActions.Frisk, "Bulge in his waistband", false), (frisk.Value, frisk.Basis, frisk.BasisWithheld));
        Assert.Equal([(OfficerOfRecordRoles.Reporting, "Oscar Officer"), (OfficerOfRecordRoles.Assisting, "Olga Officer")], view.Officers.Select(o => (o.Role, o.Name)));
        Assert.Equal("Oscar Officer", view.CreatedBy);

        Assert.Equal(id, (await Send(new GetFieldContactByRecordNumberQuery(view.RecordNumber)))!.Id);
        Assert.Null(await Send(new GetFieldContactByRecordNumberQuery(view.RecordNumber + 1)));
        Assert.Null(await Send(new GetFieldContactByIdQuery(Guid.NewGuid())));
        // A log line of the answer says nothing of who or what is on it.
        Assert.DoesNotContain("Sample", view.ToString() + first + car);
    }

    [Fact]
    public async Task What_the_reader_may_not_look_up_is_said_to_be_there_and_a_form_that_sends_it_back_keeps_it()
    {
        var (id, driver, vehicle, entry) = await StopAsync();
        var before = await StoredAsync(id);

        ActWith(OfficerWithout(Permissions.NameRead, Permissions.VehicleRead, Permissions.LocationRead));
        var view = await ViewAsync(id);
        Assert.Equal((null, true), (view.LocationId, view.LocationHidden));
        Assert.Null(view.Place);
        Assert.Equal((null, true), (view.Persons[0].NameId, view.Persons[0].NameHidden));
        Assert.Equal((null, false), (view.Persons[1].NameId, view.Persons[1].NameHidden));
        // What the contact recorded of the person is the contact's; the index's own number for them is not.
        Assert.Equal("Sample, Jordan", view.Persons[0].Snapshot!.DisplayName);
        Assert.Null(view.Persons[0].Snapshot!.SourceNameRecordNumber);
        Assert.Equal((null, true, null), (view.Vehicles[0].VehicleId, view.Vehicles[0].VehicleHidden, view.Vehicles[0].Snapshot));
        Assert.Equal("ABC1234", view.Vehicles[0].PlateNumber);

        await SaveAsync(id, SentBack(view) with { Narrative = "Released with a written warning" });
        var after = await StoredAsync(id);
        Assert.Equal((entry.LocationId, (Guid?)driver, (Guid?)vehicle), (after.LocationId, after.Persons.Single(p => p.Sequence == 1).NameId, after.Vehicles[0].VehicleId));
        Assert.Equal(before.Persons.Select(p => p.Id).Order(), after.Persons.Select(p => p.Id).Order());
        Assert.Equal("Released with a written warning", after.Narrative);
    }

    [Fact]
    public async Task The_steps_the_view_offers_are_the_ones_the_server_would_take()
    {
        async Task StepsAsync(Guid id, bool change, bool reason, bool submit, bool review, bool giveBack, bool delete)
        {
            var steps = (await ViewAsync(id)).Steps;
            Assert.Equal((change, reason, submit, review, giveBack, delete, false),
                (steps.Change.Allowed, steps.Change.NeedsReason, steps.Submit, steps.Review, steps.Return, steps.Delete, steps.Restore));
        }
        var (no, free, withReason) = (FieldContactStepDto.No, new FieldContactStepDto(true, false), new FieldContactStepDto(true, true));
        async Task TiesAsync(Guid id, bool nameOfficer, FieldContactStepDto incident, FieldContactStepDto paperwork)
        {
            var steps = (await ViewAsync(id)).Steps;
            Assert.Equal((nameOfficer, incident, paperwork), (steps.NameReportingOfficer, steps.LinkIncident, steps.LinkCitationOrArrest));
        }

        var contact = await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        await StepsAsync(contact.Id, change: true, reason: false, submit: true, review: false, giveBack: false, delete: false);
        await TiesAsync(contact.Id, nameOfficer: false, incident: free, paperwork: free);
        As(Colleague);
        await StepsAsync(contact.Id, false, false, false, false, false, false);
        await TiesAsync(contact.Id, false, no, no);
        As(Analyst);
        await StepsAsync(contact.Id, false, false, false, false, false, false);
        As(Supervisor);
        await StepsAsync(contact.Id, true, false, true, false, false, true);
        await TiesAsync(contact.Id, true, withReason, withReason);

        As(Officer);
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
        await StepsAsync(contact.Id, true, false, false, false, false, false);
        await TiesAsync(contact.Id, false, no, free); // the paperwork a stop leads to is often written after it (A5)
        As(Supervisor);
        await StepsAsync(contact.Id, false, false, false, true, true, true);
        await TiesAsync(contact.Id, false, withReason, withReason);

        await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)));
        await StepsAsync(contact.Id, true, true, false, false, true, true);
        await TiesAsync(contact.Id, true, withReason, withReason);
        As(Officer);
        await StepsAsync(contact.Id, false, false, false, false, false, false);
        await TiesAsync(contact.Id, false, no, no);

        // A supervisor's own submitted contact is another reviewer's to review.
        As(SecondSupervisor);
        var own = await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        await WithLockAsync(own.Id, () => Send(new SubmitFieldContactCommand(own.Id)));
        await StepsAsync(own.Id, true, false, false, false, true, true);
        await TiesAsync(own.Id, false, withReason, free);
    }

    [Fact]
    public async Task The_view_names_the_reports_the_reader_can_see_and_a_deleted_one_without_its_number()
    {
        var contact = await CreateAsync();
        var (incident, citation) = (await CreateIncidentAsync(), await CitationAsync());
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"));
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Citation, citation);
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Arrest, arrest);

        var links = (await ViewAsync(contact.Id)).Links;
        Assert.Equal([incident, citation, arrest], links.Select(l => l.RecordId));
        Assert.All(links, l => Assert.True(l is { RecordNumber: > 0, Number.Length: > 0, IsDeleted: false }));

        ActWith(OfficerWithout(Permissions.ArrestRead));
        Assert.Equal([incident, citation], (await ViewAsync(contact.Id)).Links.Select(l => l.RecordId));

        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
        As(Officer);
        var gone = (await ViewAsync(contact.Id)).Links.Single(l => l.RecordId == citation);
        Assert.Equal((null, null, true), (gone.RecordNumber, gone.Number, gone.IsDeleted));
        As(Supervisor);
        gone = (await ViewAsync(contact.Id)).Links.Single(l => l.RecordId == citation);
        Assert.True(gone is { RecordNumber: > 0, IsDeleted: true });
        // Nobody else is told that the contact was ever tied to it.
        As(Colleague);
        Assert.Equal([incident, arrest], (await ViewAsync(contact.Id)).Links.Select(l => l.RecordId));
    }

    // ---- Who is shown a contact, on every surface ----

    [Fact]
    public async Task A_contact_with_a_child_is_shown_nowhere_to_a_reader_without_the_grant_and_everywhere_to_its_officer_and_a_supervisor()
    {
        var child = await CreateNameAsync("Young", "Sam", dob: DateTime.UtcNow.Date.AddYears(-15));
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"));
        var contact = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis, Named(child)));
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Arrest, arrest);
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));

        async Task ShownAsync(Guid user, bool shown)
        {
            As(user);
            Assert.Equal(shown, await Send(new GetFieldContactByIdQuery(contact.Id)) is not null);
            Assert.Equal(shown, await Send(new GetFieldContactByRecordNumberQuery(contact.RecordNumber)) is not null);
            Assert.Equal(shown, (await ListedAsync()).Contains(contact.Id));
            var page = await Send(new GetFieldContactsPageQuery(Status: FieldContactStatus.Submitted));
            Assert.Equal(shown ? 1 : 0, page.TotalCount);
            Assert.Equal(shown, (await OnRecordAsync(InvolvementOwnerTypes.Arrest, arrest)).Contains(contact.Id));
        }

        await ShownAsync(Officer, true);
        await ShownAsync(Supervisor, true);
        await ShownAsync(Colleague, false);
        await ShownAsync(Analyst, false);
        // The review queue follows the same rule: a reviewer who may not see children's records is not told that one waits.
        As(Supervisor);
        Assert.Equal([contact.Id], await QueueAsync());
        ActWith(Without(RoleNames.Supervisor, Permissions.RestrictedJuvenile));
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task Another_agency_and_a_role_that_does_not_read_contacts_are_shown_none()
    {
        var name = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1990, 5, 20));
        var arrest = await ArrestAsync(name);
        var contact = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis, Named(name)));
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Arrest, arrest);

        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Admin);
        Assert.Null(await Send(new GetFieldContactByIdQuery(contact.Id)));
        Assert.Null(await Send(new GetFieldContactByRecordNumberQuery(contact.RecordNumber)));
        Assert.Empty(await ListedAsync());
        Assert.Empty(await ListedAsync(new(DeletedOnly: true)));
        Assert.Empty(await QueueAsync());
        Assert.Equal("Arrest not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => OnRecordAsync(InvolvementOwnerTypes.Arrest, arrest))).Message);
        Assert.Empty(await ContactLinksAsync(name));

        // Without fieldcontact.read nothing answers, and the arrest's reader and the name's are not told that there is a contact.
        ActAs(Officer, AgencyA);
        ActInRole(RoleNames.Officer, OfficerWithout(Permissions.FieldContactRead, Permissions.FieldContactWrite));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetFieldContactByIdQuery(contact.Id)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetFieldContactByRecordNumberQuery(contact.RecordNumber)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => ListedAsync());
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => QueueAsync());
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => OnRecordAsync(InvolvementOwnerTypes.Arrest, arrest));
        Assert.Empty(await ContactLinksAsync(name));
        // A reviewer's permission alone shows nothing either: what waits is also what they can read.
        ActWith(new HashSet<string> { Permissions.FieldContactReview });
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task A_reader_of_their_own_contacts_is_shown_those_they_wrote_or_are_an_officer_of()
    {
        var theirs = await CreateAsync();
        var present = await CreateAsync(await EntryAsync() with { Officers = [Assisting(Colleague)] });
        As(Colleague);
        var own = await CreateAsync();

        ActWith(RolePermissions.For(RoleNames.Officer), new Dictionary<string, PermissionScope> { [Permissions.FieldContactRead] = PermissionScope.Own });
        var listed = await ListedAsync();
        Assert.Contains(own.Id, listed);
        Assert.DoesNotContain(theirs.Id, listed);
        Assert.Null(await Send(new GetFieldContactByIdQuery(theirs.Id)));
        // The list and the view agree on every one, whichever the scope takes in.
        Assert.Equal(listed.Contains(present.Id), await Send(new GetFieldContactByIdQuery(present.Id)) is not null);
        Assert.NotNull(await Send(new GetFieldContactByIdQuery(own.Id)));
    }

    [Fact]
    public async Task A_deleted_contact_is_listed_apart_and_only_for_those_who_may_see_deleted_ones()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"));
        var contact = await CreateAsync();
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Arrest, arrest);
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));

        Assert.Empty(await ListedAsync());
        Assert.Empty(await OnRecordAsync(InvolvementOwnerTypes.Arrest, arrest));
        Assert.Equal([contact.Id], await ListedAsync(new(DeletedOnly: true)));
        var view = await ViewAsync(contact.Id);
        Assert.Equal((true, "Entered twice", "Sam Sergeant"), (view.IsDeleted, view.DeleteReason, view.DeletedBy));
        Assert.Equal((false, false, false), (view.Steps.Change.Allowed, view.Steps.Submit, view.Steps.Review));
        Assert.True(view.Steps.Restore);

        // One deleted while it waited for a review waits no longer, in any answer.
        As(Officer);
        var waited = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        As(Supervisor);
        Assert.Equal([waited.Id], await ListedAsync(new(AwaitingReviewOnly: true)));
        await Send(new SoftDeleteFieldContactCommand(waited.Id, "Entered twice"));
        Assert.False((await ViewAsync(waited.Id)).AwaitsReview);
        Assert.All((await Send(new GetFieldContactsPageQuery(DeletedOnly: true))).Items, i => Assert.False(i.AwaitsReview));
        Assert.Empty(await ListedAsync(new(AwaitingReviewOnly: true, DeletedOnly: true)));
        Assert.Empty(await QueueAsync());

        As(Officer);
        Assert.Empty(await ListedAsync(new(DeletedOnly: true)));
        Assert.Null(await Send(new GetFieldContactByIdQuery(contact.Id)));
    }

    // ---- The list ----

    [Fact]
    public async Task No_row_says_that_there_was_anyone_else()
    {
        var (id, _, _, _) = await StopAsync();
        var arrest = await ArrestAsync(await CreateNameAsync("Other", "Person"));
        var second = await CreateNameAsync("Companionname", "Robin", dob: new DateTime(1988, 2, 2));
        await SaveAsync(id, await AsItIsAsync(id) is var entry ? entry with { Persons = [.. entry.Persons, Named(second, FieldContactPersonRole.Companion)] } : null!);
        await LinkAsync(id, InvolvementOwnerTypes.Arrest, arrest);

        foreach (var row in new[]
                 {
                     Assert.Single((await Send(new GetFieldContactsPageQuery())).Items),
                     Assert.Single(await Send(new GetFieldContactsOnRecordQuery(InvolvementOwnerTypes.Arrest, arrest))),
                 })
        {
            Assert.Equal((FieldContactPersonRole.Driver, "Sample, Jordan", null, false), (row.Person!.Role, row.Person.Name, row.Person.Pseudonym, row.Person.NameWithheld));
            var said = System.Text.Json.JsonSerializer.Serialize(row);
            foreach (var other in new[] { "Companionname", "Robin", "Passenger", "Companion", "green jacket", second.ToString() })
                Assert.DoesNotContain(other, said, StringComparison.OrdinalIgnoreCase);
            Assert.Equal((id, "Oscar Officer", FieldContactStatus.Draft), (row.Id, row.Officer, row.Status));
            Assert.Contains("Main St", row.Place);
        }

        // Nor do the name's own links: each of the two is told of their own part.
        var link = Assert.Single(await ContactLinksAsync(second));
        Assert.Matches("^Companion on field contact [0-9]+$", link.Description);
        Assert.Equal(link.Description.Replace("Companion on field contact ", "/app/field-contacts/by-number/", StringComparison.Ordinal), link.Url);
        Assert.Equal(new DateTime(2026, 7, 14, 22, 30, 0), link.Date!.Value);
    }

    [Fact]
    public async Task The_list_is_newest_first_and_its_filters_take_what_they_name()
    {
        var reasons = (await OptionsAsync()).Reasons;
        var at = new DateTimeOffset(2026, 7, 14, 23, 30, 0, TimeSpan.FromHours(-5)); // the 15th in UTC, still the 14th at the agency
        var late = await CreateAsync(await EntryAsync() with { ContactedAt = at });
        var early = await CreateAsync(await EntryAsync(FieldContactKind.Observation) with { ContactedAt = at.AddDays(-1), ReasonId = reasons[1].Id });
        var detention = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis) with { ContactedAt = at.AddDays(1) });
        var reviewed = await ReviewedAsync(await EntryAsync(FieldContactKind.Detention, Basis) with { ContactedAt = at.AddDays(2) });
        As(Colleague);
        var colleagues = await CreateAsync(await EntryAsync() with { ContactedAt = at.AddDays(3) });
        As(Officer);

        Assert.Equal([colleagues.Id, reviewed.Id, detention.Id, late.Id, early.Id], await ListedAsync());
        Assert.Equal([detention.Id, reviewed.Id], (await ListedAsync(new(Kinds: [FieldContactKind.Detention]))).OrderBy(i => i == reviewed.Id));
        Assert.Equal([late.Id, early.Id], await ListedAsync(new(Kinds: [FieldContactKind.Observation, FieldContactKind.Consensual], ReportingOfficerUserId: Officer)));
        Assert.Equal([early.Id], await ListedAsync(new(ReasonId: reasons[1].Id)));
        Assert.Equal([reviewed.Id, detention.Id], await ListedAsync(new(Status: FieldContactStatus.Submitted)));
        Assert.Equal([detention.Id], await ListedAsync(new(AwaitingReviewOnly: true)));
        Assert.Equal([colleagues.Id], await ListedAsync(new(ReportingOfficerUserId: Colleague)));
        // Days at the agency, not in UTC.
        var day = new DateOnly(2026, 7, 14);
        Assert.Equal([late.Id], await ListedAsync(new(From: day, To: day)));
        Assert.Equal([late.Id, early.Id], await ListedAsync(new(To: day)));
        Assert.Equal([colleagues.Id, reviewed.Id, detention.Id, late.Id], await ListedAsync(new(From: day)));

        var second = await Send(new GetFieldContactsPageQuery(PageNumber: 2, PageSize: 10));
        Assert.Equal((5, 1), (second.TotalCount, second.PageNumber)); // past the end shows the last page, as every list does
        await Assert.ThrowsAsync<ValidationException>(() => ListedAsync(new(From: day, To: day.AddDays(-1))));
        await Assert.ThrowsAsync<ValidationException>(() => ListedAsync(new(PageSize: ListPaging.MaxPageSize + 1)));

        // What the agency sends to its reviewers decides what waits.
        await SetAsync(ConfigurationKeys.FieldContactReview, FieldContactReviewModes.None);
        Assert.Empty(await ListedAsync(new(AwaitingReviewOnly: true)));
        Assert.False((await ViewAsync(detention.Id)).AwaitsReview);
    }

    [Fact]
    public async Task A_lock_that_ran_out_is_not_shown_as_held()
    {
        var contact = await CreateAsync();
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        Assert.Equal((true, (Guid?)Officer), (await ViewAsync(contact.Id)) is var held ? (held.IsLocked, held.LockedByUserId) : default);
        Assert.True(Assert.Single((await Send(new GetFieldContactsPageQuery())).Items).IsLocked);

        await using (var db = CreateDb())
            await db.FieldContacts.Where(c => c.Id == contact.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LockedAtUtc, DateTime.UtcNow.AddDays(-1)));
        Assert.Equal((false, null), (await ViewAsync(contact.Id)) is var expired ? (expired.IsLocked, expired.LockedByUserId) : default);
        var row = Assert.Single((await Send(new GetFieldContactsPageQuery())).Items);
        Assert.Equal((false, null), (row.IsLocked, row.LockedByUserId));
    }

    // ---- The review queue (D11) ----

    [Fact]
    public async Task The_queue_holds_what_the_reviewer_may_review_the_longest_waiting_first()
    {
        var first = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis) with { ContactedAt = ContactedAt.AddDays(1) });
        var second = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        await SubmittedAsync(); // a consensual contact is not of the kinds the agency reviews
        await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis)); // a draft
        await ReviewedAsync(await EntryAsync(FieldContactKind.Detention, Basis));

        As(Supervisor);
        var own = await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        await WithLockAsync(own.Id, () => Send(new SubmitFieldContactCommand(own.Id)));
        // One the supervisor submitted for an officer, and one whose reporting officer they are.
        As(Officer);
        var forOfficer = await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        As(Supervisor);
        await WithLockAsync(forOfficer.Id, () => Send(new SubmitFieldContactCommand(forOfficer.Id)));

        Assert.Equal([first.Id, second.Id], await QueueAsync());
        foreach (var id in await QueueAsync())
            Assert.True((await ViewAsync(id)).Steps.Review);
        As(SecondSupervisor);
        Assert.Equal([first.Id, second.Id, own.Id, forOfficer.Id], await QueueAsync());

        // Their own reports' authors may approve them where the agency says so, and contacts follow.
        await SetAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        As(Supervisor);
        Assert.Equal([first.Id, second.Id, own.Id, forOfficer.Id], await QueueAsync());

        // Whoever reads every contact and reviews only some is offered those, as the review's own check would let them.
        ActWith(RolePermissions.For(RoleNames.Supervisor), new Dictionary<string, PermissionScope> { [Permissions.FieldContactReview] = PermissionScope.Own });
        Assert.Contains(first.Id, await ListedAsync());
        var offered = await QueueAsync();
        Assert.Contains(own.Id, offered);
        Assert.DoesNotContain(first.Id, offered);
        foreach (var id in new[] { first.Id, second.Id, own.Id, forOfficer.Id })
            Assert.Equal(offered.Contains(id), (await ViewAsync(id)).Steps.Review);
        As(Officer);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => QueueAsync());
    }

    // ---- On a report ----

    [Fact]
    public async Task A_report_lists_its_contacts_to_whoever_reads_both()
    {
        var (incident, other) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        var older = await CreateAsync(await EntryAsync() with { ContactedAt = ContactedAt.AddDays(-1) });
        var newer = await CreateAsync();
        await LinkAsync(older.Id, InvolvementOwnerTypes.Incident, incident);
        await LinkAsync(newer.Id, InvolvementOwnerTypes.Incident, incident);

        Assert.Equal([newer.Id, older.Id], await OnRecordAsync(InvolvementOwnerTypes.Incident, incident));
        Assert.Empty(await OnRecordAsync(InvolvementOwnerTypes.Incident, other));
        // The type is part of what is asked: an incident's id is no arrest's.
        Assert.Equal("Arrest not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => OnRecordAsync(InvolvementOwnerTypes.Arrest, incident))).Message);
        await Assert.ThrowsAsync<ValidationException>(() => OnRecordAsync("Warrant", incident));

        // Contacts are read by someone who does not read incidents, and the incident's section is not.
        ActWith(OfficerWithout(Permissions.IncidentRead));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => OnRecordAsync(InvolvementOwnerTypes.Incident, incident));
        // Sealed since: the section goes with the report.
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true));
        As(Officer);
        Assert.Equal("Incident not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => OnRecordAsync(InvolvementOwnerTypes.Incident, incident))).Message);
    }

    [Fact]
    public async Task The_trail_says_which_contacts_each_answer_showed_and_on_which_report()
    {
        var incident = await CreateIncidentAsync();
        var linked = await SubmittedAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        var other = await CreateAsync();
        As(Supervisor);
        await LinkAsync(linked.Id, InvolvementOwnerTypes.Incident, incident, "Same call");
        AuditSubject Contact(Guid id) => AuditSubject.ById(AuditSubjects.FieldContact, id);

        await ListedAsync();
        Assert.Equal(new[] { Contact(linked.Id), Contact(other.Id) }.ToHashSet(), LastRowNames(nameof(GetFieldContactsPageQuery)).ToHashSet());
        await QueueAsync();
        Assert.Equal([Contact(linked.Id)], LastRowNames(nameof(GetFieldContactReviewQueueQuery)));
        await OnRecordAsync(InvolvementOwnerTypes.Incident, incident);
        Assert.Equal(new[] { AuditSubject.ById(AuditSubjects.Incident, incident), Contact(linked.Id) }.ToHashSet(),
            LastRowNames(nameof(GetFieldContactsOnRecordQuery)).ToHashSet());
        await ViewAsync(other.Id);
        Assert.Equal([Contact(other.Id)], LastRowNames(nameof(GetFieldContactByIdQuery)));
    }

    // ---- Merging names ----

    [Fact]
    public async Task The_merge_preview_counts_the_contacts_the_reviewer_can_see_and_says_nothing_without_the_permission()
    {
        var (a, b) = (await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1990, 5, 20)), await CreateNameAsync("Sample", "Jordon", dob: new DateTime(1990, 5, 20)));
        await CreateAsync(Named(a), Named(b));
        var deleted = await CreateAsync(Named(a));
        await CreateAsync(Named(a), Described(12, 14)); // a child is on it

        long first, second;
        await using (var db = CreateDb())
            (first, second) = ((await db.Names.SingleAsync(n => n.Id == a)).RecordNumber, (await db.Names.SingleAsync(n => n.Id == b)).RecordNumber);

        async Task<(int?, int?)> CountsAsync()
        {
            var preview = await Send(new GetNameMergePreviewQuery(first, second));
            return (preview!.First.FieldContacts, preview.Second.FieldContacts);
        }

        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(deleted.Id, "Entered twice"));
        Assert.Equal((3, 1), await CountsAsync());
        ActWith(Without(RoleNames.Supervisor, Permissions.RestrictedJuvenile));
        Assert.Equal((2, 1), await CountsAsync());
        ActWith(Without(RoleNames.Supervisor, Permissions.FieldContactRead));
        Assert.Equal((null, null), await CountsAsync());
    }

    // ---- A victim with a pseudonym on a linked incident (1.27) ----

    /// <summary>
    /// The officer's contact with a victim who has the pseudonym A.B. on a linked incident, first on it and named in each text,
    /// and someone else, with a vehicle.
    /// </summary>
    private async Task<(Guid Contact, Guid Incident, Guid Victim, Guid Other, Guid Pseudonym)> VictimAsync()
    {
        As(Supervisor);
        ActInRole(RoleNames.Supervisor, With(RoleNames.Supervisor, Permissions.RecordsPseudonym));
        var incident = await CreateIncidentAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20), phone: "9725550144");
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

        As(Officer);
        var other = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        var contact = await CreateAsync(await EntryAsync(FieldContactKind.Detention, "Alma Pseudovictim pointed him out",
            Named(victim) with { DescriptionAtTime = "Alma Pseudovictim, red coat" },
            Named(other, FieldContactPersonRole.Companion) with { DescriptionAtTime = "Husband of Alma Pseudovictim" }) with
        {
            Narrative = "Spoke with Alma Pseudovictim about it", LocationDetail = "Porch",
            Vehicles = [new FieldContactVehicleEntry { VehicleId = await VehicleAsync(), Description = "Alma Pseudovictim drives it" }],
        });
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);
        return (contact.Id, incident, victim, other, pseudonym);
    }

    [Fact]
    public async Task A_victim_with_a_pseudonym_on_a_linked_incident_is_shown_by_it_on_every_surface()
    {
        var (contact, incident, victim, other, pseudonym) = await VictimAsync();

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        var view = await ViewAsync(contact);
        var hidden = view.Persons[0];
        Assert.Equal((null, true, "A.B.", true), (hidden.NameId, hidden.NameHidden, hidden.Pseudonym, hidden.NameWithheld));
        Assert.Equal((null, null, null), (hidden.Snapshot!.FirstName, hidden.Snapshot.DateOfBirth, hidden.Snapshot.Phone));
        Assert.True(view.TextWithheld && hidden.DescriptionWithheld);
        Assert.Equal(((Guid?)other, false), (view.Persons[1].NameId, view.Persons[1].NameWithheld));
        var row = Assert.Single((await Send(new GetFieldContactsPageQuery())).Items);
        Assert.Equal((true, "A.B."), (row.Person!.NameWithheld, row.Person.Pseudonym));
        var onIncident = Assert.Single(await Send(new GetFieldContactsOnRecordQuery(InvolvementOwnerTypes.Incident, incident)));
        foreach (var said in new[] { view, (object)row, onIncident }.Select(o => System.Text.Json.JsonSerializer.Serialize(o, o.GetType())))
            foreach (var told in new[] { "Pseudovictim", "Alma", "5550144", victim.ToString() })
                Assert.DoesNotContain(told, said, StringComparison.OrdinalIgnoreCase);
        // The victim's own name record does not say which contact, which would tell which report they are a victim on.
        Assert.DoesNotContain(await ContactLinksAsync(victim), l => l.RecordId != Guid.Empty || l.Description.Contains($"{view.RecordNumber}", StringComparison.Ordinal));
        Assert.NotEqual(Guid.Empty, Assert.Single(await ContactLinksAsync(other)).RecordId);

        // Whoever may see the true name sees it, with the pseudonym beside it.
        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        view = await ViewAsync(contact);
        Assert.Equal(((Guid?)victim, false, "A.B.", false), (view.Persons[0].NameId, view.Persons[0].NameHidden, view.Persons[0].Pseudonym, view.Persons[0].NameWithheld));
        Assert.Contains("Alma Pseudovictim", view.Narrative);
        Assert.False(view.TextWithheld);
        row = Assert.Single((await Send(new GetFieldContactsPageQuery())).Items);
        Assert.Equal(("Pseudovictim, Alma", "A.B.", false), (row.Person!.Name, row.Person.Pseudonym, row.Person.NameWithheld));
        await OnRecordAsync(InvolvementOwnerTypes.Incident, incident);
        // The trail says whose protected name each of the three showed.
        foreach (var request in new[] { nameof(GetFieldContactByIdQuery), nameof(GetFieldContactsPageQuery), nameof(GetFieldContactsOnRecordQuery) })
            Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym), LastRowNames(request));

        // Whoever cannot open the incident is not told the pseudonym either, only that a name is withheld (1.27, D26).
        ActWith(OfficerWithout(Permissions.RecordsPseudonym, Permissions.IncidentRead));
        view = await ViewAsync(contact);
        row = Assert.Single((await Send(new GetFieldContactsPageQuery())).Items);
        Assert.Equal((null, true, "Name withheld"), (view.Persons[0].Pseudonym, view.Persons[0].NameWithheld, view.Persons[0].Snapshot!.LastOrBusinessName));
        Assert.Equal((null, true, "Name withheld"), (row.Person!.Pseudonym, row.Person.NameWithheld, row.Person.Name));
        Assert.DoesNotContain("A.B.", System.Text.Json.JsonSerializer.Serialize(view));
    }

    /// <summary>
    /// What everyone else on the contact is called is kept apart from the victim's name, as on the incident (the owner's ruling on
    /// #508): a surname they share is withheld, never replaced, or the relative's own name would say whose pseudonym it is.
    /// </summary>
    [Fact]
    public async Task A_relative_on_the_contact_does_not_give_the_victims_surname_away()
    {
        var (_, incident, victim, _, _) = await VictimAsync();
        var relative = await CreateNameAsync("Pseudovictim", "John", dob: new DateTime(1985, 3, 3));
        var contact = await CreateAsync((await EntryAsync(FieldContactKind.Consensual, null,
            Named(victim), Named(relative, FieldContactPersonRole.Companion) with { DescriptionAtTime = "John Pseudovictim, tall" })) with
        {
            Narrative = "John Pseudovictim said he pushed Alma Pseudovictim. Ms. Pseudovictim left.",
        });
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        var view = await ViewAsync(contact.Id);
        Assert.Equal("John Pseudovictim said he pushed [A.B.]. Ms. [Withheld] left.", view.Narrative);
        Assert.Equal(("John Pseudovictim, tall", false), (view.Persons[1].DescriptionAtTime, view.Persons[1].DescriptionWithheld));

        // So it is on another contact of the incident, until the one the relative is on is deleted.
        As(Officer);
        var alone = await CreateAsync((await EntryAsync(FieldContactKind.Consensual, null, Named(victim))) with { Narrative = "Ms. Pseudovictim left." });
        await LinkAsync(alone.Id, InvolvementOwnerTypes.Incident, incident);
        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        Assert.Equal("Ms. [Withheld] left.", (await ViewAsync(alone.Id)).Narrative);
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));
        As(Officer);
        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        Assert.Equal("Ms. [A.B.] left.", (await ViewAsync(alone.Id)).Narrative);
    }

    /// <summary>A reason typed on the contact can name the victim, and its audit rows hold it as written.</summary>
    [Fact]
    public async Task The_audit_viewer_withholds_the_contacts_rows_as_it_does_the_incidents()
    {
        var (contact, _, _, _, _) = await VictimAsync();
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(contact, "Alma Pseudovictim asked for it"));

        async Task<List<AuditLogEntryDto>> RowsAsync(string? text = null) => (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
            SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-2), ToUtc: DateTime.UtcNow.AddDays(2), PageSize: 200)))).Items.Where(r => r.AggregateId == contact).ToList();

        ActWith(new HashSet<string>(Permissions.Agency));
        var written = await RowsAsync();
        var naming = Assert.Single(written, r => r.Payload.Contains("Pseudovictim asked for it", StringComparison.Ordinal));
        Assert.False(naming.VictimPseudonymWithheld);
        Assert.Contains(await RowsAsync(naming.Message), r => r.Id == naming.Id);

        ActWith(Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet());
        var shown = await RowsAsync();
        Assert.Equal(written.Select(r => r.Id).Order(), shown.Select(r => r.Id).Order());
        Assert.All(shown, r => Assert.Equal((true, AuditLogPseudonyms.WithheldMessage, string.Empty), (r.VictimPseudonymWithheld, r.Message, r.Payload)));
        Assert.Empty(await RowsAsync(naming.Message));
    }

    /// <summary>A contact copies a person as they were recorded then: a name or phone only its copy still has is the victim's too.</summary>
    [Fact]
    public async Task What_only_the_contacts_own_copy_has_of_the_victim_is_withheld_from_its_texts()
    {
        As(Officer);
        var victim = await CreateNameAsync("Oldsurname", "Marie", dob: new DateTime(1990, 5, 20), phone: "9725550144");
        var household = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2), phone: "9725550144");
        var contact = await CreateAsync((await EntryAsync(FieldContactKind.Consensual, null, Named(victim), Named(household, FieldContactPersonRole.Companion))) with
        {
            Narrative = "Marie Oldsurname asked to be called on 972-555-0144.",
        });
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(n => n
                .SetProperty(x => x.LastOrBusinessName, "Newsurname").SetProperty(x => x.FirstName, "Maria").SetProperty(x => x.PrimaryPhone, "9725550199"));

        As(Supervisor);
        ActInRole(RoleNames.Supervisor, With(RoleNames.Supervisor, Permissions.RecordsPseudonym));
        var incident = await CreateIncidentAsync();
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await using (var db = CreateDb())
            await db.IncidentReadModels.Where(i => i.Id == incident).ExecuteUpdateAsync(i => i.SetProperty(x => x.Description, "Marie Oldsurname called."));
        As(Officer);
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        var view = await ViewAsync(contact.Id);
        Assert.StartsWith("[A.B.] asked to be called on ", view.Narrative);
        Assert.Equal((true, false), (view.Persons[0].NameWithheld, view.Persons[1].NameWithheld));
        Assert.Null(view.Persons[1].Snapshot!.Phone); // the household's, as the contact copied it for the victim too
        // The incident's own text is shown by the same rule: one screen does not give the name another replaces.
        Assert.StartsWith("[A.B.] called", (await Send(new GetIncidentByIdQuery(incident)))!.Details.Description);
        foreach (var told in new[] { "Marie", "Oldsurname", "0144" })
            Assert.DoesNotContain(told, view.Narrative!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_duplicate_of_the_victims_record_is_withheld_as_the_contact_withholds_it()
    {
        var (_, incident, _, _, _) = await VictimAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20));
        var contact = await CreateAsync(Named(duplicate));
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, incident);

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        Assert.True((await ViewAsync(contact.Id)).Persons[0].NameWithheld);
        Assert.Empty(await ContactLinksAsync(duplicate));
        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        Assert.NotEqual(Guid.Empty, Assert.Single(await ContactLinksAsync(duplicate)).RecordId);
    }

    /// <summary>
    /// The tie is what screens the contact, so whoever is shown the pseudonym cannot take it away and read the name; nor can they
    /// ask about the hidden line by moving it.
    /// </summary>
    [Fact]
    public async Task Whoever_is_shown_the_pseudonym_neither_unlinks_the_incident_nor_moves_the_hidden_person()
    {
        var (contact, incident, victim, other, _) = await VictimAsync();
        var elsewhere = await CreateIncidentAsync();
        await LinkAsync(contact, InvolvementOwnerTypes.Incident, elsewhere);
        Task<FieldContactSavedDto> UnlinkAsync(Guid from, string? reason = null) =>
            WithLockAsync(contact, () => Send(new UnlinkFieldContactCommand(contact, InvolvementOwnerTypes.Incident, from, reason)));

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        Assert.Equal([(incident, true), (elsewhere, false)], (await ViewAsync(contact)).Links.Select(l => (l.RecordId, l.HeldByPseudonym)));
        var refused = await RefusedAsync(FieldContactPseudonyms.HeldCode, () => UnlinkAsync(incident));
        Assert.DoesNotContain("Alma", refused.Message);
        await UnlinkAsync(elsewhere);
        var view = await ViewAsync(contact);
        Assert.True(view.Persons[0].NameWithheld);

        // A right guess at the hidden person is answered as a wrong one, and moves nobody.
        var stranger = await CreateNameAsync("Wrong", "Guess", dob: new DateTime(1970, 1, 1));
        ActWith(new HashSet<string>(OfficerWithout(Permissions.RecordsPseudonym)) { Permissions.NameMerge });
        var answers = new List<string>();
        foreach (var (guess, to) in new[] { (victim, other), (victim, stranger), (stranger, other) })
            answers.Add((await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
                NameLinkRecordTypes.FieldContactPerson, view.Persons[0].LineId, guess, to, "Wrong person linked")))).Message);
        Assert.Single(answers.Distinct());
        // Nor may the person who is shown be moved meanwhile: "already on this contact" would say who the hidden one is.
        answers.Clear();
        foreach (var to in new[] { victim, stranger })
            answers.Add((await RefusedAsync(FieldContactPseudonyms.HeldCode, () => Send(new RelinkNameRecordCommand(
                NameLinkRecordTypes.FieldContactPerson, view.Persons[1].LineId, other, to, "Wrong person linked")))).Message);
        Assert.Single(answers.Distinct());
        Assert.Equal([victim, other], (await StoredAsync(contact)).Persons.OrderBy(p => p.Sequence).Select(p => p.NameId!.Value));

        // Whoever may see the name takes the tie away, as before.
        ActInRole(RoleNames.Officer, With(RoleNames.Officer, Permissions.RecordsPseudonym));
        Assert.False(Assert.Single((await ViewAsync(contact)).Links).HeldByPseudonym);
        await UnlinkAsync(incident);
        Assert.Empty((await ViewAsync(contact)).Links);
    }

    [Fact]
    public async Task A_save_by_someone_shown_the_pseudonym_keeps_what_was_hidden_and_never_says_who_it_is()
    {
        var (contact, _, victim, other, pseudonym) = await VictimAsync();
        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        var before = await StoredAsync(contact);
        var view = await ViewAsync(contact);

        // As shown, with one thing changed that hid nothing.
        await SaveAsync(contact, SentBack(view) with { LocationDetail = "Back porch" });
        var after = await StoredAsync(contact);
        Assert.Equal((before.Narrative, before.LegalBasis, "Back porch"), (after.Narrative, after.LegalBasis, after.LocationDetail));
        var person = after.Persons.Single(p => p.Sequence == 1);
        Assert.Equal(((Guid?)victim, "Alma", "Alma Pseudovictim, red coat"), (person.NameId, person.Snapshot!.FirstName, person.DescriptionAtTime));

        // A text shown with the name replaced is not theirs to rewrite.
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(contact, SentBack(view) with { Narrative = "Something else" }));
        Assert.Equal("Details.Narrative", Assert.Single(refused.Errors).PropertyName);
        Assert.DoesNotContain("Alma", refused.Message);

        // Nor is one on a line sent without its id, which its record finds: what is held is kept, and a rewrite refused.
        FieldContactEntry WithoutLines(string? person = null, string? vehicle = null)
        {
            var sent = SentBack(view);
            return sent with
            {
                Persons = [sent.Persons[0], sent.Persons[1] with { LineId = null, DescriptionAtTime = person ?? sent.Persons[1].DescriptionAtTime }],
                Vehicles = [sent.Vehicles[0] with { LineId = null, Description = vehicle ?? sent.Vehicles[0].Description }],
            };
        }
        Assert.Equal(("Husband of [A.B.]", "[A.B.] drives it"), (view.Persons[1].DescriptionAtTime, view.Vehicles[0].Description));
        await SaveAsync(contact, WithoutLines());
        after = await StoredAsync(contact);
        Assert.Equal(("Husband of Alma Pseudovictim", "Alma Pseudovictim drives it"),
            (after.Persons.Single(p => p.Sequence == 2).DescriptionAtTime, Assert.Single(after.Vehicles).Description));
        refused = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(contact, WithoutLines(person: "Red cap")));
        Assert.Equal("Details.Persons[1].DescriptionAtTime", Assert.Single(refused.Errors).PropertyName);
        refused = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(contact, WithoutLines(vehicle: "Dented door")));
        Assert.Equal("Details.Vehicles[0].Description", Assert.Single(refused.Errors).PropertyName);

        // Nor is a line that holds something hidden left out, or sent as a new one: its name and text would be gone unseen.
        async Task LeftOutAsync(string field, Func<FieldContactEntry, FieldContactEntry> change)
        {
            var error = Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(contact, change(SentBack(view))))).Errors);
            Assert.Equal(($"Details.{field}", FieldContactPseudonyms.LineHeldMessage), (error.PropertyName, error.ErrorMessage));
        }
        await LeftOutAsync("Persons", e => e with { Persons = [e.Persons[0] with { LineId = null }, e.Persons[1]] });
        await LeftOutAsync("Persons", e => e with { Persons = [e.Persons[1]] });
        await LeftOutAsync("Persons", e => e with { Persons = [e.Persons[0]] });
        await LeftOutAsync("Vehicles", e => e with { Vehicles = [] });
        await LeftOutAsync("Vehicles", e => e with { Vehicles = [e.Vehicles[0] with { LineId = null, VehicleId = null }] });
        Assert.Equal([victim, other], (await StoredAsync(contact)).Persons.OrderBy(p => p.Sequence).Select(p => p.NameId!.Value));

        // Nor is anyone linked to another record meanwhile: a guess at the victim and a wrong name are the same answer.
        var stranger = await CreateNameAsync("Wrong", "Guess", dob: new DateTime(1970, 1, 1));
        var messages = new List<string>();
        foreach (var guess in new[] { victim, stranger })
        {
            var entry = SentBack(view);
            foreach (var persons in new IReadOnlyList<FieldContactPersonEntry>[]
                     {
                         [entry.Persons[0] with { NameId = guess }, entry.Persons[1]], [.. entry.Persons, Named(guess)], [entry.Persons[1], Named(guess)],
                     })
                messages.Add(string.Join("|", (await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(contact, entry with { Persons = persons }))).Errors.Select(e => e.ErrorMessage)));
        }
        Assert.Single(messages.Distinct());
        // The other person, who is shown, keeps their record when it is sent back.
        Assert.Equal((Guid?)other, (await StoredAsync(contact)).Persons.Single(p => p.Sequence == 2).NameId);

        // Withdrawn since the form was loaded: a save of what the form showed would write the pseudonym over the name.
        var form = await ViewAsync(contact);
        As(Supervisor);
        ActInRole(RoleNames.Supervisor, With(RoleNames.Supervisor, Permissions.RecordsPseudonym));
        await Send(new WithdrawVictimPseudonymCommand(pseudonym, null, "The victim withdrew the request."));
        // That moved the contact's version, and is no part in the contact: a restriction of it later is not theirs to see past.
        await using (var db = CreateDb())
            Assert.Equal([Officer], (await db.RecordAccessGrants.IgnoreQueryFilters().Where(g => g.RecordId == contact).Select(g => g.UserId).ToListAsync()).Distinct());
        As(Officer);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => WithLockAsync(contact,
            () => Send(new UpdateFieldContactCommand(contact, SentBack(form), null, form.Version))));
        Assert.Equal(before.Narrative, (await StoredAsync(contact)).Narrative);
        Assert.Contains("Alma", (await ViewAsync(contact)).Narrative);
    }

    /// <summary>The two texts among a stop's answers (PR 5) are screened, kept and refused as the contact's own are.</summary>
    [Fact]
    public async Task A_stops_typed_answers_that_name_the_victim_are_withheld_and_kept()
    {
        var (_, incident, _, _, _) = await VictimAsync();
        var typed = StopAnswers("Arrest") with
        {
            Searched = true, SearchReason = "Consent", ContrabandFound = true, ContrabandKind = "Other", ContrabandLedToArrest = true,
            ContrabandDescription = "Letters to Alma Pseudovictim", OffenseText = "Stalking Alma Pseudovictim",
        };
        var stop = await DraftStopAsync(typed);
        await LinkAsync(stop, InvolvementOwnerTypes.Incident, incident);
        var recorded = (await StoredAsync(stop)).StopData!;

        ActWith(OfficerWithout(Permissions.RecordsPseudonym));
        var shown = (await ViewAsync(stop)).StopData!;
        Assert.Equal(("Letters to [A.B.]", "Stalking [A.B.]", true), (shown.Answers.ContrabandDescription, shown.Answers.OffenseText, shown.TextWithheld));
        Assert.DoesNotContain("Pseudovictim", System.Text.Json.JsonSerializer.Serialize(shown), StringComparison.Ordinal);

        // Sent back as shown they stay as recorded; a rewrite of one is refused, and so is a change of kind, which would drop them.
        await RecordAsync(stop, shown.Answers with { Gender = "Male" });
        Assert.Equal(recorded with { Gender = "Male" }, (await StoredAsync(stop)).StopData);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => RecordAsync(stop, shown.Answers with { OffenseText = null }));
        Assert.Equal("StopData.OffenseText", Assert.Single(refused.Errors).PropertyName);
        refused = await Assert.ThrowsAsync<ValidationException>(async () =>
            await SaveAsync(stop, await AsItIsAsync(stop) with { Kind = FieldContactKind.Detention }));
        Assert.Equal("Details.Kind", Assert.Single(refused.Errors).PropertyName);
        Assert.NotNull((await StoredAsync(stop)).StopData);
    }
}

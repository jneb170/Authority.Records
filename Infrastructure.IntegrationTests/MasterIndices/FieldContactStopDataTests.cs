using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationCorrections;
using Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Stop data through the real pipeline on SQLite (roadmap 1.17, PR 5): the answers on a motor vehicle stop, the stop recorded from
/// or linked to the citation or arrest it led to, one stop per record, what says it is missing, and none of it outside Texas. The
/// answers' own rules are the domain tests'.
/// </summary>
public sealed class FieldContactStopDataTests : FieldContactHarness
{
    private const string Citation = InvolvementOwnerTypes.Citation;
    private const string Arrest = InvolvementOwnerTypes.Arrest;

    /// <summary>The citation or arrest and the stop recorded for it, by an officer who may see both.</summary>
    private Task<StopContactSavedDto> FromAsync(string type, Guid recordId, StopContactEntry details) =>
        Send(new RecordStopContactCommand(type, recordId, details));

    private static StopContactEntry Details(string result = "Citation") => new() { StopData = StopAnswers(result), LegalBasis = "Ran the red light" };

    private static readonly FieldContactVehicleEntry Typed = new() { PlateNumber = "XYZ9876", PlateStateCode = "TX", Description = "Red Ford" };

    /// <summary>A citation of Jordan Sample at a place, from a stop, with a typed vehicle.</summary>
    private async Task<(Guid Id, Guid Defendant, Guid Place)> CitedAsync(Guid? raceId = null, bool? fromStop = true)
    {
        var defendant = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        var place = await CreateLocationAsync("Lamar Blvd");
        var record = await Send(new CreateCitationCommand("Speeding", new DateTime(2026, 7, 14, 22, 40, 0), [],
            DefendantNameId: defendant, LocationId: place, FromMotorVehicleStop: fromStop));
        await using var db = CreateDb();
        var id = await db.Citations.Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
        if (raceId is not null)
        {
            await db.Names.Where(n => n.Id == defendant).ExecuteUpdateAsync(s => s.SetProperty(n => n.RaceId, raceId));
            await db.CitationNameSnapshots.Where(s => s.CitationId == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.RaceId, raceId));
        }
        db.CitationVehicles.Add(new CitationVehicle(JurisdictionId, AgencyA, id, "ABC1234", null, 2027, 2003, "Honda", "Sedan", "Silver", false, false));
        await db.SaveChangesAsync();
        return (id, defendant, place);
    }

    private Task RestrictAsync(string type, Guid id) =>
        Send(new RestrictRecordCommand(type, id, RestrictionCategories.Sensitive, "The driver is an informant."));

    private async Task DeleteCitationAsync(Guid id)
    {
        await using var db = CreateDb();
        await db.Citations.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
    }

    private Task AnswerAsync(Guid citationId, bool? fromStop) => Send(Versioned(new SaveCitationPageCommand(
        citationId, null, "Speeding", new DateTime(2026, 7, 14, 22, 40, 0), null, "CT-1", FromMotorVehicleStop: fromStop)));

    // ---- The answers on a stop ----

    [Fact]
    public async Task A_stops_answers_are_kept_and_shown_and_an_audit_row_says_one_only_among_its_old_and_new_values()
    {
        var id = await DraftStopAsync(StopAnswers("Arrest") with
        {
            Searched = true, SearchReason = "IncidentToArrest", SearchConsented = false, ContrabandFound = true, ContrabandKind = "Weapons",
            ContrabandDescription = "Pistol under the seat", ContrabandLedToArrest = true, ForceUsed = true, InjuryTo = "Suspect",
        });
        var view = (await Send(new GetFieldContactByIdQuery(id)))!;
        Assert.Equal((await StoredAsync(id)).StopData, view.StopData!.Answers);
        Assert.Equal(("Pistol under the seat", null, false), (view.StopData.Answers.ContrabandDescription, view.StopData.OffenseCharge, view.StopData.TextWithheld));

        // Replaced whole: what is left out is gone.
        await RecordAsync(id, StopAnswers());
        Assert.Equal(StopAnswers(), (await StoredAsync(id)).StopData);
        var rows = await ChangeRowsAsync(id);
        Assert.Contains(rows, r => r.Payload.Contains("StopData.RaceOrEthnicity", StringComparison.Ordinal));
        foreach (var said in new[] { "White", "Weapons", "Pistol", "Failure to appear", "OutstandingWarrant", "Determined", "Moving" })
            Assert.DoesNotContain(said, string.Concat(rows.Select(r => r.Message + AuditLogValues.WithoutValues(r.Payload))), StringComparison.Ordinal);
        Assert.Contains("\"Pistol under the seat\"", string.Concat(rows.Select(r => r.Payload)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_an_agency_in_texas_is_offered_records_or_is_shown_stop_data()
    {
        var recorded = await DraftStopAsync();
        var (citation, _, _) = await CitedAsync();
        await SetAsync(ConfigurationKeys.CitationIssueRequiredFields, CitationIssueRequirements.StopData);
        Assert.NotNull((await Send(new GetFieldContactOptionsQuery())).StopData);
        Assert.Contains(await Send(new GetCitationIssueProblemsQuery(citation)) ?? [], p => p.Code == CitationIssueRequirements.StopData);

        bool SendsNotableStops(FieldContactOptionsDto options) => options.Kinds.Single(k => k.Value == FieldContactKind.MotorVehicleStop).GoesToReviewWhenNotable;
        Assert.True(SendsNotableStops(await Send(new GetFieldContactOptionsQuery())));

        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        // With no stop data nothing says that a stop is a notable one.
        Assert.False(SendsNotableStops(await Send(new GetFieldContactOptionsQuery())));
        Assert.Null((await Send(new GetFieldContactOptionsQuery())).StopData);
        Assert.Null((await Send(new GetFieldContactByIdQuery(recorded)))!.StopData);
        Assert.Equal("Your agency's state does not ask for stop data.",
            (await RefusedAsync("field-contact.invalid", () => RecordAsync(recorded, StopAnswers()))).Message);
        await RefusedAsync("field-contact.invalid", () => FromAsync(Citation, citation, Details()));
        async Task<long> NumbersTakenAsync()
        {
            await using var db = CreateDb();
            return await db.AgencySequenceCounters.IgnoreQueryFilters().SumAsync(c => c.NextValue);
        }
        var numbers = await NumbersTakenAsync();
        await RefusedAsync(StopRecords.AnswerCode, () => CitationAsync(fromStop: true));
        var suspect = await CreateNameAsync("Sample", "Jordan");
        await RefusedAsync(StopRecords.AnswerCode, () => ArrestAsync(suspect, fromStop: true));
        Assert.Equal(numbers, await NumbersTakenAsync());
        await RefusedAsync(StopRecords.AnswerCode, () => AnswerAsync(citation, false));

        // Nothing is missing there, and nothing Texan is said.
        Assert.False((await Send(new GetCitationByIdQuery(citation)))!.StopDataMissing);
        Assert.Empty((await Send(new GetCitationsPageQuery(StopDataMissing: true))).Items);
        Assert.DoesNotContain(await Send(new GetCitationIssueProblemsQuery(citation)) ?? [], p => p.Code == CitationIssueRequirements.StopData);
        // A stop is submitted as before: with the contact's own reason, and no answers asked.
        var stop = await CreateAsync(await StopEntryAsync());
        Assert.Equal(FieldContactStatus.Submitted, (await SubmitAsync(stop.Id)).Status);
    }

    [Fact]
    public async Task An_answer_outside_the_states_set_and_a_charge_of_another_agency_are_refused()
    {
        var id = await DraftStopAsync();
        Assert.Equal("The race or ethnicity is not one of the choices.",
            (await RefusedAsync("field-contact.invalid", () => RecordAsync(id, StopAnswers() with { RaceOrEthnicity = "Unknown" }))).Message);
        await Assert.ThrowsAsync<ValidationException>(() => RecordAsync(id, StopAnswers() with { OffenseText = new string('x', 5000) }));

        Guid theirs, ours, retired;
        await using (var db = CreateDb())
        {
            Charge New(Guid agency, string name) => new(
                JurisdictionId, agency, UsStates.Texas, name, "Traffic", "B", "Society", "90Z", OffenseLevel.ClassBMisdemeanor, isCitationEligible: false);
            var (a, b, c) = (New(AgencyB, "THEIR CHARGE"), New(AgencyA, "TEST CHARGE"), New(AgencyA, "RETIRED CHARGE"));
            db.Charges.AddRange(a, b, c);
            await db.SaveChangesAsync();
            (theirs, ours, retired) = (a.Id, b.Id, c.Id);
            c.Deactivate();
            await db.SaveChangesAsync();
        }
        FieldContactStopData Charged(Guid charge) => StopAnswers("Arrest") with { OffenseText = null, OffenseChargeId = charge };
        foreach (var charge in new[] { theirs, retired, Guid.NewGuid() })
            await RefusedAsync("field-contact.invalid", () => RecordAsync(id, Charged(charge)));
        await RecordAsync(id, Charged(ours));
        Assert.Contains("TEST CHARGE", (await Send(new GetFieldContactByIdQuery(id)))!.StopData!.OffenseCharge);
    }

    [Fact]
    public async Task By_default_a_notable_stop_waits_for_review_and_an_ordinary_one_does_not()
    {
        var plain = await DraftStopAsync();
        var searched = await DraftStopAsync(StopAnswers() with { Searched = true, SearchReason = "Consent", ContrabandFound = false });
        var arrested = await DraftStopAsync(StopAnswers("Arrest"));
        Assert.False((await SubmitAsync(plain)).AwaitsReview);
        Assert.True((await SubmitAsync(searched)).AwaitsReview);
        Assert.True((await SubmitAsync(arrested)).AwaitsReview);

        As(Supervisor);
        var queued = (await Send(new GetFieldContactReviewQueueQuery())).Items;
        Assert.Equal(new[] { searched, arrested }.Order(), queued.Select(i => i.Id).Order());
        Assert.All(queued, i => Assert.Equal("Moving traffic violation", i.Reason));

        // The list finds stops by their reason, and those without stop data.
        var bare = await CreateAsync(await StopEntryAsync());
        async Task<IEnumerable<Guid>> ListedAsync(GetFieldContactsPageQuery query) => (await Send(query)).Items.Select(i => i.Id).Order();
        Assert.Equal(new[] { plain, searched, arrested }.Order(), await ListedAsync(new(StopReason: "MovingTrafficViolation")));
        Assert.Empty(await ListedAsync(new(StopReason: "ViolationOfLaw")));
        Assert.Equal([bare.Id], await ListedAsync(new(HasStopData: false)));
        Assert.Equal(new[] { plain, searched, arrested }.Order(), await ListedAsync(new(HasStopData: true)));

        // One that keeps a reason of its own is found and shown by its stop data's alone.
        var own = (await OptionsAsync()).Reasons[0].Id;
        await SaveAsync(bare.Id, await StopEntryAsync() with { ReasonId = own });
        Assert.Equal([bare.Id], await ListedAsync(new(ReasonId: own)));
        await RecordAsync(bare.Id, StopAnswers());
        Assert.Empty(await ListedAsync(new(ReasonId: own)));
        Assert.Null((await Send(new GetFieldContactsPageQuery(StopReason: "MovingTrafficViolation"))).Items.Single(i => i.Id == bare.Id).ReasonId);
    }

    // ---- From the citation or arrest (A5) ----

    [Fact]
    public async Task A_stop_recorded_from_a_citation_takes_its_driver_vehicle_place_and_time_and_never_its_race()
    {
        var race = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.Race, "B", "Black", 1);
        await using (var add = CreateDb())
        {
            add.PicklistItems.Add(race);
            await add.SaveChangesAsync();
        }
        var (citation, defendant, place) = await CitedAsync(race.Id);
        var saved = await FromAsync(Citation, citation, Details() with { LegalBasis = null, StopData = StopAnswers("Citation") with { RaceOrEthnicity = null } });
        // The officer's answer is asked for even though the name record holds one.
        Assert.Equal(["Give the driver's race or ethnicity."], saved.Missing);
        Assert.Equal(FieldContactStatus.Draft, saved.Contact.Status);

        var stop = await StoredAsync(saved.Contact.Id);
        Assert.Null(stop.StopData!.RaceOrEthnicity);
        Assert.Equal((FieldContactKind.MotorVehicleStop, (Guid?)place, new DateTime(2026, 7, 15, 3, 40, 0), false),
            (stop.Kind, stop.LocationId, stop.ContactedAtUtc, stop.IsLocked));
        var driver = Assert.Single(stop.Persons);
        Assert.Equal((FieldContactPersonRole.Driver, (Guid?)defendant, "Sample"), (driver.Role, driver.NameId, driver.Snapshot!.LastOrBusinessName));
        var vehicle = Assert.Single(stop.Vehicles);
        Assert.Equal(("ABC1234", "2003 Honda Sedan Silver", (Guid?)vehicle.Id), (vehicle.PlateNumber, vehicle.Description, driver.InVehicleLineId));
        Assert.Equal((Citation, citation), (Assert.Single(stop.Links).RecordType, stop.Links.Single().RecordId));
        Assert.Equal([(OfficerOfRecordRoles.Reporting, (Guid?)Officer, "Oscar Officer")], await OfficersAsync(stop.Id));

        // Answered on the stop, it is submitted; the citation is its basis. Recording it changed nothing on the name.
        await RecordAsync(stop.Id, StopAnswers("Citation"));
        Assert.Equal(FieldContactStatus.Submitted, (await SubmitAsync(stop.Id)).Status);
        await using var db = CreateDb();
        Assert.Equal(race.Id, (await db.Names.SingleAsync(n => n.Id == defendant)).RaceId);
    }

    [Fact]
    public async Task A_complete_stop_is_submitted_as_it_is_recorded_and_the_citation_no_longer_misses_it()
    {
        var (citation, _, _) = await CitedAsync();
        await SetAsync(ConfigurationKeys.CitationIssueRequiredFields, CitationIssueRequirements.StopData);
        async Task<(bool? FromStop, bool Missing, bool Listed, bool Problem)> StateAsync()
        {
            var shown = (await Send(new GetCitationByIdQuery(citation)))!;
            return (shown.FromMotorVehicleStop, shown.StopDataMissing,
                (await Send(new GetCitationsPageQuery(StopDataMissing: true))).Items.Any(c => c.Id == citation),
                (await Send(new GetCitationIssueProblemsQuery(citation)))!.Any(p => p.Code == CitationIssueRequirements.StopData));
        }
        Assert.Equal((true, true, true, true), await StateAsync());

        var saved = await FromAsync(Citation, citation, Details() with { Vehicle = Typed, ContactedAt = ContactedAt });
        Assert.Equal((FieldContactStatus.Submitted, 0), (saved.Contact.Status, saved.Missing.Count));
        Assert.Equal((true, false, false, false), await StateAsync());
        var stop = await StoredAsync(saved.Contact.Id);
        Assert.Equal(("XYZ9876", ContactedAt.UtcDateTime), (Assert.Single(stop.Vehicles).PlateNumber, stop.ContactedAtUtc));

        // Returned to a draft, or deleted, it holds nothing for the citation.
        As(Supervisor);
        await WithLockAsync(stop.Id, () => Send(new ReturnFieldContactCommand(stop.Id, "Whose car was it?")));
        Assert.Equal((true, true, true, true), await StateAsync());
    }

    [Fact]
    public async Task An_arrests_stop_is_its_arresting_officers_and_needs_the_vehicle_given()
    {
        var suspect = await CreateNameAsync("Sample", "Jordan");
        var arrest = await ArrestAsync(suspect, fromStop: true);
        await using (var db = CreateDb())
        {
            var place = await CreateLocationAsync("Congress Ave");
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, place));
        }
        Assert.True((await Send(new GetArrestByIdQuery(arrest)))!.StopDataMissing);
        Assert.Equal(arrest, Assert.Single((await Send(new GetArrestsPageQuery(StopDataMissing: true))).Items).Id);

        // Recorded by a supervisor for the officer who made the arrest.
        As(Supervisor);
        var saved = await FromAsync(Arrest, arrest, Details("Arrest") with { Vehicle = Typed });
        Assert.Equal((FieldContactStatus.Submitted, true, 0), (saved.Contact.Status, saved.Contact.AwaitsReview, saved.Missing.Count));
        Assert.Equal([(OfficerOfRecordRoles.Reporting, (Guid?)Officer, "Oscar Officer")], await OfficersAsync(saved.Contact.Id));
        Assert.False((await StoredAsync(saved.Contact.Id)).IsLocked);
        Assert.False((await Send(new GetArrestByIdQuery(arrest)))!.StopDataMissing);
        Assert.Empty((await Send(new GetArrestsPageQuery(StopDataMissing: true))).Items);
        // It is the officer's own to work on.
        As(Officer);
        await RecordAsync(saved.Contact.Id, StopAnswers("Arrest") with { Gender = "Male" });

        var second = await ArrestAsync(suspect);
        await using (var db = CreateDb())
        {
            var place = await CreateLocationAsync("Congress Ave");
            await db.Arrests.Where(a => a.Id == second).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, place));
        }
        var draft = await FromAsync(Arrest, second, Details("Arrest"));
        Assert.Equal((FieldContactStatus.Draft, "A stop needs the vehicle and its driver."), (draft.Contact.Status, Assert.Single(draft.Missing)));
    }

    [Fact]
    public async Task An_arresting_officer_who_cannot_work_on_contacts_leaves_the_recorder_as_the_reporting_officer()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"), fromStop: true);
        UserRoles[Officer] = RoleNames.Analyst; // moved to another job since
        As(Supervisor);
        var saved = await FromAsync(Arrest, arrest, Details("Arrest") with { Vehicle = Typed, LocationId = await CreateLocationAsync() });
        Assert.Equal([(OfficerOfRecordRoles.Reporting, (Guid?)Supervisor, "Sam Sergeant")], await OfficersAsync(saved.Contact.Id));
        Assert.Equal(FieldContactStatus.Submitted, saved.Contact.Status);
    }

    [Fact]
    public async Task A_defendant_typed_without_a_name_record_is_the_driver_by_the_citations_copy()
    {
        var citation = await CitationAsync(fromStop: true);
        await Send(Versioned(new SaveCitationPageCommand(citation, null, "Speeding", new DateTime(2026, 7, 14, 22, 40, 0), null, "CT-1",
            AtTimeOfName: new NameSnapshotInput(NameTypes.Person, "Typed", "Terry"))));
        var stop = await StoredAsync((await FromAsync(Citation, citation, Details() with { LocationId = await CreateLocationAsync() })).Contact.Id);
        var driver = Assert.Single(stop.Persons);
        Assert.Equal((null, "Typed", "Terry"), (driver.NameId, driver.Snapshot!.LastOrBusinessName, driver.Snapshot.FirstName));
    }

    [Fact]
    public async Task An_arrests_stop_belongs_to_the_arresting_officers_unit_whoever_records_it()
    {
        As(Colleague);
        ActWith(null); // an administrator, who assigns others
        var (patrol, records) = (await Send(new CreateOrgUnitCommand("Patrol", null, OrgUnitKind.Unit, null, null)),
            await Send(new CreateOrgUnitCommand("Records", null, OrgUnitKind.Unit, null, null)));
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30);
        foreach (var (user, unit) in new[] { (Officer, patrol), (Supervisor, records) })
            await Send(new AssignUserCommand(user, unit, AssignmentPosition.Member, AssignmentKind.Primary, null, since, null));
        As(Officer);
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"), fromStop: true);
        As(Supervisor);
        var stop = await FromAsync(Arrest, arrest, Details("Arrest") with { Vehicle = Typed, LocationId = await CreateLocationAsync() });
        Assert.Equal(patrol, (await StoredAsync(stop.Contact.Id)).OwningUnitId);
        // The recorder's own where the record names no officer who made the stop.
        var (citation, _, _) = await CitedAsync();
        Assert.Equal(records, (await StoredAsync((await FromAsync(Citation, citation, Details())).Contact.Id)).OwningUnitId);
    }

    [Fact]
    public async Task What_the_record_does_not_say_is_asked_for()
    {
        var bare = await CitationAsync(fromStop: true);
        Assert.Equal("The citation has no place. Give the place of the stop.",
            (await RefusedAsync("field-contact.invalid", () => FromAsync(Citation, bare, Details()))).Message);
        var details = Details() with { LocationId = await CreateLocationAsync() };
        Assert.Equal("The citation names nobody yet. Add the person to it first.",
            (await RefusedAsync("field-contact.invalid", () => FromAsync(Citation, bare, details))).Message);

        var business = await CreateNameAsync("Acme Hauling", null, nameType: "Business");
        var record = await Send(new CreateCitationCommand("Overweight", new DateTime(2026, 7, 14), [], IssueTimeUnknown: true, DefendantNameId: business));
        await using var db = CreateDb();
        var id = await db.Citations.Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
        Assert.StartsWith("The time of day of the citation is not known",
            (await RefusedAsync("field-contact.invalid", () => FromAsync(Citation, id, details))).Message);
        Assert.StartsWith("The citation names a business",
            (await RefusedAsync("field-contact.invalid", () => FromAsync(Citation, id, details with { ContactedAt = ContactedAt }))).Message);
        Assert.Equal(0, await db.FieldContacts.IgnoreQueryFilters().CountAsync());

        await Assert.ThrowsAsync<ValidationException>(() => FromAsync(InvolvementOwnerTypes.Incident, Guid.NewGuid(), details));
        Assert.Equal("Citation not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => FromAsync(Citation, Guid.NewGuid(), details))).Message);
    }

    // ---- One stop, one record (D14) ----

    [Fact]
    public async Task A_second_stop_for_a_citation_is_refused_also_when_the_first_is_hidden_from_the_officer()
    {
        var (citation, _, _) = await CitedAsync();
        var first = await FromAsync(Citation, citation, Details());
        await RefusedAsync(StopRecords.ExistsCode, () => FromAsync(Citation, citation, Details()));
        var other = await DraftStopAsync(StopAnswers("Citation"));
        await RefusedAsync(StopRecords.ExistsCode, () => LinkAsync(other, Citation, citation));

        // Restricted since: the colleague is told that there is one, and neither its number nor why they cannot see it.
        As(Supervisor);
        await RestrictAsync(RestrictableRecordTypes.FieldContact, first.Contact.Id);
        As(Colleague);
        Assert.Null(await Send(new GetFieldContactByIdQuery(first.Contact.Id)));
        var refused = await RefusedAsync(StopRecords.ExistsCode, () => FromAsync(Citation, citation, Details()));
        Assert.Equal("A motor vehicle stop is already recorded for this citation. A stop is recorded once, whatever it led to.", refused.Message);
        Assert.False((await Send(new GetCitationByIdQuery(citation)))!.StopDataMissing);
        Assert.Empty((await Send(new GetCitationsPageQuery(StopDataMissing: true))).Items);
    }

    [Fact]
    public async Task A_deleted_stop_makes_room_for_another_and_is_not_restored_beside_it()
    {
        var (citation, _, _) = await CitedAsync();
        var first = await FromAsync(Citation, citation, Details());
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(first.Contact.Id, "Entered twice"));
        Assert.True((await Send(new GetCitationByIdQuery(citation)))!.StopDataMissing);
        As(Officer);
        await FromAsync(Citation, citation, Details());

        As(Supervisor);
        await RefusedAsync(StopRecords.ExistsCode, () => Send(new RestoreFieldContactCommand(first.Contact.Id)));
        Assert.True((await StoredAsync(first.Contact.Id)).IsDeleted);
    }

    [Fact]
    public async Task A_contact_that_becomes_a_stop_is_not_a_second_one_for_its_citation()
    {
        var (citation, _, _) = await CitedAsync();
        // Another kind of contact is no stop, so both may be tied to the citation.
        var detention = await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        await LinkAsync(detention.Id, Citation, citation);
        await FromAsync(Citation, citation, Details());
        await RefusedAsync(StopRecords.ExistsCode, async () => await SaveAsync(detention.Id, await StopEntryAsync()));
        Assert.Equal(FieldContactKind.Detention, (await StoredAsync(detention.Id)).Kind);
    }

    [Fact]
    public async Task A_contact_does_not_become_a_stop_nor_a_deleted_one_come_back_on_a_citation_that_says_it_came_from_none()
    {
        var no = await CitationAsync(fromStop: false);
        var detention = await CreateAsync(await EntryAsync(FieldContactKind.Detention, Basis));
        await LinkAsync(detention.Id, Citation, no);
        await RefusedAsync(StopRecords.AnswerCode, async () => await SaveAsync(detention.Id, await StopEntryAsync()));

        // Answered "no" while its stop is deleted, which it may be.
        var (citation, _, _) = await CitedAsync();
        var stop = (await FromAsync(Citation, citation, Details())).Contact.Id;
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(stop, "Another car"));
        As(Officer);
        await AnswerAsync(citation, false);
        As(Supervisor);
        await RefusedAsync(StopRecords.AnswerCode, () => Send(new RestoreFieldContactCommand(stop)));
        As(Officer);
        await AnswerAsync(citation, true);
        As(Supervisor);
        await Send(new RestoreFieldContactCommand(stop));
        Assert.False((await StoredAsync(stop)).IsDeleted);
    }

    [Fact]
    public async Task One_stop_is_tied_by_its_number_to_the_arrest_too_when_its_result_includes_one()
    {
        var (citation, defendant, _) = await CitedAsync();
        var arrest = await ArrestAsync(defendant, fromStop: true);
        var cited = await FromAsync(Citation, citation, Details());
        var number = cited.Contact.RecordNumber;

        var refused = await RefusedAsync(FieldContact.StopResultCode, () => Send(new LinkStopContactCommand(Arrest, arrest, number)));
        Assert.Contains("\"Citation\"", refused.Message);
        await RecordAsync(cited.Contact.Id, StopAnswers("CitationAndArrest"));
        // No lock of the user's: they are on the arrest's screen.
        var linked = await Send(new LinkStopContactCommand(Arrest, arrest, number));
        Assert.Equal((cited.Contact.Id, 0), (linked.Contact.Id, linked.Missing.Count));
        // Again changes nothing.
        Assert.Equal(linked.Contact.Version, (await Send(new LinkStopContactCommand(Arrest, arrest, number))).Contact.Version);
        var stored = await StoredAsync(cited.Contact.Id);
        Assert.Equal((2, false), (stored.Links.Count, stored.IsLocked));
        Assert.False((await Send(new GetArrestByIdQuery(arrest)))!.StopDataMissing);
        await RefusedAsync(FieldContact.StopResultCode, () => RecordAsync(cited.Contact.Id, StopAnswers("Arrest")));

        // A number that is no stop's, and one the user cannot see, are not there.
        var talk = await CreateAsync();
        var passenger = await CitationAsync(fromStop: true);
        Assert.Contains("is not a motor vehicle stop",
            (await RefusedAsync("field-contact.invalid", () => Send(new LinkStopContactCommand(Citation, passenger, talk.RecordNumber)))).Message);
        As(Supervisor);
        await RestrictAsync(RestrictableRecordTypes.FieldContact, cited.Contact.Id);
        As(Colleague);
        await NotFoundAsync(() => Send(new LinkStopContactCommand(Citation, passenger, number)));
        await NotFoundAsync(() => Send(new LinkStopContactCommand(Citation, passenger, 999_999)));
    }

    [Fact]
    public async Task A_stop_open_with_someone_else_is_not_tied_and_one_under_the_users_own_lock_stays_locked()
    {
        var stop = await DraftStopAsync(StopAnswers("Citation"));
        var number = (await StoredAsync(stop)).RecordNumber;
        var citation = await CitationAsync(fromStop: true);
        As(Supervisor);
        await Send(new AcquireFieldContactLockCommand(stop));
        As(Officer);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new LinkStopContactCommand(Citation, citation, number)));
        Assert.Empty((await StoredAsync(stop)).Links);
        As(Supervisor);
        await Send(new ReleaseFieldContactLockCommand(stop));

        As(Officer);
        await Send(new AcquireFieldContactLockCommand(stop));
        await Send(new LinkStopContactCommand(Citation, citation, number));
        Assert.Equal((1, true), ((await StoredAsync(stop)).Links.Count, (await StoredAsync(stop)).IsLocked));
        // A colleague's stop is not theirs to tie.
        await Send(new ReleaseFieldContactLockCommand(stop));
        var passenger = await CitationAsync();
        As(Colleague);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkStopContactCommand(Citation, passenger, number)));
    }

    // ---- "From a motor vehicle stop" (A4) ----

    [Fact]
    public async Task The_answer_and_the_stop_agree()
    {
        var no = await CitationAsync(fromStop: false);
        var place = await CreateLocationAsync();
        Assert.StartsWith("This citation says it did not come from a motor vehicle stop",
            (await RefusedAsync(StopRecords.AnswerCode, () => FromAsync(Citation, no, Details() with { LocationId = place }))).Message);
        var stop = await DraftStopAsync(StopAnswers("Citation"));
        await RefusedAsync(StopRecords.AnswerCode, () => LinkAsync(stop, Citation, no));

        // Corrected, it takes the stop, and then cannot go back to "no". A client that does not send the answer leaves it.
        await AnswerAsync(no, true);
        await LinkAsync(stop, Citation, no);
        await RefusedAsync(StopRecords.AnswerCode, () => AnswerAsync(no, false));
        await AnswerAsync(no, null);
        Assert.True((await Send(new GetCitationByIdQuery(no)))!.FromMotorVehicleStop);
        await UnlinkAsync(stop, Citation, no);
        await AnswerAsync(no, false);

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.AggregateId == no && a.EventType.Contains("MotorVehicleStop")).OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal((AuditSubjects.Citation, AgencyA), (r.RecordType, r.AgencyId!.Value)));
    }

    [Fact]
    public async Task Answering_it_on_an_issued_citation_corrects_nothing_the_defendant_holds()
    {
        var citation = await CitationAsync();
        await AnswerAsync(citation, null);
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsIssued, true));
        await Send(new AcquireCitationLockCommand(citation));
        SaveCitationPageCommand Save(string description, bool? fromStop) => new(citation, null, description, new DateTime(2026, 7, 14, 22, 40, 0), null, "CT-1",
            CorrectionReason: "Asked later", FromMotorVehicleStop: fromStop);
        await Send(Versioned(Save("Speeding", true)));
        Assert.True((await Send(new GetCitationByIdQuery(citation)))!.FromMotorVehicleStop);
        Assert.Empty((await Send(new GetCitationCorrectionsQuery(citation)))!);
        await Send(Versioned(Save("Speeding in a school zone", null)));
        Assert.Single((await Send(new GetCitationCorrectionsQuery(citation)))!);
    }

    [Fact]
    public async Task An_unanswered_record_misses_nothing_and_may_still_have_its_stop_recorded()
    {
        var (citation, _, _) = await CitedAsync(fromStop: null);
        await SetAsync(ConfigurationKeys.CitationIssueRequiredFields, CitationIssueRequirements.StopData);
        var before = (await Send(new GetCitationByIdQuery(citation)))!;
        Assert.Equal((null, false), (before.FromMotorVehicleStop, before.StopDataMissing));
        async Task<bool> AsksAsync() => (await Send(new GetCitationIssueProblemsQuery(citation)))!.Any(p => p.Code == CitationIssueRequirements.StopData);
        Assert.True(await AsksAsync());
        // Recording the stop does not answer for the officer, and the requirement is the answer and the stop's data (A4).
        await FromAsync(Citation, citation, Details());
        Assert.True(await AsksAsync());
        await AnswerAsync(citation, true);
        Assert.False(await AsksAsync());

        // "No" answers the requirement as well.
        var (other, _, _) = await CitedAsync(fromStop: false);
        Assert.DoesNotContain((await Send(new GetCitationIssueProblemsQuery(other)))!, p => p.Code == CitationIssueRequirements.StopData);
    }

    [Fact]
    public async Task An_arrests_answer_is_saved_on_its_page_and_its_audit_row()
    {
        var name = await CreateNameAsync("Sample", "Jordan");
        var arrest = await ArrestAsync(name);
        Arrest stored;
        await using (var db = CreateDb())
            stored = await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest);
        await Send(new Modules.Records.Application.Arrests.Commands.AcquireArrestLock.AcquireArrestLockCommand(arrest));
        Task PageAsync(bool? answer) => Send(Versioned(new SaveArrestPageCommand(
            arrest, name, stored.ArrestedAt, stored.ArrestTypeId, stored.ArrestNum ?? string.Empty, FromMotorVehicleStop: answer)));
        await PageAsync(true);
        await PageAsync(null);
        var shown = (await Send(new GetArrestByIdQuery(arrest)))!;
        Assert.Equal((true, true), (shown.FromMotorVehicleStop, shown.StopDataMissing));
        await using var read = CreateDb();
        Assert.Single(await read.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == arrest && a.EventType.Contains("MotorVehicleStop")).ToListAsync());
    }

    [Fact]
    public async Task With_the_module_off_nothing_is_said_to_be_missing()
    {
        var (citation, _, _) = await CitedAsync();
        ActWith(null);
        await SetAsync(ConfigurationKeys.CitationIssueRequiredFields, CitationIssueRequirements.StopData);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.FieldContacts, Enabled: false, ExpectedVersion: 0));
        As(Officer);
        Assert.False((await Send(new GetCitationByIdQuery(citation)))!.StopDataMissing);
        Assert.Empty((await Send(new GetCitationsPageQuery(StopDataMissing: true))).Items);
        Assert.DoesNotContain((await Send(new GetCitationIssueProblemsQuery(citation)))!, p => p.Code == CitationIssueRequirements.StopData);
    }

    // ---- Restrictions (A9) ----

    [Fact]
    public async Task A_stop_from_a_restricted_citation_is_restricted_from_its_first_save()
    {
        var (citation, _, _) = await CitedAsync();
        As(Supervisor);
        await RestrictAsync(RestrictableRecordTypes.Citation, citation);
        As(Colleague);
        Assert.Equal("Citation not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => FromAsync(Citation, citation, Details()))).Message);

        As(Officer);
        var stop = (await FromAsync(Citation, citation, Details())).Contact.Id;
        Assert.Equal(RecordRestrictions.Sensitive, await FlagsAsync(stop));
        Assert.NotNull(await Send(new GetFieldContactByIdQuery(stop)));
        As(Colleague);
        Assert.Null(await Send(new GetFieldContactByIdQuery(stop)));

        // A juvenile driver needs nothing copied: the stop is a juvenile's by its own people.
        As(Officer);
        var child = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 1, 1));
        var arrest = await ArrestAsync(child, fromStop: true);
        var juvenile = await FromAsync(Arrest, arrest, Details("Arrest") with { Vehicle = Typed, LocationId = await CreateLocationAsync() });
        Assert.True((await FlagsAsync(juvenile.Contact.Id)).HasFlag(RecordRestrictions.Juvenile));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stop_is_a_juveniles_when_only_the_records_copy_or_only_the_name_record_says_the_driver_is_a_child(bool ageOnTheCopy)
    {
        var child = await CreateNameAsync("Young", "Sam", dob: new DateTime(2012, 1, 1));
        var arrest = await ArrestAsync(child, fromStop: true);
        await using (var db = CreateDb())
        {
            if (ageOnTheCopy)
                await db.Names.Where(n => n.Id == child).ExecuteUpdateAsync(s => s.SetProperty(n => n.DateOfBirth, (DateTime?)null));
            else
                await db.ArrestNameSnapshots.Where(n => n.ArrestId == arrest).ExecuteUpdateAsync(s => s.SetProperty(n => n.DateOfBirth, (DateTime?)null));
        }
        var place = await CreateLocationAsync();
        // Also when the user does not read the name index: the stop then names someone who is not shown to them.
        if (!ageOnTheCopy)
            ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer).Except([Permissions.NameRead])));
        var stop = (await FromAsync(Arrest, arrest, Details("Arrest") with { Vehicle = Typed, LocationId = place })).Contact.Id;

        Assert.True((await FlagsAsync(stop)).HasFlag(RecordRestrictions.Juvenile));
        var driver = Assert.Single((await StoredAsync(stop)).Persons);
        Assert.Equal((child, "Young"), (driver.NameId!.Value, driver.Snapshot!.LastOrBusinessName));
        var shown = Assert.Single((await Send(new GetFieldContactByIdQuery(stop)))!.Persons);
        Assert.Equal(ageOnTheCopy ? (child, false) : ((Guid?)null, true), (shown.NameId, shown.NameHidden));
    }

    [Fact]
    public async Task Tying_a_stop_to_a_citation_is_no_part_in_the_citation_that_outlives_its_later_restriction()
    {
        var (citation, _, _) = await CitedAsync(fromStop: null);
        As(Colleague);
        var stop = await DraftStopAsync();
        await RecordAsync(stop, StopAnswers("Citation"));
        await LinkAsync(stop, Citation, citation);
        await UnlinkAsync(stop, Citation, citation);
        Assert.NotNull(await Send(new GetCitationByIdQuery(citation)));

        As(Supervisor);
        await RestrictAsync(RestrictableRecordTypes.Citation, citation);
        As(Colleague);
        Assert.Null(await Send(new GetCitationByIdQuery(citation)));
        // The officer who wrote it still sees it.
        As(Officer);
        Assert.NotNull(await Send(new GetCitationByIdQuery(citation)));
    }

    [Fact]
    public async Task What_a_draft_is_missing_does_not_say_that_a_hidden_citation_is_linked()
    {
        const string Asked = "Give the legal basis for the stop, or link the citation it led to.";
        var (citation, _, _) = await CitedAsync();
        As(Colleague);
        var stop = await DraftStopAsync(StopAnswers("Citation"), basis: null);
        async Task<(int Links, bool Asks)> ShownAsync()
        {
            var shown = (await Send(new GetFieldContactByIdQuery(stop)))!;
            return (shown.Links.Count, shown.Missing.Contains(Asked));
        }
        Assert.Equal((0, true), await ShownAsync());
        await LinkAsync(stop, Citation, citation);
        Assert.Equal((1, false), await ShownAsync());

        As(Supervisor);
        await RestrictAsync(RestrictableRecordTypes.Citation, citation);
        As(Colleague);
        Assert.Equal((0, true), await ShownAsync());
        // It counts all the same.
        Assert.Equal(FieldContactStatus.Submitted, (await SubmitAsync(stop)).Status);
    }

    [Fact]
    public async Task Nobody_who_may_not_write_contacts_records_a_stop()
    {
        var (citation, _, _) = await CitedAsync();
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer).Except([Permissions.FieldContactWrite])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FromAsync(Citation, citation, Details()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkStopContactCommand(Citation, citation, 1)));
        // Nor one who may not open the citation: it is not there.
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer).Except([Permissions.CitationRead])));
        Assert.Equal("Citation not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => FromAsync(Citation, citation, Details()))).Message);
    }

    [Fact]
    public async Task A_deleted_citation_says_nothing_against_the_stops_result()
    {
        var (citation, _, _) = await CitedAsync();
        var stop = (await FromAsync(Citation, citation, Details())).Contact.Id;
        await RefusedAsync(FieldContact.StopResultCode, () => RecordAsync(stop, StopAnswers()));
        await DeleteCitationAsync(citation);
        await RecordAsync(stop, StopAnswers());
        Assert.Equal((FieldContactStatus.Submitted, "VerbalWarning"), ((await StoredAsync(stop)).ContactStatus, (await StoredAsync(stop)).StopData!.Result));
    }

    [Fact]
    public async Task A_deleted_record_gets_no_stop_also_from_a_user_who_may_see_it()
    {
        var stop = await DraftStopAsync();
        var number = (await StoredAsync(stop)).RecordNumber;
        var (citation, defendant, _) = await CitedAsync();
        var arrest = await ArrestAsync(defendant);
        await using (var db = CreateDb())
        {
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
            await db.Arrests.Where(a => a.Id == arrest).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        }
        foreach (var user in new[] { Officer, Supervisor })
        {
            As(user);
            foreach (var (type, id) in new[] { (Citation, citation), (Arrest, arrest) })
            {
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => FromAsync(type, id, Details()));
                Assert.Equal($"{type} not found.", refused.Message);
                refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new LinkStopContactCommand(type, id, number)));
                Assert.Equal($"{type} not found.", refused.Message);
            }
        }
        Assert.Empty((await StoredAsync(stop)).Links);
    }

    [Fact]
    public async Task A_result_kept_from_texas_refuses_no_link_in_a_state_that_asks_for_none()
    {
        // From the citation's page by the stop's number, and from the contact's own page: two requests, one answer.
        var (stop, other) = (await DraftStopAsync(), await DraftStopAsync());
        var ((citation, _, _), (second, _, _)) = (await CitedAsync(), await CitedAsync());
        var number = (await StoredAsync(stop)).RecordNumber;
        await RefusedAsync(FieldContact.StopResultCode, () => Send(new LinkStopContactCommand(Citation, citation, number)));
        await RefusedAsync(FieldContact.StopResultCode, () => LinkAsync(other, Citation, second));
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await Send(new LinkStopContactCommand(Citation, citation, number));
        await LinkAsync(other, Citation, second);
        Assert.Equal(citation, Assert.Single((await StoredAsync(stop)).Links).RecordId);
        Assert.Equal(second, Assert.Single((await StoredAsync(other)).Links).RecordId);
    }

    [Fact]
    public async Task A_stops_requests_say_nothing_of_the_driver_when_written_to_a_log()
    {
        var (citation, _, _) = await CitedAsync();
        var said = new object[]
        {
            new RecordStopDataCommand(citation, StopAnswers("Arrest"), "Wrong race"), new RecordStopContactCommand(Citation, citation, Details("Arrest")),
            StopAnswers("Arrest"), Details("Arrest"),
        };
        foreach (var text in said.Select(o => o.ToString()!))
            foreach (var answer in new[] { "White", "Female", "Failure", "Wrong", "red light" })
                Assert.DoesNotContain(answer, text, StringComparison.Ordinal);
        Assert.NotEqual("{}", JsonSerializer.Serialize(StopAnswers()));
    }
}

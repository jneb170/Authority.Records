using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Incidents.Officers;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Writing a field contact through the real pipeline on SQLite (roadmap 1.17, PR 4a): entering a draft, submitting it,
/// reviewing and returning it, who may change it when, its officers, its people and vehicles, its ties to reports, deleting it,
/// its lock, and what reaches the audit trail. Name merges are <see cref="FieldContactNameMergeFlowTests"/>'s.
/// </summary>
public sealed class FieldContactFlowTests : FieldContactHarness
{
    // ---- What a form offers ----

    [Fact]
    public async Task The_form_offers_the_agencys_lists_and_says_what_each_kind_asks_for()
    {
        var options = await OptionsAsync();

        Assert.NotEmpty(options.Reasons);
        Assert.Equal(Enum.GetValues<FieldContactKind>(), options.Kinds.Select(k => k.Value));
        Assert.Equal([FieldContactKind.Detention, FieldContactKind.MotorVehicleStop], options.Kinds.Where(k => k.NeedsLegalBasis).Select(k => k.Value));
        Assert.Equal([FieldContactKind.Detention], options.Kinds.Where(k => k.GoesToReview).Select(k => k.Value));
        Assert.Equal(Enum.GetValues<FieldContactPersonRole>(), options.PersonRoles.Select(r => r.Value));
        Assert.Equal([FieldContactActions.Frisk, FieldContactActions.SearchPerson, FieldContactActions.SearchVehicle],
            options.Actions.Where(a => a.NeedsBasis).Select(a => a.Value).Order(StringComparer.Ordinal));

        await SetAsync(ConfigurationKeys.FieldContactBasisRequiredKinds, "Consensual");
        await SetAsync(ConfigurationKeys.FieldContactReview, FieldContactReviewModes.AllContacts);
        options = await Send(new GetFieldContactOptionsQuery());
        Assert.DoesNotContain(options.Kinds, k => k.NeedsLegalBasis != (k.Value != FieldContactKind.Observation));
        Assert.All(options.Kinds, k => Assert.True(k.GoesToReview));
    }

    [Fact]
    public async Task The_officers_offered_are_the_agencys_and_only_a_writer_may_report()
    {
        var choices = await Send(new GetFieldContactOfficerChoicesQuery());

        Assert.Equal(["Ann Analyst", "Lee Lieutenant", "Olga Officer", "Oscar Officer", "Sam Sergeant"], choices.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.False(choices.Single(c => c.UserId == Analyst).CanReport);
        Assert.True(choices.Single(c => c.UserId == Colleague).CanReport);
    }

    // ---- Entering and submitting (acceptance criterion 1) ----

    [Fact]
    public async Task A_detention_is_kept_as_a_draft_and_refused_at_submission_without_a_reason_or_its_basis()
    {
        var entry = await EntryAsync(FieldContactKind.Detention);
        var refused = await Assert.ThrowsAsync<ValidationException>(() => CreateAsync(entry with { ReasonId = null }));
        Assert.Contains(refused.Errors, e => e.ErrorMessage == "The reason for the contact is required.");

        var draft = await CreateAsync(entry);
        Assert.True(draft.RecordNumber > 0);
        Assert.Equal((FieldContactStatus.Draft, false, false), (draft.Status, draft.IsReviewed, draft.AwaitsReview));
        var stored = await StoredAsync(draft.Id);
        Assert.Equal((JurisdictionId, AgencyA, Officer), (stored.JurisdictionId, stored.AgencyId, stored.CreatedBy));
        Assert.Equal((ContactedAt.UtcDateTime, (short)-300, "America/Chicago"),
            (stored.ContactedAtUtc, stored.ContactedAtOffsetMinutes, stored.TimeZoneId));

        await RefusedAsync(FieldContact.IncompleteCode,
            () => WithLockAsync(draft.Id, () => Send(new SubmitFieldContactCommand(draft.Id))));

        await SaveAsync(draft.Id, await AsItIsAsync(draft.Id) with { LegalBasis = Basis });
        var submitted = await WithLockAsync(draft.Id, () => Send(new SubmitFieldContactCommand(draft.Id)));
        Assert.Equal((FieldContactStatus.Submitted, false, true), (submitted.Status, submitted.IsReviewed, submitted.AwaitsReview));
        stored = await StoredAsync(draft.Id);
        Assert.Equal(Officer, stored.SubmittedByUserId);
    }

    [Fact]
    public async Task A_stop_needs_its_vehicle_its_driver_and_a_basis_for_a_frisk_before_it_is_submitted()
    {
        var frisk = await ActionAsync(FieldContactActions.Frisk);
        var entry = await EntryAsync(FieldContactKind.MotorVehicleStop) with { Actions = [new(frisk)] };
        var stop = await CreateAsync(entry);

        var refused = await RefusedAsync(FieldContact.IncompleteCode, () => WithLockAsync(stop.Id, () => Send(new SubmitFieldContactCommand(stop.Id))));
        Assert.Equal("Give the legal basis for the stop, or link the citation it led to. A stop needs the vehicle and its driver. "
            + "Give the basis for each frisk and search.", refused.Message);

        await SaveAsync(stop.Id, entry with
        {
            LegalBasis = "Ran the red light", Actions = [new(frisk, "Bulge at the waistband")],
            Vehicles = [new() { PlateNumber = "abc 1234", PlateStateCode = "TX" }],
            Persons = [Described(role: FieldContactPersonRole.Driver) with { VehicleNumber = 1 }],
        });
        var submitted = await WithLockAsync(stop.Id, () => Send(new SubmitFieldContactCommand(stop.Id)));
        // An ordinary stop does not wait for a reviewer by default (ruling 8).
        Assert.Equal((FieldContactStatus.Submitted, false), (submitted.Status, submitted.AwaitsReview));
        Assert.Equal("ABC1234", Assert.Single((await StoredAsync(stop.Id)).Vehicles).PlateNumber);
    }

    [Fact]
    public async Task Only_the_agencys_own_choices_are_taken_and_a_retired_one_is_kept_where_it_was_chosen()
    {
        var entry = await EntryAsync();
        var action = await ActionAsync(FieldContactActions.Frisk);
        await RefusedAsync("field-contact.invalid", () => CreateAsync(entry with { ReasonId = Guid.NewGuid() }));
        await RefusedAsync("field-contact.invalid", () => CreateAsync(entry with { ReasonId = action }));
        await RefusedAsync("field-contact.invalid", () => CreateAsync(entry with { Actions = [new(entry.ReasonId!.Value)] }));
        var chosen = await CreateAsync(entry);

        await using (var db = CreateDb())
        {
            (await db.PicklistItems.SingleAsync(p => p.Id == entry.ReasonId)).Deactivate();
            await db.SaveChangesAsync();
        }
        Assert.Contains("no longer offered", (await RefusedAsync("field-contact.invalid", () => CreateAsync(entry))).Message);
        await SaveAsync(chosen.Id, await AsItIsAsync(chosen.Id) with { Narrative = "Spoke for ten minutes." });
        Assert.Equal((entry.ReasonId, "Spoke for ten minutes."), ((await StoredAsync(chosen.Id)).ReasonId, (await StoredAsync(chosen.Id)).Narrative));
    }

    // ---- Whose it is to change (D10) ----

    [Fact]
    public async Task Another_officer_cannot_change_a_draft_and_a_reviewer_can()
    {
        var draft = await CreateAsync();
        var entry = await AsItIsAsync(draft.Id) with { Narrative = "Changed" };

        As(Colleague);
        // They may not even hold its lock, so they cannot keep its officer out of it.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireFieldContactLockCommand(draft.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateFieldContactCommand(draft.Id, entry)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SubmitFieldContactCommand(draft.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReviewFieldContactCommand(draft.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SoftDeleteFieldContactCommand(draft.Id, "Mine")));
        As(Analyst);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireFieldContactLockCommand(draft.Id)));

        As(Supervisor);
        await SaveAsync(draft.Id, entry);
        Assert.Equal("Changed", (await StoredAsync(draft.Id)).Narrative);
    }

    [Fact]
    public async Task A_submitted_contact_is_its_officers_until_it_is_reviewed_and_then_a_reviewers_with_a_reason()
    {
        var contact = await SubmittedAsync();
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Narrative = "Added after submitting" });

        // A reviewer answers it, and does not rewrite it over its officer's head.
        As(Supervisor);
        var entry = await AsItIsAsync(contact.Id) with { Narrative = "Rewritten" };
        await RefusedAsync(FieldContact.StatusCode, () => SaveAsync(contact.Id, entry, "Clearer"));

        var reviewed = await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)));
        Assert.Equal((FieldContactStatus.Submitted, true, false), (reviewed.Status, reviewed.IsReviewed, reviewed.AwaitsReview));

        As(Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireFieldContactLockCommand(contact.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateFieldContactCommand(contact.Id, entry, "Clearer")));

        As(SecondSupervisor);
        await RefusedAsync(FieldContact.ReasonRequiredCode, () => SaveAsync(contact.Id, entry));
        await RefusedAsync(FieldContact.ReasonRequiredCode, () => SaveAsync(contact.Id, entry, "   "));
        await SaveAsync(contact.Id, entry, "The officer has left the agency");
        var stored = await StoredAsync(contact.Id);
        Assert.Equal(("Rewritten", Supervisor), (stored.Narrative, stored.ReviewedByUserId!.Value));

        var row = (await ChangeRowsAsync(contact.Id)).Last();
        Assert.Equal("Field contact updated: narrative.", row.Message);
        Assert.Contains("The officer has left the agency", row.Payload);
        Assert.DoesNotContain("Rewritten", row.Payload);
    }

    [Fact]
    public async Task A_returned_contact_is_its_officers_draft_again_with_the_reason()
    {
        var contact = await SubmittedAsync();

        As(Colleague);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReturnFieldContactCommand(contact.Id, "Which corner?")));
        As(Supervisor);
        await Assert.ThrowsAsync<ValidationException>(() => WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, " "))));
        var returned = await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Which corner?")));
        Assert.Equal(FieldContactStatus.Draft, returned.Status);
        Assert.Equal("Which corner?", (await StoredAsync(contact.Id)).ReturnReason);

        As(Officer);
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { LocationDetail = "Northeast corner" });
        Assert.Equal(FieldContactStatus.Submitted, (await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)))).Status);
        Assert.Equal([
            "Field contact created.", "Field contact submitted.", "Field contact returned to its officer.",
            "Field contact updated: place.", "Field contact submitted.",
        ], (await ChangeRowsAsync(contact.Id)).Select(r => r.Message));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(ReportApprovalModes.SelfApproval, true)]
    public async Task A_reviewer_does_not_review_their_own_contact_unless_the_agency_lets_authors_approve_their_own(string? mode, bool allowed)
    {
        if (mode is not null)
            await SetAsync(ConfigurationKeys.ReportApprovalMode, mode);
        As(Supervisor);
        var contact = await CreateAsync();
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));

        if (allowed)
            Assert.True((await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)))).IsReviewed);
        else
            await RefusedAsync(FieldContactReviewHandlers.OwnContactCode,
                () => WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id))));
    }

    /// <summary>
    /// One reviewer does not write a contact and pass it alone: whoever submits another officer's draft does not review it. The
    /// reviewer who only corrected the draft does, once its officer submitted it.
    /// </summary>
    [Fact]
    public async Task Whoever_submits_a_contact_for_its_officer_does_not_review_it()
    {
        var contact = await CreateAsync();
        As(Supervisor);
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Narrative = "Rewritten" });
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
        await RefusedAsync(FieldContactReviewHandlers.OwnContactCode,
            () => WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id))));

        As(SecondSupervisor);
        Assert.True((await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)))).IsReviewed);

        As(Officer);
        var corrected = await CreateAsync();
        As(Supervisor);
        await SaveAsync(corrected.Id, await AsItIsAsync(corrected.Id) with { Narrative = "Corrected" });
        As(Officer);
        await WithLockAsync(corrected.Id, () => Send(new SubmitFieldContactCommand(corrected.Id)));
        As(Supervisor);
        Assert.True((await WithLockAsync(corrected.Id, () => Send(new ReviewFieldContactCommand(corrected.Id)))).IsReviewed);
    }

    [Fact]
    public async Task A_reviewer_who_is_the_officer_of_a_submitted_contact_cannot_change_it_hand_it_over_and_review_it()
    {
        var contact = await CreateAsync();
        As(Supervisor);
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Officers = [Reporting(Supervisor)] });
        As(Officer);
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));

        // Their own contact now, so they may change it, and naming who was with them is no handing over.
        As(Supervisor);
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with
        {
            Narrative = "Rewritten", Officers = [Reporting(Supervisor), Assisting(Colleague)],
        });
        await RefusedAsync(FieldContact.StatusCode, async () =>
            await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Officers = [Reporting(Officer)] }));
        Assert.Equal(Supervisor, (await OfficersAsync(contact.Id))[0].UserId);
        await RefusedAsync(FieldContactReviewHandlers.OwnContactCode,
            () => WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id))));

        // Returned first it is handed over, and who submits it answers for what it says.
        await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Yours again")));
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Officers = [Reporting(Officer)] });
        As(Officer);
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
        As(Supervisor);
        Assert.True((await WithLockAsync(contact.Id, () => Send(new ReviewFieldContactCommand(contact.Id)))).IsReviewed);

        // Reviewed, another reviewer has answered for it: a reviewer names another with a reason.
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Officers = [Reporting(Colleague)] }, "He made the stop");
        Assert.Equal(Colleague, (await OfficersAsync(contact.Id))[0].UserId);
    }

    [Fact]
    public async Task A_reviewer_of_their_unit_only_does_not_reach_another_units_contact()
    {
        var draft = await CreateAsync();
        ActAs(SecondSupervisor, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Supervisor),
            new Dictionary<string, PermissionScope> { [Permissions.FieldContactReview] = PermissionScope.Own });

        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ReturnFieldContactCommand(draft.Id, "Not mine")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireFieldContactLockCommand(draft.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateFieldContactCommand(draft.Id, new() { Kind = FieldContactKind.Consensual,
            ReasonId = Guid.NewGuid(), ContactedAt = ContactedAt, LocationId = Guid.NewGuid(), Persons = [Described()] })));
    }

    [Fact]
    public async Task A_change_needs_the_lock_and_the_version_it_began_from()
    {
        var draft = await CreateAsync();
        var entry = await AsItIsAsync(draft.Id) with { Narrative = "One" };
        await RefusedAsync("record.lock.required", () => Send(new UpdateFieldContactCommand(draft.Id, entry)));

        var saved = await WithLockAsync(draft.Id, () => Send(new UpdateFieldContactCommand(draft.Id, entry, null, draft.Version)));
        Assert.NotEqual(draft.Version, saved.Version);
        await Assert.ThrowsAnyAsync<Exception>(() => WithLockAsync(draft.Id,
            () => Send(new UpdateFieldContactCommand(draft.Id, entry with { Narrative = "Two" }, null, draft.Version))));
        await Assert.ThrowsAnyAsync<Exception>(() => WithLockAsync(draft.Id, () => Send(new SubmitFieldContactCommand(draft.Id, draft.Version))));
        Assert.Equal("One", (await StoredAsync(draft.Id)).Narrative);

        // A change of nothing but a line, an action or a person is a new version too, and none at all is not.
        var frisk = await ActionAsync(FieldContactActions.Frisk);
        var lines = await WithLockAsync(draft.Id, async () => await Send(new UpdateFieldContactCommand(draft.Id, await AsItIsAsync(draft.Id) with { Actions = [new(frisk, "Bulge")] })));
        Assert.NotEqual(saved.Version, lines.Version);
        Assert.Equal(lines.Version, (await SaveAsync(draft.Id, await AsItIsAsync(draft.Id))).Version);
        Assert.Equal(["Field contact updated: narrative.", "Field contact updated: actions."],
            (await ChangeRowsAsync(draft.Id)).Skip(1).Select(r => r.Message));
    }

    // ---- Who sees it ----

    [Fact]
    public async Task Another_agency_and_a_reader_kept_out_of_it_are_told_there_is_no_such_contact()
    {
        var child = await CreateNameAsync("Young", "Sam", dob: DateTime.UtcNow.Date.AddYears(-15));
        var contact = await CreateAsync(Named(child));
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));
        var entry = await AsItIsAsync(contact.Id);

        Func<Task>[] writes =
        [
            () => Send(new UpdateFieldContactCommand(contact.Id, entry)), () => Send(new SubmitFieldContactCommand(contact.Id)),
            () => Send(new LinkFieldContactCommand(contact.Id, InvolvementOwnerTypes.Arrest, Guid.NewGuid())),
            () => Send(new UnlinkFieldContactCommand(contact.Id, InvolvementOwnerTypes.Arrest, Guid.NewGuid())),
            () => Send(new AcquireFieldContactLockCommand(contact.Id)),
        ];
        As(Colleague);
        foreach (var write in writes)
            await NotFoundAsync(write);
        Assert.Null(await Send(new GetFieldContactLockQuery(contact.Id)));

        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Admin);
        foreach (var write in writes.Concat([
                     () => Send(new ReviewFieldContactCommand(contact.Id)), () => Send(new ReturnFieldContactCommand(contact.Id, "Why")),
                     () => Send(new SoftDeleteFieldContactCommand(contact.Id, "Why")), () => Send(new RestoreFieldContactCommand(contact.Id)),
                 ]))
            await NotFoundAsync(write);
        Assert.Null(await Send(new GetFieldContactLockQuery(contact.Id)));
    }

    [Fact]
    public async Task With_the_module_off_nothing_is_written()
    {
        var entry = await EntryAsync();
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer).Where(p => ModuleCatalog.ForPermission(p)?.Key != "field-contacts")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CreateAsync(entry));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetFieldContactOptionsQuery()));
    }

    // ---- Its people, vehicles and place ----

    [Fact]
    public async Task A_person_and_a_vehicle_are_copied_when_named_and_the_copy_stays_when_the_record_changes()
    {
        var name = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1990, 5, 20));
        var contact = await CreateAsync(Named(name));
        var line = Assert.Single((await PersonsAsync(contact.Id)));
        Assert.Equal((name, "Sample", "Jordan"), (line.NameId!.Value, line.Snapshot!.LastOrBusinessName, line.Snapshot.FirstName));

        await using (var db = CreateDb())
        {
            var stored = await db.Names.SingleAsync(n => n.Id == name);
            await db.Names.Where(n => n.Id == name).ExecuteUpdateAsync(s => s.SetProperty(n => n.FirstName, "Renamed"));
        }

        // Saved again without its line's id, it is the same line by its record, with the copy it had.
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Persons = [Named(name) with { DescriptionAtTime = "Red cap" }, Described()] });
        var kept = (await PersonsAsync(contact.Id));
        Assert.Equal((line.Id, "Jordan", "Red cap"), (kept[0].Id, kept[0].Snapshot!.FirstName, kept[0].DescriptionAtTime));

        // Taken off and put on again, it is copied anew.
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Persons = [Described()] });
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Persons = [Named(name)] });
        Assert.Equal("Renamed", Assert.Single((await PersonsAsync(contact.Id))).Snapshot!.FirstName);
    }

    [Fact]
    public async Task What_the_officer_may_not_look_up_is_kept_on_the_contact_and_not_added_to_it()
    {
        var name = await CreateNameAsync("Sample", "Jordan");
        var vehicle = await VehicleAsync();
        var entry = await EntryAsync(persons: Named(name)) with { Vehicles = [new() { VehicleId = vehicle }] };
        var contact = await CreateAsync(entry);
        var before = await StoredAsync(contact.Id);

        // The same officer without the indexes: the form shows them no name, vehicle or place, and sends none.
        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer)
            .Except([Permissions.NameRead, Permissions.VehicleRead, Permissions.LocationRead])));
        var blank = await AsItIsAsync(contact.Id);
        blank = blank with
        {
            LocationId = null, Narrative = "Changed",
            Persons = [blank.Persons[0] with { NameId = null }], Vehicles = [blank.Vehicles[0] with { VehicleId = null }],
        };
        await SaveAsync(contact.Id, blank);
        var after = await StoredAsync(contact.Id);
        Assert.Equal(("Changed", before.LocationId), (after.Narrative, after.LocationId));
        Assert.Equal((Assert.Single(before.Persons).Id, name), (Assert.Single(after.Persons).Id, after.Persons[0].NameId!.Value));
        Assert.Equal((before.Vehicles[0].Id, vehicle), (after.Vehicles[0].Id, after.Vehicles[0].VehicleId!.Value));

        // Nor may they put one on.
        foreach (var guess in new[]
                 {
                     blank with { Persons = [Named(Guid.NewGuid())] }, blank with { Vehicles = [new() { VehicleId = Guid.NewGuid() }] },
                     blank with { LocationId = Guid.NewGuid() },
                 })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SaveAsync(contact.Id, guess));

        // Shown them, leaving one out takes it away.
        As(Officer);
        await SaveAsync(contact.Id, blank with { LocationId = before.LocationId, Persons = [blank.Persons[0] with { DescriptionAtTime = "Not who we thought" }] });
        Assert.Equal((null, null), (Assert.Single((await PersonsAsync(contact.Id))).NameId, (await PersonsAsync(contact.Id))[0].Snapshot));
        await RefusedAsync("field-contact.invalid", () => SaveAsync(contact.Id, blank));
    }

    [Fact]
    public async Task A_record_that_is_not_there_is_refused_by_what_it_is_not_by_the_contact()
    {
        var entry = await EntryAsync();
        async Task Missing(string message, FieldContactEntry e) =>
            Assert.Equal(message, (await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAsync(e))).Message);

        await Missing("Name record not found.", entry with { Persons = [Named(Guid.NewGuid())] });
        await Missing("Vehicle not found.", entry with { Vehicles = [new() { VehicleId = Guid.NewGuid() }] });
        await Missing("Location not found.", entry with { LocationId = Guid.NewGuid() });
        var business = await CreateNameAsync("Corner Store", null, nameType: NameTypes.Business);
        await RefusedAsync("field-contact.invalid", () => CreateAsync(entry with { Persons = [Named(business)] }));
        await Assert.ThrowsAsync<ValidationException>(() => CreateAsync(entry with { LocationId = null }));
        await using var db = CreateDb();
        Assert.Empty(await db.FieldContacts.ToListAsync());
    }

    /// <summary>A vehicle on a contact counts as one on a report does (1.9 D1, D19): it is not deleted, and keeps an identifier.</summary>
    [Fact]
    public async Task A_vehicle_on_a_contact_is_kept_and_one_that_nothing_identifies_is_on_one_record_only()
    {
        var vehicle = await VehicleAsync();
        var unknown = await VehicleAsync(identified: false);
        async Task<FieldContactSavedDto> WithAsync(Guid id) => await CreateAsync(await EntryAsync() with { Vehicles = [new() { VehicleId = id }] });
        var contact = await WithAsync(vehicle);
        var one = await WithAsync(unknown);
        // The contact it is on is saved again with it; another takes a description instead.
        await SaveAsync(one.Id, await AsItIsAsync(one.Id) with { Narrative = "Again" });
        await RefusedAsync("field-contact.invalid", () => WithAsync(unknown));
        var incident = await CreateIncidentAsync();

        ActWith(null);
        var role = await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle");
        Assert.Contains("belongs to one report", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incident, unknown, role, null)))).Message);

        // Deleted, the contact can be restored, so it still holds its vehicle; the refusal says no more than "reports".
        await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));
        Assert.Equal("This vehicle is on reports, so it cannot be deleted.",
            (await RefusedAsync("vehicle.in-use", () => Send(new SoftDeleteVehicleCommand(vehicle)))).Message);
        await RefusedAsync("vehicle.in-use", () => Send(new SoftDeleteVehicleCommand(unknown)));
    }

    private async Task<Guid> VehicleAsync(bool identified = true)
    {
        var vehicle = new Vehicle(JurisdictionId, AgencyA, new VehicleDetails
        {
            VinState = identified ? VehicleVinStates.Known : VehicleVinStates.Unknown, Vin = identified ? "1HGCM82633A004352" : null,
            ModelYear = 2003, MakeCode = "HOND", Model = "Accord", PrimaryColorCode = "SIL",
        });
        if (identified)
            vehicle.RecordPlate(new VehiclePlateDetails { Number = "ABC1234", StateCode = "TX", ExpiryYear = 2027, PlateTypeCode = "PC" },
                new UserModificationContext(Officer), AgencyA, new DateTime(2026, 7, 14));
        await using var db = CreateDb();
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        return vehicle.Id;
    }

    // ---- Its officers (A6) ----

    private async Task<List<(string Role, Guid? UserId, string Name)>> OfficersAsync(Guid contactId)
    {
        await using var db = CreateDb();
        return (await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().Where(o => o.OwnerId == contactId).ToListAsync())
            .OrderByDescending(o => o.Role == OfficerOfRecordRoles.Reporting).ThenBy(o => o.Position).Select(o => (o.Role, o.UserId, o.Name)).ToList();
    }

    [Fact]
    public async Task Whoever_records_a_contact_is_its_reporting_officer_and_may_name_who_was_with_them()
    {
        var alone = await CreateAsync();
        Assert.Equal([(OfficerOfRecordRoles.Reporting, (Guid?)Officer, "Oscar Officer")], await OfficersAsync(alone.Id));

        var together = await CreateAsync(await EntryAsync() with
        {
            Officers = [Assisting(Colleague), new(OfficerOfRecordRoles.Assisting, null, "Tom Trooper", "Texas DPS", "T-5")],
        });
        Assert.Equal(["Oscar Officer", "Olga Officer", "Tom Trooper"], (await OfficersAsync(together.Id)).Select(o => o.Name));
        // Entering it is one row, which names no officer.
        Assert.Single(await ChangeRowsAsync(together.Id));

        await RefusedAsync("officers.reporting.creator", async () => await CreateAsync(await EntryAsync() with { Officers = [Reporting(Colleague)] }));
        // An officer who was present is named and gets no hold on it.
        As(Colleague);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new AcquireFieldContactLockCommand(together.Id)));
    }

    [Fact]
    public async Task A_reviewer_names_another_reporting_officer_whose_contact_it_then_is()
    {
        var draft = await CreateAsync();
        var entry = await AsItIsAsync(draft.Id) with { Officers = [Reporting(Colleague)] };
        // The officer cannot hand it to someone else, and may still name who was present.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SaveAsync(draft.Id, entry));
        await SaveAsync(draft.Id, entry with { Officers = [Reporting(Officer), Assisting(Colleague)] });

        As(Supervisor);
        await RefusedAsync("officers.reporting.cannot-act", () => SaveAsync(draft.Id, entry with { Officers = [Reporting(Analyst)] }));
        await SaveAsync(draft.Id, entry);
        Assert.Equal([(OfficerOfRecordRoles.Reporting, (Guid?)Colleague, "Olga Officer")], await OfficersAsync(draft.Id));

        As(Colleague);
        await SaveAsync(draft.Id, await AsItIsAsync(draft.Id) with { Narrative = "Mine now" });
        // Its author still is.
        As(Officer);
        await SaveAsync(draft.Id, await AsItIsAsync(draft.Id) with { Narrative = "Ours" });

        var rows = (await ChangeRowsAsync(draft.Id)).Where(r => r.EventType.Contains("Officers")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains(Colleague.ToString(), rows[1].Payload);
        Assert.All(rows, r =>
        {
            foreach (var name in new[] { "Oscar", "Olga", "Officer Officer" })
                Assert.DoesNotContain(name, r.Payload + r.Message);
        });
    }

    [Fact]
    public async Task An_officer_who_may_not_see_a_restricted_contact_is_not_named_its_reporting_officer()
    {
        var child = await CreateNameAsync("Young", "Sam", dob: DateTime.UtcNow.Date.AddYears(-15));
        var contact = await CreateAsync(Named(child));

        As(Supervisor);
        var entry = await AsItIsAsync(contact.Id) with { Officers = [Reporting(Colleague)] };
        var refused = await RefusedAsync("officers.reporting.cannot-act", () => SaveAsync(contact.Id, entry));
        Assert.DoesNotContain("restrict", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("juvenile", refused.Message, StringComparison.OrdinalIgnoreCase);

        // Nor in a save that may be what restricts it.
        var open = await OpenContactAsync();
        As(Supervisor);
        var opened = await AsItIsAsync(open);
        await RefusedAsync("officers.reporting.date-changed",
            () => SaveAsync(open, opened with { Persons = [Named(child)], Officers = [Reporting(Colleague)] }));
    }

    private async Task<Guid> OpenContactAsync()
    {
        As(Officer);
        return (await CreateAsync()).Id;
    }

    // ---- Its ties to reports (D8, A5) ----

    private async Task<Guid> CitationAsync()
    {
        var record = await Send(new CreateCitationCommand("Speeding", TestInfrastructure.TestAgencyTime.Now.AddHours(-1), []));
        await using var db = CreateDb();
        return await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
    }

    private async Task<Guid> ArrestAsync(Guid nameId)
    {
        var record = await Send(new CreateArrestCommand(nameId, TestInfrastructure.TestAgencyTime.Now.AddHours(-1), []));
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == record).Select(a => a.Id).SingleAsync();
    }

    private Task<FieldContactSavedDto> LinkAsync(Guid contactId, string type, Guid recordId, string? reason = null) =>
        WithLockAsync(contactId, () => Send(new LinkFieldContactCommand(contactId, type, recordId, reason)));

    private Task<FieldContactSavedDto> UnlinkAsync(Guid contactId, string type, Guid recordId, string? reason = null) =>
        WithLockAsync(contactId, () => Send(new UnlinkFieldContactCommand(contactId, type, recordId, reason)));

    [Fact]
    public async Task An_officer_ties_their_stop_to_its_citation_and_arrest_until_the_review_and_an_incident_only_on_the_draft()
    {
        var citation = await CitationAsync();
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"));
        var (incident, later) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        var entry = await EntryAsync(FieldContactKind.MotorVehicleStop) with
        {
            Vehicles = [new() { PlateNumber = "ABC1234" }], Persons = [Described(role: FieldContactPersonRole.Driver) with { VehicleNumber = 1 }],
        };
        var stop = await CreateAsync(entry);
        await LinkAsync(stop.Id, InvolvementOwnerTypes.Incident, incident);
        var linked = await LinkAsync(stop.Id, InvolvementOwnerTypes.Citation, citation);
        // Again changes nothing: no new version and no row.
        Assert.Equal(linked.Version, (await LinkAsync(stop.Id, InvolvementOwnerTypes.Citation, citation)).Version);

        // The citation is the stop's basis, so it is submitted without a typed one and keeps the tie.
        await WithLockAsync(stop.Id, () => Send(new SubmitFieldContactCommand(stop.Id)));
        await RefusedAsync(FieldContact.IncompleteCode, () => UnlinkAsync(stop.Id, InvolvementOwnerTypes.Citation, citation));

        await LinkAsync(stop.Id, InvolvementOwnerTypes.Arrest, arrest);
        await UnlinkAsync(stop.Id, InvolvementOwnerTypes.Arrest, arrest);
        await LinkAsync(stop.Id, InvolvementOwnerTypes.Arrest, arrest);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => LinkAsync(stop.Id, InvolvementOwnerTypes.Incident, later, "It belongs there"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => UnlinkAsync(stop.Id, InvolvementOwnerTypes.Incident, incident, "It does not"));

        As(Supervisor);
        await RefusedAsync(FieldContact.ReasonRequiredCode, () => LinkAsync(stop.Id, InvolvementOwnerTypes.Incident, later));
        await LinkAsync(stop.Id, InvolvementOwnerTypes.Incident, later, "The robbery an hour later");
        await WithLockAsync(stop.Id, () => Send(new ReviewFieldContactCommand(stop.Id)));

        As(Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UnlinkFieldContactCommand(stop.Id, InvolvementOwnerTypes.Arrest, arrest, "Wrong one")));
        As(Supervisor);
        await UnlinkAsync(stop.Id, InvolvementOwnerTypes.Arrest, arrest, "Another stop's arrest");

        Assert.Equal([(InvolvementOwnerTypes.Citation, citation), (InvolvementOwnerTypes.Incident, incident), (InvolvementOwnerTypes.Incident, later)],
            (await StoredAsync(stop.Id)).Links.Select(l => (l.RecordType, l.RecordId)).OrderBy(l => l.RecordType).ThenBy(l => l.RecordId == later));
        var rows = await ChangeRowsAsync(stop.Id);
        Assert.Equal([
            "Field contact linked to an incident.", "Field contact linked to a citation.", "Field contact linked to an arrest.",
            "Field contact unlinked from an arrest.", "Field contact linked to an arrest.", "Field contact linked to an incident.",
            "Field contact unlinked from an arrest.",
        ], rows.Where(r => r.Message.Contains("linked")).Select(r => r.Message));
        Assert.Contains(rows, r => r.Payload.Contains("The robbery an hour later"));
        // Each is about the contact, whichever other record it names.
        Assert.All(rows, r => Assert.Equal((RestrictableRecordTypes.FieldContact, AgencyA), (r.RecordType, r.AgencyId!.Value)));
    }

    [Fact]
    public async Task A_citation_deleted_since_is_no_basis_for_the_stop_and_its_tie_can_be_taken_away()
    {
        var (citation, second) = (await CitationAsync(), await CitationAsync());
        var entry = await EntryAsync(FieldContactKind.MotorVehicleStop) with
        {
            Vehicles = [new() { PlateNumber = "ABC1234" }], Persons = [Described(role: FieldContactPersonRole.Driver) with { VehicleNumber = 1 }],
        };
        var stop = await CreateAsync(entry);
        await LinkAsync(stop.Id, InvolvementOwnerTypes.Citation, citation);
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));

        Assert.Contains("link the citation it led to",
            (await RefusedAsync(FieldContact.IncompleteCode, () => WithLockAsync(stop.Id, () => Send(new SubmitFieldContactCommand(stop.Id))))).Message);
        // Not linked again, being deleted, and taken away by whoever could read it.
        var another = await CreateAsync(entry);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(another.Id, InvolvementOwnerTypes.Citation, citation));
        await LinkAsync(stop.Id, InvolvementOwnerTypes.Citation, second);
        await UnlinkAsync(stop.Id, InvolvementOwnerTypes.Citation, citation);
        Assert.Equal(second, Assert.Single((await StoredAsync(stop.Id)).Links).RecordId);
        Assert.Equal(FieldContactStatus.Submitted, (await WithLockAsync(stop.Id, () => Send(new SubmitFieldContactCommand(stop.Id)))).Status);

        // The basis while it is there, and no bar once it is deleted: the stop stays submitted (A8).
        await RefusedAsync(FieldContact.IncompleteCode, () => UnlinkAsync(stop.Id, InvolvementOwnerTypes.Citation, second));
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == second).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
        await UnlinkAsync(stop.Id, InvolvementOwnerTypes.Citation, second);
        var stored = await StoredAsync(stop.Id);
        Assert.Empty(stored.Links);
        Assert.Equal(FieldContactStatus.Submitted, stored.ContactStatus);
    }

    [Fact]
    public async Task A_record_the_user_cannot_see_is_neither_linked_nor_said_to_be_linked()
    {
        var hidden = await CitationAsync();
        var contact = await CreateAsync();
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Citation, hidden);

        ActWith(new HashSet<string>(RolePermissions.For(RoleNames.Officer).Except([Permissions.CitationRead])));
        var none = await RefusedAsync(FieldContactLinkHandlers.LinkNotFoundCode, () => UnlinkAsync(contact.Id, InvolvementOwnerTypes.Citation, Guid.NewGuid()));
        var unseen = await RefusedAsync(FieldContactLinkHandlers.LinkNotFoundCode, () => UnlinkAsync(contact.Id, InvolvementOwnerTypes.Citation, hidden));
        Assert.Equal(none.Message, unseen.Message);
        foreach (var id in new[] { hidden, Guid.NewGuid() })
            Assert.Equal("Citation not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => LinkAsync(contact.Id, InvolvementOwnerTypes.Citation, id))).Message);

        As(Officer);
        await Assert.ThrowsAsync<ValidationException>(() => LinkAsync(contact.Id, "Warrant", Guid.NewGuid()));
        var voided = await CreateIncidentAsync();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == voided).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Voided));
        await RefusedAsync("field-contact.invalid", () => LinkAsync(contact.Id, InvolvementOwnerTypes.Incident, voided));
        Assert.Equal(hidden, Assert.Single((await StoredAsync(contact.Id)).Links).RecordId);
    }

    // ---- Deleting ----

    [Fact]
    public async Task A_contact_entered_in_error_is_deleted_with_a_reason_and_restored_and_not_while_another_has_it_open()
    {
        var contact = await CreateAsync();
        await Send(new AcquireFieldContactLockCommand(contact.Id));

        As(Supervisor);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SoftDeleteFieldContactCommand(contact.Id, " ")));
        await RefusedAsync("record.locked", () => Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice")));
        As(Officer);
        await Send(new ReleaseFieldContactLockCommand(contact.Id));
        As(Supervisor);
        await Send(new SoftDeleteFieldContactCommand(contact.Id, "Entered twice"));

        await NotFoundAsync(() => Send(new AcquireFieldContactLockCommand(contact.Id)));
        await NotFoundAsync(() => Send(new SoftDeleteFieldContactCommand(contact.Id, "Again")));
        Assert.Null(await Send(new GetFieldContactLockQuery(contact.Id)));

        var restored = await Send(new RestoreFieldContactCommand(contact.Id));
        Assert.Equal(FieldContactStatus.Draft, restored.Status);
        Assert.False((await StoredAsync(contact.Id)).IsDeleted);
        Assert.Equal(["Field contact soft deleted.", "Field contact restored."], (await ChangeRowsAsync(contact.Id)).TakeLast(2).Select(r => r.Message));
    }

    // ---- Its lock ----

    [Fact]
    public async Task The_lock_is_shown_with_the_users_others_and_a_reviewer_may_take_it_over()
    {
        var contact = await CreateAsync();
        await Send(new AcquireFieldContactLockCommand(contact.Id));
        await Send(new RenewFieldContactLockCommand(contact.Id));
        Assert.Equal((true, Officer), ((await Send(new GetFieldContactLockQuery(contact.Id))) is { } held ? (held.IsLocked, held.LockedByUserId!.Value) : default));
        var mine = Assert.Single((await Send(new GetMyLocksQuery())).Locks);
        Assert.Equal((RestrictableRecordTypes.FieldContact, contact.Id, $"#{contact.RecordNumber}"), (mine.RecordType, mine.RecordId, mine.Identifier));

        // A colleague may not edit it, so an agency that lets officers take locks over still does not let them take this one.
        await SetAsync(ConfigurationKeys.LockTakeoverRoles, "Officer,Supervisor");
        As(Colleague);
        Assert.False(await Send(new CanTakeOverRecordLockQuery(LockableRecord.FieldContact, contact.Id)));
        Assert.Equal("Only the officer whose contact this is, or a reviewer, opens it to change it.",
            (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new TakeOverFieldContactLockCommand(contact.Id, "Need it")))).Message);

        As(Supervisor);
        await RefusedAsync("record.locked", () => Send(new AcquireFieldContactLockCommand(contact.Id)));
        Assert.True(await Send(new CanTakeOverRecordLockQuery(LockableRecord.FieldContact, contact.Id)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new TakeOverFieldContactLockCommand(contact.Id, "Shift change", Colleague)));
        await Send(new TakeOverFieldContactLockCommand(contact.Id, "Shift change", Officer));
        Assert.Equal(Supervisor, (await Send(new GetFieldContactLockQuery(contact.Id)))!.LockedByUserId);

        As(Officer);
        Assert.Empty((await Send(new GetMyLocksQuery())).Locks);
        await Assert.ThrowsAnyAsync<DomainException>(async () => await Send(new UpdateFieldContactCommand(contact.Id, await AsItIsAsync(contact.Id) with { Narrative = "x" })));
    }

    // ---- What the audit trail keeps ----

    [Fact]
    public async Task No_audit_row_says_what_a_contact_says_or_who_was_on_it()
    {
        var name = await CreateNameAsync("Zyzzyva", "Quillon", dob: new DateTime(1990, 5, 20));
        var contact = await CreateAsync(await EntryAsync(FieldContactKind.Detention, "Basisword", Named(name)) with
        {
            Narrative = "Narrativeword", LocationDetail = "Cornerword", Officers = [Assisting(Colleague)],
        });
        await SaveAsync(contact.Id, await AsItIsAsync(contact.Id) with { Narrative = "Secondword", Persons = [(await AsItIsAsync(contact.Id)).Persons[0], Described()] });
        await WithLockAsync(contact.Id, () => Send(new SubmitFieldContactCommand(contact.Id)));
        As(Supervisor);
        await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Reasonword")));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.AggregateId == contact.Id || a.RecordType == RestrictableRecordTypes.FieldContact).ToListAsync();
        Assert.NotEmpty(rows);
        Assert.All(rows, r =>
        {
            foreach (var told in new[] { "Zyzzyva", "Quillon", name.ToString(), "Basisword", "Narrativeword", "Secondword", "Cornerword", "green jacket", "Olga" })
                Assert.DoesNotContain(told, r.Payload + r.Message, StringComparison.OrdinalIgnoreCase);
        });
        // The reason someone gave is kept, on its own row.
        Assert.Contains("Reasonword", Assert.Single(rows, r => r.Message == "Field contact returned to its officer.").Payload);
    }

    /// <summary>
    /// A link's row names both the contact and the report, and is about the contact: whoever reads the audit trail and may see
    /// the arrest, but not a contact with a child on it, reads neither what was done to the contact nor why, by a search of the
    /// messages either.
    /// </summary>
    [Fact]
    public async Task An_audit_reader_who_sees_the_arrest_but_not_the_contact_reads_nothing_of_the_contact()
    {
        var child = await CreateNameAsync("Zyzzyva", "Quillon", dob: DateTime.UtcNow.Date.AddYears(-14));
        var arrest = await ArrestAsync(await CreateNameAsync("Sample", "Jordan"));
        var contact = await ReviewedAsync(await EntryAsync(FieldContactKind.Detention, Basis, Named(child)));
        As(Supervisor);
        await LinkAsync(contact.Id, InvolvementOwnerTypes.Arrest, arrest, "Linkingword");
        await WithLockAsync(contact.Id, () => Send(new ReturnFieldContactCommand(contact.Id, "Returningword")));
        await UnlinkAsync(contact.Id, InvolvementOwnerTypes.Arrest, arrest, "Unlinkingword");

        async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(string? text = null) =>
            (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(
                SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)))).Items;
        async Task<List<AuditLogEntryDto>> LinkRowsAsync() =>
            (await RowsAsync()).Where(r => r.AggregateId == contact.Id && r.Category == AuditCategories.Change).ToList();

        // Someone with no part in the contact, who may read the trail, arrests, contacts and restricted juvenile records.
        As(Analyst);
        var reads = new HashSet<string> { Permissions.AuditRead, Permissions.ArrestRead, Permissions.FieldContactRead, Permissions.NameRead };
        ActWith(new HashSet<string>(reads) { Permissions.RestrictedJuvenile });
        Assert.Contains(await LinkRowsAsync(), r => !r.RecordRestricted && r.Payload.Contains("Linkingword"));
        Assert.NotEmpty(await RowsAsync("Field contact returned"));

        ActWith(reads);
        Assert.Contains(await RowsAsync(), r => r.AggregateId == arrest && !r.RecordRestricted);
        var rows = await LinkRowsAsync();
        Assert.True(rows.Count >= 5);
        Assert.All(rows, r => Assert.True(r.RecordRestricted));
        Assert.All(await RowsAsync(), r =>
        {
            foreach (var told in new[] { "Linkingword", "Returningword", "Unlinkingword", "Zyzzyva" })
                Assert.DoesNotContain(told, r.Payload + r.Message, StringComparison.OrdinalIgnoreCase);
        });
        // A search of the messages does not say that there is one either.
        Assert.Empty(await RowsAsync("Field contact returned"));
        Assert.Empty(await RowsAsync("Field contact linked"));
    }
}

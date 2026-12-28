using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// An approved report changes only in an amendment (roadmap 1.1 PR 3c), whichever command writes it: the save-time
/// freeze refuses every change to what the report says by a user without an open amendment
/// (<c>incident.amendment.required</c>), most of them commands that never take the report's lock. In an amendment the
/// same change is saved and noted on it. What is not an amendment (an arrest link's reporting flag) needs none. Property on the report is in <c>PropertyOnReportsFlowTests</c>.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    /// <summary>The robbery of <see cref="SubmittedRobberyWithArrestAsync"/>, approved by the sergeant.</summary>
    private async Task<(Guid IncidentId, Guid ArrestId)> ApprovedRobberyWithArrestAsync(Func<Guid, Task>? beforeSubmit = null)
    {
        var (incidentId, arrestId) = await SubmittedRobberyWithArrestAsync(beforeSubmit);
        Guid reviewId;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
            reviewId = incident.PendingReview!.Id;
        }

        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incidentId, reviewId));
        return (incidentId, arrestId);
    }

    private static void AmendmentRequired(DomainException ex) => Assert.Equal("incident.amendment.required", ex.Code);

    /// <summary>A details save of the report: its stored number, which a save cannot change, and <paramref name="description"/>.</summary>
    private async Task<IncidentDetails> SavedDetailsAsync(Guid incidentId, string description)
    {
        await using var db = CreateDb();
        var number = await db.Incidents.IgnoreQueryFilters().AsNoTracking().Where(i => i.Id == incidentId).Select(i => i.IncidentNum).SingleAsync();
        return Details(description) with { IncidentNum = number };
    }

    /// <summary>
    /// Refused for want of an amendment: by the freeze, or first by the report's lock, which a write that needs it can't
    /// have (a plain lock on an approved report is refused) or which another user holds in their amendment.
    /// </summary>
    private static void Refused(DomainException ex) =>
        Assert.Contains(ex.Code, new[] { "incident.amendment.required", "record.lock.required", "record.lock.ownership" });

    [Fact]
    public async Task Without_an_amendment_no_write_changes_an_approved_report()
    {
        var chargeId = await AddChargeAsync("ROBBERY");
        var lineId = Guid.Empty;
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync(async id =>
            lineId = await Send(new AddTexasSexOffenseCommand(id, new TexasSexOffenseLine(1, 1, ["02"], null))));
        var offenseId = await RobberyOffenseIdAsync(incidentId);
        var changed = await SavedDetailsAsync(incidentId, "changed");

        // The author, and a supervisor: neither holds an amendment.
        foreach (var act in new Action[] { ActAsOfficer, ActAsSergeant })
        {
            act();
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentCargoTheftCommand(incidentId, true))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", null))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentDrugPriorityCommand(incidentId, ["E"]))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SaveIncidentOffenseCommand(incidentId, null, "290",
                new IncidentOffenseDetails { AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13" }))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasFamilyViolenceCommand(incidentId, true))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes", Victims: [])))));
            Refused(await Assert.ThrowsAsync<DomainException>(() =>
                Send(new SetTexasDrugSeizureCommand(incidentId, new TexasDrugSeizure { MethamphetamineLabs = 1 }))));
            Refused(await Assert.ThrowsAsync<DomainException>(() =>
                Send(new UpdateTexasSexOffenseCommand(incidentId, lineId, new TexasSexOffenseLine(1, 1, ["04"], null)))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveTexasSexOffenseCommand(incidentId, lineId))));
            Refused(await Assert.ThrowsAsync<DomainException>(() => AddChargeOnPageAsync(incidentId, chargeId)));
            Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateIncidentDetailsCommand(incidentId, changed))));
        }

        await using var db = CreateDb();
        var unchanged = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal(ReviewStatuses.Approved, unchanged.ReviewStatus);
        Assert.Null(unchanged.TexasFamilyViolenceOverride);
        Assert.Null(unchanged.FamilyViolenceAnswer);
        Assert.Null(unchanged.Offenses.Single().PropertyLoss);
        Assert.Null(unchanged.NibrsDrugPriority);
        Assert.Null(unchanged.TexasMethamphetamineLabs);
        Assert.Equal("02", Assert.Single(Assert.Single(unchanged.TexasSexOffenses).CodeList));
        Assert.Empty(unchanged.Amendments);
        Assert.False(await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == incidentId && l.ChargeId == chargeId));
    }

    [Fact]
    public async Task In_an_amendment_the_same_writes_are_saved_and_noted_on_it()
    {
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        ActAsOfficer();
        var amendmentId = await Send(new StartIncidentAmendmentCommand(incidentId, "Add the cargo theft the DA noted."));

        // Roadmap 1.10N, D16: the drug types reported first decide what the report says past three drug entries, so the
        // choice alone is the amendment's first change, with no exemption.
        await Send(new SetIncidentDrugPriorityCommand(incidentId, ["E", "A"]));
        await using (var first = CreateDb())
        {
            var afterChoice = await first.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
            Assert.NotNull(Assert.Single(afterChoice.Amendments).FirstChangedAtUtc);
            Assert.True(afterChoice.ChangedAfterApproval);
        }

        await Send(new SetIncidentCargoTheftCommand(incidentId, true));
        await Send(new SetTexasFamilyViolenceCommand(incidentId, true));
        await Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes", ChildrenPresent: true, Victims: [])));
        // Roadmap 1.10N, D16: no exemption for the property answer or the Texas drug seizure, which are what the report says.
        await Send(new SetOffensePropertyLossCommand(incidentId, await RobberyOffenseIdAsync(incidentId), "1", null));
        await Send(new SetTexasDrugSeizureCommand(incidentId, new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(3, "GL")] }));

        await using var db = CreateDb();
        var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.True(stored.TexasFamilyViolenceOverride);
        Assert.Equal("Yes", stored.FamilyViolenceAnswer);
        Assert.Equal(new TexasPrecursorChemical(3, "GL"), Assert.Single(stored.TexasPrecursors).Chemical);
        Assert.Equal("1", stored.Offenses.Single().PropertyLoss);
        Assert.Equal("E,A", stored.NibrsDrugPriority);
        var amendment = Assert.Single(stored.Amendments);
        Assert.Equal(amendmentId, amendment.Id);
        Assert.NotNull(amendment.FirstChangedAtUtc);
        Assert.True(stored.ChangedAfterApproval);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);

        // Another user's write is not covered by the officer's amendment.
        ActAsSergeant();
        Refused(await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentCargoTheftCommand(incidentId, false))));
    }

    /// <summary>Post-MVP item 7: the section's rows are not the incident's own, and an amendment that changes nothing else is still noted as changed.</summary>
    [Fact]
    public async Task In_an_amendment_a_change_of_the_family_violence_section_alone_is_noted_on_it()
    {
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "The victim says he choked her."));
        await Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes", Victims: [])));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(Assert.Single(incident.Amendments)).Property(nameof(IncidentAmendment.FirstChangedAtUtc)).CurrentValue = null;
            await db.SaveChangesAsync();
        }

        // The answer stands, so no column of the incident's changes: only the section's row does.
        var version = (await Send(new GetFamilyViolenceQuery(incidentId)))!.Version;
        await Send(new SaveFamilyViolenceCommand(incidentId, version, new("Yes", ChildrenPresent: true, Victims: [])));

        await using var after = CreateDb();
        Assert.NotNull(Assert.Single((await after.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).Amendments).FirstChangedAtUtc);
    }

    [Fact]
    public async Task Holding_the_lock_without_an_amendment_the_freeze_still_refuses_the_change()
    {
        // However the lock came to be held without one (a lock taken before enforcement, a path not yet known), the
        // freeze checks the amendment itself, on the aggregate.
        var chargeId = await AddChargeAsync("ROBBERY");
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync(id =>
            Send(new SetTexasDrugSeizureCommand(id, new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(500, "GM")] })));
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.LockedByUserId, Officer).SetProperty(i => i.LockedAtUtc, DateTime.UtcNow));

        ActAsOfficer();
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentCargoTheftCommand(incidentId, true))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new SetTexasFamilyViolenceCommand(incidentId, true))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new SaveFamilyViolenceCommand(incidentId, null, new("Yes", Victims: [])))));
        var offenseId = await RobberyOffenseIdAsync(incidentId);
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", null))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentDrugPriorityCommand(incidentId, ["E"]))));
        var changed = await SavedDetailsAsync(incidentId, "changed");
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new UpdateIncidentDetailsCommand(incidentId, changed))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new SaveIncidentOffenseCommand(incidentId, null, "290",
            new IncidentOffenseDetails { AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13" }))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() =>
            Send(new AddTexasSexOffenseCommand(incidentId, new TexasSexOffenseLine(1, 1, ["02"], null)))));
        // A precursor's quantity alone changes no incident column (1.10N PR 5a).
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetTexasDrugSeizureCommand(incidentId, new TexasDrugSeizure { Precursors = [new TexasPrecursorChemical(750, "GM")] }))));
        // The page save that adds a charge, the one path that links a charge to a report.
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => AddChargeOnPageAsync(incidentId, chargeId)));
        await using var check = CreateDb();
        Assert.False(await check.IncidentChargeLinks.AnyAsync(l => l.IncidentId == incidentId && l.ChargeId == chargeId));
    }

    [Fact]
    public async Task Sent_back_for_approval_by_an_amendment_the_report_keeps_its_narratives_and_cannot_close()
    {
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync(async id =>
            await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, id, "Initial report", "Text")));
        Guid narrativeId;
        await using (var links = CreateDb())
            narrativeId = await links.NarrativeLinks.AsNoTracking().IgnoreQueryFilters()
                .Where(l => l.OwnerId == incidentId && l.OwnerType == NarrativeOwnerTypes.Incident).Select(l => l.NarrativeId).SingleAsync();

        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "Add the cargo theft."));
        await Send(new SetIncidentCargoTheftCommand(incidentId, true));
        await using (var db = CreateDb())
            Assert.Equal(ReviewStatuses.Amended, (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).ReviewStatus);

        // Amended, it is back in review, but the narratives approved with it stay as approved.
        await Send(new Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock.AcquireNarrativeLockCommand(narrativeId));
        var edited = await Assert.ThrowsAsync<DomainException>(() =>
            Send(Versioned(new Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent.UpdateNarrativeContentCommand(narrativeId, "Initial report", "Changed"))));
        Assert.Equal("incident.narrative.approved", edited.Code);
        var added = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Later", "More.")));
        Assert.Equal("incident.narrative.approved", added.Code);

        // It needs approval again before it closes.
        await Assert.ThrowsAsync<DomainException>(() => Send(new Modules.Records.Application.Incidents.Commands.CloseIncident.CloseIncidentCommand(incidentId)));

        await using var check = CreateDb();
        Assert.Equal("Text", (await check.Narratives.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == narrativeId)).Content);
        var stored = await check.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal(RecordStatus.Open, stored.Status);
        // One move to Amended, audited once.
        Assert.Single(await check.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == incidentId && a.Message.StartsWith("Changed in an amendment after approval")).ToListAsync());
    }

    [Fact]
    public async Task Sending_the_report_back_for_approval_keeps_the_version_the_editor_began_from()
    {
        // The editor opens the amendment and starts changing the details. Before saving them, they answer a NIBRS
        // question, saved on its own: the first change in the amendment, which sends the report back (Amended). That
        // is a review step, not new content, so the details save made against the version the edit began from goes
        // through instead of being refused as someone else's change.
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "Add the cargo theft and correct the wording."));
        Guid began;
        await using (var db = CreateDb())
            began = (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).ContentVersion;

        await Send(new SetIncidentCargoTheftCommand(incidentId, true));
        await Send(Versioned(new Modules.Records.Application.Incidents.Commands.SaveIncidentPage.SaveIncidentPageCommand(
            incidentId, await SavedDetailsAsync(incidentId, "Robbery, corrected wording"), ExpectedVersion: began)));

        await using var check = CreateDb();
        var stored = await check.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal(ReviewStatuses.Amended, stored.ReviewStatus);
        Assert.Equal("Robbery, corrected wording", stored.Description);
        Assert.True(stored.CargoTheft);
        // The details save itself is content: it moves the version.
        Assert.NotEqual(began, stored.ContentVersion);
    }

    [Fact]
    public async Task Re_approval_follows_the_setting_as_each_change_is_saved()
    {
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "Add the cargo theft."));
        await Send(new SetIncidentCargoTheftCommand(incidentId, true));

        // The agency starts requiring re-approval while the amendment is open: its next change sends the report back.
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        await Send(new SetTexasFamilyViolenceCommand(incidentId, true));

        await using var db = CreateDb();
        Assert.Equal(ReviewStatuses.Amended, (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).ReviewStatus);
    }

    [Fact]
    public async Task Where_the_agency_no_longer_requires_approval_an_amendment_sends_nothing_back()
    {
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);

        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "Add the cargo theft."));
        await Send(new SetIncidentCargoTheftCommand(incidentId, true));

        // Nobody would review it: the change is recorded on the amendment, and the report stays approved.
        await using var db = CreateDb();
        var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.True(stored.ChangedAfterApproval);
    }

    [Fact]
    public async Task An_approved_reports_narratives_stay_fixed_and_what_is_not_an_amendment_needs_none()
    {
        var (incidentId, arrestId) = await ApprovedRobberyWithArrestAsync(async id =>
            await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, id, "Initial report", "Text")));
        Guid narrativeId;
        await using (var links = CreateDb())
            narrativeId = await links.NarrativeLinks.AsNoTracking().IgnoreQueryFilters()
                .Where(l => l.OwnerId == incidentId && l.OwnerType == NarrativeOwnerTypes.Incident).Select(l => l.NarrativeId).SingleAsync();

        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "Correct the narrative."));
        // Taking a narrative's lock changes nothing the report says; editing the narrative would, even in an amendment.
        await Send(new Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock.AcquireNarrativeLockCommand(narrativeId));
        var edited = await Assert.ThrowsAsync<DomainException>(() =>
            Send(Versioned(new Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent.UpdateNarrativeContentCommand(narrativeId, "Initial report", "Changed"))));
        Assert.Equal("incident.narrative.approved", edited.Code);

        // Whether a linked arrest is reported is the arrest link's, not what the report says. (An exceptional clearance,
        // made through the report's case, is covered with the arrest link in IncidentReviewFlowTests.)
        ActAsSergeant();
        await Send(new SetArrestLinkReportingCommand(arrestId, incidentId, false));

        await using var db = CreateDb();
        var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.False((await db.IncidentArrestLinks.AsNoTracking().SingleAsync(l => l.ArrestId == arrestId)).ReportAsArrestee);
        Assert.Equal("Text", (await db.Narratives.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == narrativeId)).Content);
    }

    [Fact]
    public async Task A_file_on_an_approved_report_needs_the_users_amendment_and_is_noted_on_it()
    {
        // Roadmap 1.8, A3: unlike the report's own narratives, a file may be added inside an amendment, which notes it.
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        ActAsOfficer();
        await using (var without = CreateDb())
        {
            without.Attachments.Add(FileOn(AttachmentOwnerTypes.Incident, incidentId, Officer));
            AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => without.SaveChangesAsync()));
        }

        await Send(new StartIncidentAmendmentCommand(incidentId, "Add the scene photo the DA asked for."));
        var beforeTheFile = DateTime.UtcNow;
        await using (var within = CreateDb())
        {
            within.Attachments.Add(FileOn(AttachmentOwnerTypes.Incident, incidentId, Officer));
            await within.SaveChangesAsync();
        }

        await using var db = CreateDb();
        var stored = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.NotNull(Assert.Single(stored.Amendments).FirstChangedAtUtc);
        Assert.True(stored.ChangedAfterApproval);
        // The uploader is recorded as a contributor by this save, so may not approve the report again.
        var contributor = await db.IncidentContributors.IgnoreQueryFilters().SingleAsync(c => c.IncidentId == incidentId && c.UserId == Officer);
        Assert.True(contributor.LastChangedAtUtc >= beforeTheFile);
        Assert.Equal(1, await db.Attachments.IgnoreQueryFilters().CountAsync(a => a.OwnerId == incidentId));

        // Removing it is a change too: refused to the sergeant, who holds no amendment, and saved in the officer's.
        ActAsSergeant();
        await using (var sergeants = CreateDb())
        {
            (await sergeants.Attachments.IgnoreQueryFilters().SingleAsync(a => a.OwnerId == incidentId)).Remove("Wrong report: belongs on the burglary.", Sergeant);
            AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => sergeants.SaveChangesAsync()));
        }
        ActAsOfficer();
        await using (var officers = CreateDb())
        {
            (await officers.Attachments.IgnoreQueryFilters().SingleAsync(a => a.OwnerId == incidentId)).Remove("Wrong report: belongs on the burglary.", Officer);
            await officers.SaveChangesAsync();
        }
        await using var after = CreateDb();
        Assert.True((await after.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.OwnerId == incidentId)).IsRemoved);
    }

    [Fact]
    public async Task Where_re_approval_is_required_a_file_sends_the_report_back_and_the_amended_report_takes_files_as_a_reopened_one()
    {
        // Roadmap 1.8, A3: the first file in an amendment sends the report back for approval, as any amended change does;
        // back in review, the report is changed as a reopened one, so another user's file needs no amendment of theirs.
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var (incidentId, _) = await ApprovedRobberyWithArrestAsync();
        ActAsOfficer();
        await Send(new StartIncidentAmendmentCommand(incidentId, "Add the scene photo the DA asked for."));
        await using (var first = CreateDb())
        {
            first.Attachments.Add(FileOn(AttachmentOwnerTypes.Incident, incidentId, Officer));
            await first.SaveChangesAsync();
        }
        await using (var db = CreateDb())
            Assert.Equal(ReviewStatuses.Amended, (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).ReviewStatus);

        ActAsSergeant();
        await using (var second = CreateDb())
        {
            second.Attachments.Add(FileOn(AttachmentOwnerTypes.Incident, incidentId, Sergeant, sequence: 2));
            await second.SaveChangesAsync();
        }

        await using var check = CreateDb();
        Assert.Equal(2, await check.Attachments.IgnoreQueryFilters().CountAsync(a => a.OwnerId == incidentId));
        Assert.Equal(ReviewStatuses.Amended, (await check.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).ReviewStatus);
        Assert.True(await check.IncidentContributors.IgnoreQueryFilters().AnyAsync(c => c.IncidentId == incidentId && c.UserId == Sergeant));
    }
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.RestoreNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// Issue #123 end to end: the agency's required fields on Open and Close, narratives and
/// supplements by status, supervisor reopen and archive, through the real handlers, validators,
/// authorization behavior and projections on SQLite.
/// </summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task An_empty_draft_cannot_be_opened_and_the_page_is_told_what_is_missing()
    {
        var incident = await CreateDraftIncidentAsync();
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);

        var readiness = await Send(new GetIncidentReadinessQuery(incident.Id));
        Assert.Equal(IncidentReportRequirements.Default, readiness.Missing);
        Assert.Equal("the occurred date and time, a location and a narrative", readiness.MissingText);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new OpenIncidentCommand(incident.Id)));
        Assert.Equal("incident.incomplete", ex.Code);
        Assert.Equal("Before you open this incident, add the occurred date and time, a location and a narrative.", ex.Message);
        Assert.Equal(RecordStatus.Draft, await StatusAsync(incident.Id));
        await using var db = CreateDb();
        Assert.Empty(await db.Cases.IgnoreQueryFilters().Where(c => c.IncidentId == incident.Id).ToListAsync());
    }

    [Fact]
    public async Task A_complete_draft_opens()
    {
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);

        Assert.True((await Send(new GetIncidentReadinessQuery(incident.Id))).IsComplete);
        await Send(new OpenIncidentCommand(incident.Id));

        Assert.Equal(RecordStatus.Open, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task A_blank_narrative_does_not_satisfy_the_rule()
    {
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id, narrative: "   ");

        var readiness = await Send(new GetIncidentReadinessQuery(incident.Id));

        Assert.Equal([IncidentReportRequirements.Narrative], readiness.Missing);
    }

    [Fact]
    public async Task The_agency_setting_decides_what_is_required()
    {
        // An agency that wants an offense on every report.
        await SetRequiredFieldsAsync("Narrative,Charge");
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new OpenIncidentCommand(incident.Id)));
        Assert.Equal("Before you open this incident, add a charge.", ex.Message);

        // An agency that requires nothing opens an empty draft.
        await SetRequiredFieldsAsync(IncidentReportRequirements.None);
        var empty = await CreateDraftIncidentAsync();
        await Send(new OpenIncidentCommand(empty.Id));
        Assert.Equal(RecordStatus.Open, await StatusAsync(empty.Id));
    }

    [Fact]
    public async Task An_invalid_setting_is_refused()
    {
        ActAs(Sergeant, AgencyA, RoleNames.Admin);

        var ex = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(
            new Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration.SetAgencyConfigurationCommand(
                ConfigurationKeys.IncidentRequiredFields, "Narrative,Offense")));
        Assert.Contains("'Offense' is not a known field", ex.Message);
    }

    [Fact]
    public async Task AgencyState_is_stored_as_its_upper_case_code()
    {
        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration.SetAgencyConfigurationCommand(
            ConfigurationKeys.AgencyState, " ok "));

        await using var db = CreateDb();
        var stored = await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.AgencyState);
        Assert.Equal("OK", stored.Value);
    }

    [Fact]
    public async Task Closing_rechecks_the_required_fields()
    {
        // Opened while the agency required nothing; the agency then tightens the rule.
        await SetRequiredFieldsAsync(IncidentReportRequirements.None);
        var incident = await CreateDraftIncidentAsync();
        await Send(new OpenIncidentCommand(incident.Id));
        await SetRequiredFieldsAsync(string.Join(",", IncidentReportRequirements.Default));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id)));
        Assert.Equal("incident.incomplete", ex.Code);
        Assert.StartsWith("Before you close this incident, add", ex.Message);
        Assert.Equal(RecordStatus.Open, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task A_closed_report_takes_supplements_but_not_report_narratives()
    {
        // The case's rule: the agency's Case choice of who writes supplements (post-MVP item 3), as it was before that item.
        await SetSupplementWritingAsync(SupplementWriters.Case);
        var incident = await CreateClosedIncidentAsync();
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Late addition", "Text")));
        Assert.Equal("incident.narrative.closed", refused.Code);

        // Supplements on a closed report are the case's: written from the case page by its primary investigator or
        // a supervisor. The reporting officer works neither, so the command refuses them as the page does.
        var notOnTheCase = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Canvass done", AsSupplement: true)));
        Assert.Equal("incident.supplement.case", notOnTheCase.Code);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new OpenCaseCommand(incident.Id)); // opened with the report already, unless the agency opens cases by hand
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Canvass done", AsSupplement: true));

        var narratives = await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id));
        Assert.Equal(
            [("Initial report", false), ("Follow-up", true)],
            narratives.Select(n => (n.Title, n.IsSupplement)).ToList());

        // The original report narrative is frozen; the supplement can still be edited by the one who wrote it.
        var original = narratives.Single(n => !n.IsSupplement);
        var supplement = narratives.Single(n => n.IsSupplement);
        var editOriginal = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(original.Id)));
        Assert.Equal("incident.narrative.closed", editOriginal.Code);
        await Send(new AcquireNarrativeLockCommand(supplement.Id));
    }

    [Fact]
    public async Task The_cases_primary_investigator_writes_supplements_and_another_investigator_does_not()
    {
        // The case's rule: the agency's Case choice of who writes supplements (post-MVP item 3), as it was before that item.
        await SetSupplementWritingAsync(SupplementWriters.Case);
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);
        await Send(new OpenIncidentCommand(incident.Id));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var caseId = await Send(new OpenCaseCommand(incident.Id));
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, "Property crimes rotation"));

        // Neither investigator holds case.supervise: only the case's primary investigator may write a supplement.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        Assert.Equal("incident.supplement.case", (await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Not my case", AsSupplement: true)))).Code);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Canvass done", AsSupplement: true));
        var supplement = (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id))).Single(n => n.IsSupplement);

        // Once the report is closed, the primary investigator keeps editing their own supplement; the other does not.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Send(new CloseIncidentCommand(incident.Id));
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        Assert.Equal("incident.supplement.case", (await Assert.ThrowsAsync<DomainException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(supplement.Id, "Follow-up", "Rewritten"))))).Code);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(Versioned(new UpdateNarrativeContentCommand(supplement.Id, "Follow-up", "Canvass done; no witnesses")));
    }

    [Fact]
    public async Task A_supplement_on_a_closed_report_is_changed_only_by_its_author_and_never_deleted()
    {
        // The case's rule: the agency's Case choice of who writes supplements (post-MVP item 3), as it was before that item.
        await SetSupplementWritingAsync(SupplementWriters.Case);
        var incident = await CreateClosedIncidentAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new OpenCaseCommand(incident.Id));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Canvass done", AsSupplement: true));
        var supplement = (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id))).Single(n => n.IsSupplement);

        // Another supervisor works the case too, but did not write this supplement.
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var notTheAuthor = await Assert.ThrowsAsync<DomainException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(supplement.Id, "Follow-up", "Rewritten by someone else"))));
        Assert.Equal("incident.supplement.author", notTheAuthor.Code);
        Assert.Equal("incident.supplement.author",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(supplement.Id)))).Code);

        // Someone not on the case is refused before that.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        Assert.Equal("incident.supplement.case",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(supplement.Id)))).Code);

        // The case page never deletes or restores one; neither does the command, even for its author.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Equal("incident.supplement.remove",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteNarrativeCommand(supplement.Id)))).Code);
        Assert.Equal("incident.supplement.remove",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new RestoreNarrativeCommand(supplement.Id)))).Code);

        await Send(Versioned(new UpdateNarrativeContentCommand(supplement.Id, "Follow-up", "Canvass done; no witnesses")));
        Assert.Equal("Canvass done; no witnesses",
            (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id))).Single(n => n.IsSupplement).Content);
    }

    [Fact]
    public async Task An_arrests_narratives_freeze_once_the_arrest_is_closed()
    {
        // The arrest page edits its narratives only in edit mode, which a closed arrest refuses; the commands agree.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, nameId: null, DateTime.UtcNow.AddHours(-2), _numbers.Next("AR-"));
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Transported without incident."));
        var narrative = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrest.Id)));

        await using (var db = CreateDb())
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE Arrests SET Status = {0} WHERE upper(Id) = upper({1})", (int)RecordStatus.Closed, arrest.Id.ToString());
        }

        Assert.Equal("arrest.narrative.closed", (await Assert.ThrowsAsync<DomainException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(narrative.Id, "Arrest narrative", "Rewritten after the close"))))).Code);
        Assert.Equal("arrest.narrative.closed", (await Assert.ThrowsAsync<DomainException>(() => Send(
            new AcquireNarrativeLockCommand(narrative.Id)))).Code);
        Assert.Equal("arrest.narrative.closed", (await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Late addition", "Text")))).Code);
    }

    [Fact]
    public async Task An_arrests_narratives_are_changed_only_by_a_user_who_may_edit_arrests_and_not_once_it_is_deleted()
    {
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, nameId: null, DateTime.UtcNow.AddHours(-2), _numbers.Next("AR-"));
        await using (var db = CreateDb())
        {
            db.Arrests.Add(arrest);
            await db.SaveChangesAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Transported without incident."));
        var narrative = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrest.Id)));

        // An agency's role that writes records but not arrests: the arrest page's edit mode needs arrest.write.
        ActAsWithPermissions(DetectiveB, AgencyA,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.ArrestWrite), RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(narrative.Id, "Arrest narrative", "Rewritten"))));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Late addition", "Text")));

        await using (var db = CreateDb())
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE Arrests SET IsDeleted = 1 WHERE upper(Id) = upper({0})", arrest.Id.ToString());
        }
        // Roadmap 1.3, D30: a deleted arrest is not found by a user without arrest.delete, nor is anything on it.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        Assert.Equal("Narrative record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(narrative.Id, "Arrest narrative", "Rewritten after the delete"))))).Message);
        // A supervisor, who may see and restore it, is told why its narratives can't be changed.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Equal("arrest.narrative.deleted", (await Assert.ThrowsAsync<DomainException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(narrative.Id, "Arrest narrative", "Rewritten after the delete"))))).Code);
    }

    [Fact]
    public async Task A_primary_investigator_without_incident_write_edits_their_own_narrative_on_an_open_report()
    {
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);
        await Send(new OpenIncidentCommand(incident.Id));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var caseId = await Send(new OpenCaseCommand(incident.Id));
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, "Property crimes rotation"));

        // The case page's way, not the incident page's: an investigator the agency gave no incident.write.
        var noIncidentWrite = RolePermissions.For(RoleNames.Investigator).Where(p => p != Permissions.IncidentWrite).ToList();
        ActAsWithPermissions(DetectiveA, AgencyA, noIncidentWrite, RoleNames.Investigator);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Canvass done", AsSupplement: true));
        var narratives = await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id));
        var mine = narratives.Single(n => n.IsSupplement);
        var report = narratives.Single(n => !n.IsSupplement);

        await Send(Versioned(new UpdateNarrativeContentCommand(mine.Id, "Follow-up", "Canvass done; two witnesses")));

        // The case path never deletes: even holding records.delete, a user without incident.write is refused by the guard.
        ActAsWithPermissions(DetectiveA, AgencyA, noIncidentWrite.Append(Permissions.RecordsDelete), RoleNames.Investigator);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SoftDeleteNarrativeCommand(mine.Id)));
        Assert.StartsWith("Deleting or restoring this report's narratives", refused.Message);
        ActAsWithPermissions(DetectiveA, AgencyA, noIncidentWrite, RoleNames.Investigator);
        Assert.Equal("incident.supplement.author", (await Assert.ThrowsAsync<DomainException>(() => Send(
            Versioned(new UpdateNarrativeContentCommand(report.Id, "Initial report", "Rewritten"))))).Code);
    }

    [Fact]
    public async Task A_primary_investigator_whose_role_no_longer_works_cases_writes_no_supplement()
    {
        // The case's rule: the agency's Case choice of who writes supplements (post-MVP item 3), as it was before that item.
        await SetSupplementWritingAsync(SupplementWriters.Case);
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);
        await Send(new OpenIncidentCommand(incident.Id));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var caseId = await Send(new OpenCaseCommand(incident.Id));
        await Send(new AssignCaseCommand(caseId, DetectiveA, null, "Property crimes rotation"));

        // Still the case's primary investigator, but the agency took case work from the role: the case page would not
        // let them write there, and neither does the command.
        ActAsWithPermissions(DetectiveA, AgencyA,
            RolePermissions.For(RoleNames.Investigator).Where(p => p != Permissions.CaseWork), RoleNames.Investigator);
        Assert.Equal("incident.supplement.case", (await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Canvass done", AsSupplement: true)))).Code);
    }

    [Fact]
    public async Task A_narrative_shared_with_another_record_stays_frozen_with_its_closed_report()
    {
        var incident = await CreateClosedIncidentAsync();
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var original = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id)));

        // Also attached to an arrest (no command does this today; the rule is decided now).
        await using (var db = CreateDb())
        {
            db.NarrativeLinks.Add(new NarrativeLink(JurisdictionId, original.Id, NarrativeOwnerTypes.Arrest, Guid.NewGuid(), ReportingOfficer, 0));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(original.Id)));
        Assert.Equal("incident.narrative.closed", ex.Code);
    }

    [Fact]
    public async Task A_deleted_drafts_narratives_can_still_be_restored()
    {
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var narrative = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id)));
        await Send(new SoftDeleteNarrativeCommand(narrative.Id));
        await Send(new SoftDeleteIncidentCommand(incident.Id));

        await Send(new RestoreNarrativeCommand(narrative.Id));

        await using var db = CreateDb();
        Assert.False(await db.Narratives.IgnoreQueryFilters().Where(n => n.Id == narrative.Id).Select(n => n.IsDeleted).SingleAsync());
        var add = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "More", "Text")));
        Assert.Equal("incident.narrative.deleted", add.Code);
    }

    [Fact]
    public async Task A_report_cannot_close_while_its_narrative_is_being_edited()
    {
        // The case's rule: the agency's Case choice of who writes supplements (post-MVP item 3), as it was before that item.
        await SetSupplementWritingAsync(SupplementWriters.Case);
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);
        await Send(new OpenIncidentCommand(incident.Id));
        var narrative = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id)));

        // Another officer is still writing the report narrative.
        ActAs(DetectiveA, AgencyA, RoleNames.Officer);
        await Send(new AcquireNarrativeLockCommand(narrative.Id));

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id)));
        Assert.Equal("incident.close.narrative-being-edited", ex.Code);
        Assert.Equal(RecordStatus.Open, await StatusAsync(incident.Id));

        // Once they're done, it closes; a supplement being written doesn't hold it up. Supplements are the case's:
        // the officer, not on the case, may not write one; a supervisor, who works the queue's case, may.
        ActAs(DetectiveA, AgencyA, RoleNames.Officer);
        await Send(new ReleaseNarrativeLockCommand(narrative.Id));
        Assert.Equal("incident.supplement.case", (await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Text", AsSupplement: true)))).Code);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Text", AsSupplement: true));
        var supplement = (await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id))).Single(n => n.IsSupplement);
        await Send(new AcquireNarrativeLockCommand(supplement.Id));

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Send(new CloseIncidentCommand(incident.Id));
        Assert.Equal(RecordStatus.Closed, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task A_supplement_needs_an_opened_report()
    {
        var incident = await CreateDraftIncidentAsync();
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", "Text", AsSupplement: true)));
        Assert.Equal("incident.supplement.draft", ex.Code);
    }

    [Fact]
    public async Task An_archived_report_takes_no_narratives_at_all()
    {
        var incident = await CreateClosedIncidentAsync();
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ArchiveIncidentCommand(incident.Id));

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var narrative = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Late", "Text")));
        var supplement = await Assert.ThrowsAsync<DomainException>(() => Send(
            new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Late", "Text", AsSupplement: true)));

        Assert.Equal("incident.narrative.archived", narrative.Code);
        Assert.Equal("incident.narrative.archived", supplement.Code);
    }

    [Fact]
    public async Task Only_a_supervisor_archives()
    {
        var incident = await CreateClosedIncidentAsync();

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ArchiveIncidentCommand(incident.Id)));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ArchiveIncidentCommand(incident.Id));
        Assert.Equal(RecordStatus.Archived, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task A_supervisor_reopens_a_closed_report_with_a_reason_that_survives_a_rebuild()
    {
        var incident = await CreateClosedIncidentAsync();

        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReopenIncidentCommand(incident.Id, "Typo")));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new ReopenIncidentCommand(incident.Id, "  ")));
        await Send(new ReopenIncidentCommand(incident.Id, "Wrong victim address"));

        await using (var db = CreateDb())
        {
            var rm = await db.IncidentReadModels.SingleAsync(i => i.Id == incident.Id);
            Assert.Equal((nameof(RecordStatus.Open), "Wrong victim address", Sergeant),
                (rm.Status, rm.ReopenReason, rm.ReopenedByUserId));
        }

        // Reopened, the report takes narratives again.
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Correction", "Address is 2310 Park"));

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());
        await using (var db = CreateDb())
        {
            var rm = await db.IncidentReadModels.SingleAsync(i => i.Id == incident.Id);
            Assert.Equal((nameof(RecordStatus.Open), "Wrong victim address", Sergeant),
                (rm.Status, rm.ReopenReason, rm.ReopenedByUserId));
            Assert.NotNull(rm.ReopenedAtUtc);
        }
    }

    // ---- helpers ----

    private async Task<Incident> CreateDraftIncidentAsync()
    {
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId,
            AgencyId = AgencyA,
            Details = new IncidentDetails
            {
                IncidentNum = _numbers.Next("26-"),
                LocalNum = "",
                Description = "Burglary of a business",
                CFSNum = "",
            }
        });

        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident;
    }

    /// <summary>Gives a draft an occurred time, a location and a narrative, the default requirements.</summary>
    private async Task CompleteAsync(Guid incidentId, string narrative = "Rear door forced overnight.")
    {
        ActAs(ReportingOfficer, AgencyA, RoleNames.Officer);
        var location = new LocationFactory().Create(JurisdictionId, "2300 Park", "Plano");
        await using (var db = CreateDb())
        {
            db.Locations.Add(location);
            await db.SaveChangesAsync();
        }

        string number;
        await using (var db = CreateDb())
            number = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).Select(i => i.IncidentNum).SingleAsync();
        await Send(Versioned(new SaveIncidentPageCommand(
            incidentId,
            new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Burglary of a business", CFSNum = "" },
            LocationId: location.Id,
            OccurredOn: new DateTime(2026, 11, 17, 18, 43, 0))));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Initial report", narrative));
    }

    private async Task<Incident> CreateClosedIncidentAsync()
    {
        var incident = await CreateDraftIncidentAsync();
        await CompleteAsync(incident.Id);
        await Send(new OpenIncidentCommand(incident.Id));
        await Send(new CloseIncidentCommand(incident.Id));
        Assert.Equal(RecordStatus.Closed, await StatusAsync(incident.Id));
        return incident;
    }

    private async Task SetRequiredFieldsAsync(string value)
    {
        await using var db = CreateDb();
        var existing = await db.AgencyConfigurations
            .SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.IncidentRequiredFields);
        if (existing is not null)
            db.AgencyConfigurations.Remove(existing);
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, value));
        await db.SaveChangesAsync();
    }

    private async Task<RecordStatus> StatusAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.Status).SingleAsync();
    }
}

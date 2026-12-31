using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.StrikeCaseActivity;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCaseload;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>Step 2 of case management: the activity log, supplements and the "no recent activity" queue.</summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task Investigator_logs_activity_on_own_case_and_it_becomes_the_last_activity()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var performed = DateTime.UtcNow.AddHours(-2);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var entryId = await Send(new LogCaseActivityCommand(caseId, "VictimContact", performed, "Called Jane Roe; she has a doorbell video."));

        var detail = await Send(new GetCaseByIncidentQuery(incident.RecordNumber));
        var entry = Assert.Single(detail!.Activities);
        Assert.Equal(entryId, entry.Id);
        Assert.Equal("Victim contact", entry.TypeLabel);
        Assert.Equal(DetectiveA, entry.PerformedByUserId);
        Assert.False(entry.IsStruck);
        AssertClose(performed, detail.Summary.LastActivityAtUtc);
        Assert.Equal(0, detail.Summary.DaysSinceActivity);
        Assert.False(detail.Summary.IsStalled);

        // The audit trail says what happened, and the summary (victim detail) only among its values, for who may open the case.
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "ActivityLogged");
        Assert.Equal("Case", audit.RecordType);
        Assert.DoesNotContain("Jane Roe", AuditLogValues.WithoutValues(audit.Payload));
        Assert.Contains("Jane Roe", audit.Payload);
        Assert.DoesNotContain("Jane Roe", audit.Message);
    }

    [Fact]
    public async Task Logging_activity_does_not_touch_the_case_row()
    {
        var (_, caseId) = await AssignedCaseAsync(DetectiveA);
        byte[] before;
        await using (var db = CreateDb())
            before = (await db.Cases.IgnoreQueryFilters().SingleAsync(c => c.Id == caseId)).RowVersion;

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Knocked on six doors."));
        await Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Six more."));

        // So a supervisor reassigning the case at the same moment never hits a concurrency conflict.
        await using var reload = CreateDb();
        Assert.Equal(before, (await reload.Cases.IgnoreQueryFilters().SingleAsync(c => c.Id == caseId)).RowVersion);
        Assert.Equal(2, await reload.CaseActivities.IgnoreQueryFilters().CountAsync(a => a.CaseId == caseId));
    }

    [Fact]
    public async Task Only_the_primary_investigator_or_a_supervisor_logs_activity()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);

        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Not my case")));

        ActAs(Dispatcher, AgencyA, RoleNames.Dispatcher);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Dispatch note")));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new LogCaseActivityCommand(caseId, "ProsecutorConference", DateTime.UtcNow, "Discussed charges with the ADA."));

        _directory.Add(OtherAgencySergeant, AgencyB);
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Other agency")));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Single((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Activities);
    }

    [Fact]
    public async Task Activity_type_must_be_an_active_agency_type_and_closed_cases_take_no_entries()
    {
        var (_, caseId) = await AssignedCaseAsync(DetectiveA);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LogCaseActivityCommand(caseId, "Seance", DateTime.UtcNow, "Consulted a psychic")));
        Assert.Contains("activity types", unknown.Message);

        await Assert.ThrowsAsync<DomainException>(() =>
            Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow.AddDays(2), "Future canvass")));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CloseCaseCommand(caseId, CaseDispositions.Unfounded, "No offense occurred."));
        var closed = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Late note")));
        Assert.Equal("case.activity.closed", closed.Code);
    }

    [Fact]
    public async Task An_entry_links_only_to_a_supplement_on_its_own_incident()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var other = await CreateOpenIncidentAsync();

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up supplement", "Interviewed the witness."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, other.Id, "Other report", "Unrelated."));

        Guid mine, theirs;
        await using (var db = CreateDb())
        {
            mine = await db.NarrativeLinks.Where(l => l.OwnerId == incident.Id).Select(l => l.NarrativeId).SingleAsync();
            theirs = await db.NarrativeLinks.Where(l => l.OwnerId == other.Id).Select(l => l.NarrativeId).SingleAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow, "See supplement", theirs)));

        await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", DateTime.UtcNow, "See supplement", mine));
        var entry = Assert.Single((await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!.Activities);
        Assert.Equal(mine, entry.NarrativeId);
        Assert.Equal("Follow-up supplement", entry.NarrativeTitle);
        Assert.NotNull(entry.NarrativeRecordNumber);
    }

    [Fact]
    public async Task Struck_entries_stay_visible_but_stop_counting_as_activity()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var earlier = DateTime.UtcNow.AddDays(-3);

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new LogCaseActivityCommand(caseId, "PawnCheck", earlier, "Checked the pawn database."));
        var mistaken = await Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow, "Wrong case."));

        // Another investigator can't strike it; its author or a supervisor can.
        ActAs(DetectiveB, AgencyA, RoleNames.Investigator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new StrikeCaseActivityCommand(mistaken, "Not yours")));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new StrikeCaseActivityCommand(mistaken, "Logged on the wrong case."));

        var detail = (await Send(new GetCaseByIncidentQuery(incident.RecordNumber)))!;
        var struck = detail.Activities.Single(a => a.Id == mistaken);
        Assert.True(struck.IsStruck);
        Assert.Equal("Wrong case.", struck.Summary);
        Assert.Equal("Logged on the wrong case.", struck.StrikeReason);
        AssertClose(earlier, detail.Summary.LastActivityAtUtc);

        await Assert.ThrowsAsync<DomainException>(() => Send(new StrikeCaseActivityCommand(mistaken, "Again")));
    }

    [Fact]
    public async Task Quiet_cases_show_in_the_no_recent_activity_queue_until_someone_works_them()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var (_, freshId) = await AssignedCaseAsync(DetectiveA);
        await BackdateCaseAsync(caseId, days: 45);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var stalled = Assert.Single(await Send(new GetCasesQuery(CaseQueue.Stalled)));
        Assert.Equal(caseId, stalled.Id);
        Assert.True(stalled.IsStalled);
        Assert.Equal(45, stalled.DaysSinceActivity);
        var counts = await Send(new GetCaseQueueCountsQuery());
        Assert.Equal((1, ConfigurationKeys.DefaultCaseStalledAfterDays), (counts.Stalled, counts.StalledAfterDays));
        Assert.Equal(1, (await Send(new GetCaseloadQuery())).Single(r => r.InvestigatorUserId == DetectiveA).Stalled);

        // Old work, logged late, doesn't count as recent.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new LogCaseActivityCommand(caseId, "Canvass", DateTime.UtcNow.AddDays(-40), "Canvass from last month."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Stalled)));

        // A supplement written today does.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Progress supplement", "Still waiting on the lab."));
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Stalled)));
        Assert.Equal(0, (await Send(new GetCaseQueueCountsQuery())).Stalled);

        // A reassignment restarts the clock: the new investigator isn't blamed for the old silence.
        var (_, handedOver) = await AssignedCaseAsync(DetectiveA);
        await BackdateCaseAsync(handedOver, days: 60);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Contains(await Send(new GetCasesQuery(CaseQueue.Stalled)), r => r.Id == handedOver);
        await Send(new AssignCaseCommand(handedOver, DetectiveB, null, "Transfer"));
        Assert.DoesNotContain(await Send(new GetCasesQuery(CaseQueue.Stalled)), r => r.Id == handedOver);
        Assert.DoesNotContain(await Send(new GetCasesQuery(CaseQueue.Stalled)), r => r.Id == freshId);
    }

    [Fact]
    public async Task The_stalled_threshold_is_an_agency_setting()
    {
        var (_, caseId) = await AssignedCaseAsync(DetectiveA);
        await BackdateCaseAsync(caseId, days: 10);

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty(await Send(new GetCasesQuery(CaseQueue.Stalled)));

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.CaseStalledAfterDays, "7"));
            await db.SaveChangesAsync();
        }

        Assert.Single(await Send(new GetCasesQuery(CaseQueue.Stalled)));
        Assert.Equal(7, (await Send(new GetCaseQueueCountsQuery())).StalledAfterDays);
    }

    [Fact]
    public async Task Rebuild_reproduces_last_activity_from_entries_and_supplements()
    {
        var (incident, caseId) = await AssignedCaseAsync(DetectiveA);
        var (_, quietId) = await AssignedCaseAsync(DetectiveB);
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new LogCaseActivityCommand(caseId, "VideoReview", DateTime.UtcNow.AddDays(-1), "Reviewed store video."));
        var struck = await Send(new LogCaseActivityCommand(caseId, "Other", DateTime.UtcNow, "Typo."));
        await Send(new StrikeCaseActivityCommand(struck, "Typo."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Supplement", "Video shows two suspects."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var before = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();
        Assert.NotNull(before.Single(r => r.Id == caseId).LastActivityAtUtc);
        Assert.Null(before.Single(r => r.Id == quietId).LastActivityAtUtc);

        ActAs(Sergeant, AgencyA, RoleNames.Admin);
        await Send(new RebuildReadModelsCommand());

        var after = (await Send(new GetCasesQuery(CaseQueue.All))).OrderBy(r => r.Id).ToList();
        Assert.Equal(
            before.Select(r => (r.Id, r.LastActivityAtUtc, r.IsStalled)),
            after.Select(r => (r.Id, r.LastActivityAtUtc, r.IsStalled)));
    }

    // ---- helpers ----

    private async Task<(Incident Incident, Guid CaseId)> AssignedCaseAsync(Guid investigator)
    {
        var incident = await CreateOpenIncidentAsync();
        var caseId = await CaseIdAsync(incident.Id);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        await Send(new AssignCaseCommand(caseId, investigator, null, null));
        return (incident, caseId);
    }

    /// <summary>Moves a case's opening and assignment back, as if it had sat untouched for that long.</summary>
    private async Task BackdateCaseAsync(Guid caseId, int days)
    {
        var when = DateTime.UtcNow.AddDays(-days);
        await using var db = CreateDb();
        var c = await db.Cases.IgnoreQueryFilters().SingleAsync(x => x.Id == caseId);
        db.Entry(c).Property(nameof(Case.OpenedAtUtc)).CurrentValue = when;
        db.Entry(c).Property(nameof(Case.AssignedAtUtc)).CurrentValue = when;
        db.Entry(c).Property(nameof(Case.StatusChangedAtUtc)).CurrentValue = when;
        var rm = await db.CaseReadModels.IgnoreQueryFilters().SingleAsync(x => x.Id == caseId);
        db.Entry(rm).Property(nameof(Case.OpenedAtUtc)).CurrentValue = when;
        db.Entry(rm).Property(nameof(Case.AssignedAtUtc)).CurrentValue = when;
        db.Entry(rm).Property(nameof(Case.StatusChangedAtUtc)).CurrentValue = when;
        await db.SaveChangesAsync();
    }

    private static void AssertClose(DateTime expected, DateTime? actual)
    {
        Assert.NotNull(actual);
        Assert.InRange((actual!.Value - expected).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }
}

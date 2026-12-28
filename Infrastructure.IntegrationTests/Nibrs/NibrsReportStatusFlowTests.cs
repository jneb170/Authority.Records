using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Outbox;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// NIBRS report status and resubmission end to end (roadmap 1.2, specification section 5): recording acceptance and
/// deletion, the tracker marking a changed report on each event, the live status on the views, the work queue and
/// its per-source read filtering, through the MediatR pipeline on SQLite.
/// </summary>
public sealed class NibrsReportStatusFlowTests : MasterIndexHarness
{
    private static readonly DateTime ArrestedAt = new(2026, 6, 16, 10, 0, 0);
    private static readonly DateTime Dob = new(1990, 1, 1);
    private static readonly DateOnly AcceptedOn = new(2026, 7, 1);

    private static IncidentOffenseDetails Robbery => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    private static IncidentVictimDetails Victim(string age) => new()
    {
        VictimType = "I", OffenseCodes = ["120"], Age = age, Sex = "F", Race = "W", Injuries = ["N"],
        Relationships = [new NibrsRelationship(1, "ST")],
    };

    /// <summary>A complete robbery, opened, its lock held by the acting user so its segments can change.</summary>
    private async Task<Guid> OpenRobberyAsync()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await CreateIncidentAsync(open: false);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.UpdateDetails(incident.Details, new DateTime(2026, 6, 15, 22, 30, 0), new UserModificationContext(UserA));
            await db.SaveChangesAsync();
        }

        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Robbery));
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, Victim("40")));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        await Send(new AcquireIncidentLockCommand(incidentId));
        return incidentId;
    }

    private async Task<Guid> VictimIdAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).Victims.Single().Id;
    }

    private async Task SetVictimAgeAsync(Guid incidentId, string age) =>
        await Send(new SaveIncidentVictimCommand(incidentId, await VictimIdAsync(incidentId), Victim(age)));

    private async Task<NibrsReportStatusDto> IncidentStatusAsync(Guid incidentId) =>
        (await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!;

    private async Task<NibrsReportStatusDto> AcceptIncidentAsync(Guid incidentId, string? reference = "DPS-0001")
    {
        var shown = await IncidentStatusAsync(incidentId);
        return await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, AcceptedOn, reference));
    }

    private async Task<NibrsReportState?> StoredAsync(NibrsReportSourceKind kind, Guid sourceId)
    {
        await using var db = CreateDb();
        return await db.NibrsReportStates.AsNoTracking().SingleOrDefaultAsync(s => s.SourceKind == kind && s.SourceId == sourceId);
    }

    /// <summary>An opened arrest of a person for disorderly conduct (90C, Group B), with its arrestee fields, its lock held.</summary>
    private async Task<Guid> DisorderlyConductArrestAsync(Guid? person = null, string number = "AR-26-002", DateTime? at = null)
    {
        person ??= await CreateNameAsync("Diaz", "Rosa", Dob);
        var recordNumber = await Send(new CreateArrestCommand(person.Value, at ?? ArrestedAt, [], number));
        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == recordNumber);
            arrest.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }

        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(new UpdateArrestNibrsCommand(arrestId, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "90C", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }));
        return arrestId;
    }

    private static HashSet<string> Holding(params string[] permissions) => [.. permissions];

    private async Task<NibrsReportStatusDto> AcceptArrestAsync(Guid arrestId)
    {
        var shown = (await Send(new GetArrestNibrsQuery(arrestId))).ReportStatus!;
        return await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrestId, shown.CurrentFingerprint!, AcceptedOn, null));
    }

    /// <summary>A report row as stored, whatever agency it is of (read as background work, jurisdiction-wide).</summary>
    private async Task<NibrsReportState?> StoredAnyAgencyAsync(NibrsReportSourceKind kind, Guid sourceId)
    {
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await StoredAsync(kind, sourceId);
        }
        finally
        {
            ActAs(UserA, AgencyA);
        }
    }

    // ---------------------------------------------------------------------

    /// <summary>Records' check after approval (post-MVP item 14): the queue says where the report stands, and lists it all the same.</summary>
    [Fact]
    public async Task The_queue_says_where_Records_check_of_the_report_stands_only_while_the_agency_has_the_check_on()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        await SetVictimAgeAsync(incidentId, "41");
        var approvedAt = new DateTime(2026, 7, 2, 15, 0, 0, DateTimeKind.Utc);
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.ReviewStatus, ReviewStatuses.Approved).SetProperty(i => i.ApprovedAtUtc, approvedAt));

        async Task<(string? State, DateTime? SentBackAtUtc)> MarkAsync()
        {
            var item = Assert.Single((await Send(new GetNibrsWorkQueueQuery())).Items);
            Assert.Equal((incidentId, NibrsReportStatus.ChangedSinceAcceptance), (item.SourceId, item.Status));
            return (item.RecordsCheckState, item.RecordsSentBackAtUtc);
        }

        Assert.Equal((null, null), await MarkAsync());

        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.RecordsReviewFrom, "2026-07-01"));
            await db.SaveChangesAsync();
        }
        Assert.Equal((RecordsCheckStates.Due, null), await MarkAsync());

        var sentBackAt = approvedAt.AddHours(1);
        IncidentRecordsCheck sentBack;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
            sentBack = IncidentRecordsCheck.SentBack(incident, null, UserA, sentBackAt, approvedAt, "The victim's age changed.");
            db.IncidentRecordsChecks.Add(sentBack);
            await db.SaveChangesAsync();
        }
        Assert.Equal((RecordsCheckStates.WithOfficer, sentBackAt), await MarkAsync());

        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
            db.IncidentRecordsChecks.Add(IncidentRecordsCheck.Checked(incident, sentBack, UserA, sentBackAt.AddHours(1), approvedAt));
            await db.SaveChangesAsync();
        }
        Assert.Equal((null, null), await MarkAsync());
    }

    [Fact]
    public async Task A_changed_victim_age_marks_the_accepted_report_and_undoing_it_clears_the_mark()
    {
        var incidentId = await OpenRobberyAsync();

        var before = await IncidentStatusAsync(incidentId);
        Assert.True(before.IsReported);
        Assert.Null(before.Status);

        var accepted = await AcceptIncidentAsync(incidentId);
        Assert.Equal(NibrsReportStatus.Accepted, accepted.Status);
        var stored = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal((NibrsReportStatus.Accepted, "TX0000000", "DPS-0001"), (stored!.Status, stored.AcceptedOri, stored.AcceptedReference));

        await SetVictimAgeAsync(incidentId, "41");

        stored = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, stored!.Status);
        Assert.Contains("Victim", stored.ChangeSummary);
        var view = await IncidentStatusAsync(incidentId);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, view.Status);
        Assert.NotEqual(before.CurrentFingerprint, view.CurrentFingerprint);
        var queued = Assert.Single((await Send(new GetNibrsWorkQueueQuery())).Items);
        Assert.Equal((incidentId, NibrsReportStatus.ChangedSinceAcceptance), (queued.SourceId, queued.Status));

        await SetVictimAgeAsync(incidentId, "40");

        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);
        Assert.Equal(before.CurrentFingerprint, (await IncidentStatusAsync(incidentId)).CurrentFingerprint);
        Assert.Empty((await Send(new GetNibrsWorkQueueQuery())).Items);

        // The audit trail names the report and the segment, never the victim's age.
        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.RecordType == "NibrsReport").OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Equal(["Accepted", "StatusChanged", "StatusChanged"], rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.DoesNotContain("41", r.Message));
        Assert.Contains("DPS-0001", rows[0].Message);
    }

    [Fact]
    public async Task A_voided_incident_needs_deleting_and_recording_the_deletion_marks_it_deleted()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);

        await Send(new VoidIncidentCommand(incidentId, "Entered in error"));

        var stored = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal((NibrsReportStatus.DeletionNeeded, "The incident is voided."), (stored!.Status, stored.ChangeSummary));
        Assert.Equal(NibrsReportStatus.DeletionNeeded, Assert.Single((await Send(new GetNibrsWorkQueueQuery(NibrsReportStatus.DeletionNeeded))).Items).Status);

        var deleted = await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, incidentId, AcceptedOn.AddDays(10)));

        Assert.Equal((NibrsReportStatus.Deleted, (DateOnly?)AcceptedOn.AddDays(10)), (deleted.Status, deleted.DeletedOn));
        Assert.Equal(NibrsReportStatus.Deleted, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);
        Assert.Empty((await Send(new GetNibrsWorkQueueQuery())).Items);
        await Assert.ThrowsAsync<DomainException>(() => Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, incidentId, AcceptedOn.AddDays(10))));
    }

    [Fact]
    public async Task Linking_a_group_b_arrest_to_a_group_a_incident_needs_its_report_deleted_and_changes_the_incidents()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        var arrestId = await DisorderlyConductArrestAsync();

        var groupB = (await Send(new GetArrestNibrsQuery(arrestId))).ReportStatus!;
        Assert.Equal((NibrsReportType.GroupBArrest, true, (NibrsReportStatus?)null), (groupB.ReportType, groupB.IsReported, groupB.Status));
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrestId, groupB.CurrentFingerprint!, AcceptedOn, null));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Arrest, arrestId))!.Status);

        await Send(new LinkArrestToIncidentCommand(arrestId, incidentId));

        var arrestReport = await StoredAsync(NibrsReportSourceKind.Arrest, arrestId);
        Assert.Equal(NibrsReportStatus.DeletionNeeded, arrestReport!.Status);
        // Stored, listed and audited: a reason that does not say an incident is linked.
        Assert.Equal(new NibrsNotReported(NibrsNotReportedReason.ArresteeOnIncident, "").Neutral, arrestReport.ChangeSummary);
        Assert.DoesNotContain("incident", arrestReport.ChangeSummary, StringComparison.OrdinalIgnoreCase);
        var incidentReport = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, incidentReport!.Status);
        Assert.Contains("Arrestee", incidentReport.ChangeSummary);

        // The arrest's own view still shows the Group B report it must have deleted, and, to a reader who may read
        // incidents, why.
        var view = (await Send(new GetArrestNibrsQuery(arrestId))).ReportStatus!;
        Assert.Equal((false, NibrsReportStatus.DeletionNeeded), (view.IsReported, view.Status));
        Assert.Contains("arrestee on a Group A incident", view.NotReportedReason);
        ActWith(Holding(Permissions.ArrestRead, Permissions.NibrsReport));
        var withoutIncidents = (await Send(new GetArrestNibrsQuery(arrestId))).ReportStatus!;
        ActWith(null);
        Assert.DoesNotContain("incident", withoutIncidents.NotReportedReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, (await Send(new GetNibrsWorkQueueQuery())).TotalCount);
    }

    [Fact]
    public async Task The_work_queue_lists_a_report_only_where_the_readers_scope_covers_its_source()
    {
        // Roadmap 1.3, PR 5: a NIBRS report goes with its source for the read scope too. Both written by user A.
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        var arrestId = await DisorderlyConductArrestAsync();
        await AcceptArrestAsync(arrestId);
        await Send(new LinkArrestToIncidentCommand(arrestId, incidentId));
        Assert.Equal(2, (await Send(new GetNibrsWorkQueueQuery())).TotalCount);

        var reader = Holding(Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead);
        ActAs(UserB, AgencyA);
        ActWith(reader, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.Equal([arrestId], (await Send(new GetNibrsWorkQueueQuery())).Items.Select(i => i.SourceId));
        ActWith(reader, new Dictionary<string, PermissionScope> { [Permissions.ArrestRead] = PermissionScope.Assigned });
        Assert.Equal([incidentId], (await Send(new GetNibrsWorkQueueQuery())).Items.Select(i => i.SourceId));

        // Their author reads both at own scope.
        ActAs(UserA, AgencyA);
        ActWith(reader, new Dictionary<string, PermissionScope>
        {
            [Permissions.IncidentRead] = PermissionScope.Own,
            [Permissions.ArrestRead] = PermissionScope.Own,
        });
        Assert.Equal(2, (await Send(new GetNibrsWorkQueueQuery())).TotalCount);
        ActWith(null);
    }

    [Fact]
    public async Task Acceptance_against_a_stale_fingerprint_is_refused_and_records_nothing()
    {
        var incidentId = await OpenRobberyAsync();
        var shown = await IncidentStatusAsync(incidentId);

        await SetVictimAgeAsync(incidentId, "41");

        var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, AcceptedOn, null)));
        Assert.Equal(RecordVersionConflictException.ConflictCode, refused.Code);
        Assert.Null(await StoredAsync(NibrsReportSourceKind.Incident, incidentId));
    }

    [Fact]
    public async Task A_draft_is_not_accepted_and_a_future_date_is_a_validation_error()
    {
        var draftId = await CreateIncidentAsync(open: false);
        var draft = await IncidentStatusAsync(draftId);
        Assert.False(draft.IsReported);
        Assert.Null(draft.CurrentFingerprint);
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, draftId, "v1:00", AcceptedOn, null)));
        Assert.Equal("nibrs.report.not-reported", refused.Code);

        var incidentId = await OpenRobberyAsync();
        var shown = await IncidentStatusAsync(incidentId);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new RecordNibrsAcceptanceCommand(
            NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2), null)));
    }

    [Fact]
    public async Task Another_agencys_record_is_not_found()
    {
        var incidentId = await OpenRobberyAsync();
        var shown = await IncidentStatusAsync(incidentId);
        await AcceptIncidentAsync(incidentId);
        await SetVictimAgeAsync(incidentId, "41");

        ActAs(UserB, AgencyB);
        var accept = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, AcceptedOn, null)));
        Assert.Contains("not found", accept.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, incidentId, AcceptedOn)));
        Assert.Empty((await Send(new GetNibrsWorkQueueQuery())).Items);
        ActAs(UserA, AgencyA);

        Assert.Single((await Send(new GetNibrsWorkQueueQuery())).Items);
    }

    [Fact]
    public async Task The_queue_lists_and_counts_only_reports_whose_source_the_caller_may_read()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        var arrestId = await DisorderlyConductArrestAsync();
        var groupB = (await Send(new GetArrestNibrsQuery(arrestId))).ReportStatus!;
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrestId, groupB.CurrentFingerprint!, AcceptedOn, null));
        await Send(new LinkArrestToIncidentCommand(arrestId, incidentId));
        Assert.Equal(2, (await Send(new GetNibrsWorkQueueQuery())).TotalCount);
        // The queue holds the two work statuses only.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new GetNibrsWorkQueueQuery(NibrsReportStatus.Accepted)));

        // Without arrest.read: the arrest's report is neither listed nor counted.
        ActWith(Holding(Permissions.NibrsReport, Permissions.IncidentRead, Permissions.CitationRead));
        var incidentsOnly = await Send(new GetNibrsWorkQueueQuery());
        Assert.Equal(1, incidentsOnly.TotalCount);
        Assert.Equal(NibrsReportSourceKind.Incident, Assert.Single(incidentsOnly.Items).SourceKind);

        // And recording its deletion is refused as not found.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn)));

        ActWith(Holding(Permissions.NibrsReport, Permissions.ArrestRead));
        Assert.Equal(NibrsReportSourceKind.Arrest, Assert.Single((await Send(new GetNibrsWorkQueueQuery())).Items).SourceKind);

        // Without nibrs.report, no queue at all.
        ActWith(Holding(Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetNibrsWorkQueueQuery()));
        ActWith(null);
    }

    [Fact]
    public async Task With_no_start_moving_the_reported_date_marks_the_accepted_report_and_a_time_on_the_same_day_does_not()
    {
        // Post-MVP item 2: with the start cleared, DE 3 is the date it was reported, with Report Date Indicator R.
        var incidentId = await OpenRobberyAsync();
        await SetTimesAsync(incidentId, new IncidentWhen(null, new DateTime(2026, 6, 16, 14, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(NibrsReportStatus.Accepted, (await AcceptIncidentAsync(incidentId)).Status);

        // Two hours later the same day: the report the state holds is unchanged.
        await SetTimesAsync(incidentId, new IncidentWhen(null, new DateTime(2026, 6, 16, 16, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);

        // The next day: DE 3 moved, so the accepted report needs replacing.
        await SetTimesAsync(incidentId, new IncidentWhen(null, new DateTime(2026, 6, 17, 16, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);
    }

    private async Task SetTimesAsync(Guid incidentId, IncidentWhen when)
    {
        Modules.Records.Domain.ValueObjects.IncidentDetails details;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.UpdateDetails(incident.Details, occurredOn: null, new UserModificationContext(UserA), when: when);
            details = incident.Details;
            await db.SaveChangesAsync();
        }
        // As the request's own dispatch delivers it to the tracker.
        await Publish(new IncidentDetailsUpdatedDomainEvent(incidentId, details));
    }

    [Fact]
    public async Task The_tracker_on_replay_leaves_the_same_result()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        await SetVictimAgeAsync(incidentId, "41");
        var first = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        int AuditRows(Shared.Infrastructure.Persistence.AppDbContext db) =>
            db.AuditLogReadModels.IgnoreQueryFilters().Count(a => a.RecordType == "NibrsReport");
        int before;
        await using (var db = CreateDb())
            before = AuditRows(db);

        // The outbox processor delivers the same events again, and older ones arrive late.
        var victimId = await VictimIdAsync(incidentId);
        await Publish(new IncidentNibrsSegmentChangedDomainEvent(incidentId, IncidentNibrsSegments.Victim, victimId, IncidentNibrsChanges.Updated, "Victim 001", UserA));
        await Publish(new IncidentNibrsSegmentChangedDomainEvent(incidentId, IncidentNibrsSegments.Victim, victimId, IncidentNibrsChanges.Updated, "Victim 001", UserA));
        await Publish(new IncidentDetailsUpdatedDomainEvent(incidentId, new Modules.Records.Domain.ValueObjects.IncidentDetails { IncidentNum = "x", LocalNum = "", Description = "" }));

        var replayed = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal((first!.Status, first.ChangeSummary, first.ChangedAtUtc, first.CurrentFingerprint),
            (replayed!.Status, replayed.ChangeSummary, replayed.ChangedAtUtc, replayed.CurrentFingerprint));
        await using (var db = CreateDb())
            Assert.Equal(before, AuditRows(db));
    }

    [Fact]
    public async Task A_corrected_number_marks_the_accepted_report_and_a_replay_of_the_correction_changes_nothing()
    {
        // Data element 2 changed: the state holds the report under the old number, so it needs replacing.
        var incidentId = await OpenRobberyAsync();
        var accepted = await AcceptIncidentAsync(incidentId);
        string previous;
        await using (var db = CreateDb())
            previous = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).IncidentNum;

        await Send(new CorrectIncidentNumberCommand(incidentId, "26-RENUM1", "Typed the wrong year."));

        var stored = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, stored!.Status);
        var view = await IncidentStatusAsync(incidentId);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, view.Status);
        Assert.NotEqual(accepted.CurrentFingerprint, view.CurrentFingerprint);
        Assert.Equal(incidentId, Assert.Single((await Send(new GetNibrsWorkQueueQuery())).Items).SourceId);

        // The outbox processor delivers the correction again.
        await Publish(new IncidentNumberCorrectedDomainEvent(incidentId, UserA, previous, "26-RENUM1", "Typed the wrong year."));

        var replayed = await StoredAsync(NibrsReportSourceKind.Incident, incidentId);
        Assert.Equal((stored.Status, stored.ChangeSummary, stored.ChangedAtUtc, stored.CurrentFingerprint),
            (replayed!.Status, replayed.ChangeSummary, replayed.ChangedAtUtc, replayed.CurrentFingerprint));
    }

    [Fact]
    public async Task The_record_shows_its_live_status_when_the_stored_one_missed_an_event()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        await SetVictimAgeAsync(incidentId, "41");

        // As if the tracker had missed the change: the stored row says Accepted.
        await using (var db = CreateDb())
        {
            await db.NibrsReportStates.Where(s => s.SourceId == incidentId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, NibrsReportStatus.Accepted).SetProperty(s => s.ChangeSummary, (string?)null));
        }

        Assert.Empty((await Send(new GetNibrsWorkQueueQuery())).Items);
        var view = await IncidentStatusAsync(incidentId);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, view.Status);
        Assert.Contains("Victim", view.ChangeSummary);
    }

    [Fact]
    public async Task Only_a_reader_who_records_acceptance_and_may_open_every_arrestee_gets_the_fingerprint_and_the_arrestee_change()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        var arrestId = await DisorderlyConductArrestAsync();
        await Send(new LinkArrestToIncidentCommand(arrestId, incidentId));
        var full = await IncidentStatusAsync(incidentId);
        Assert.Contains("Arrestee", full.ChangeSummary);

        // Without arrest.read: the status, but no fingerprint to test guesses of the arrestee's DE 47 to 52 against,
        // and no word of which segment changed.
        ActWith(Holding(Permissions.IncidentRead, Permissions.NibrsReport, Permissions.CitationRead));
        var narrowed = await Send(new GetIncidentNibrsQuery(incidentId));
        var queued = Assert.Single((await Send(new GetNibrsWorkQueueQuery())).Items);
        var accept = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RecordNibrsAcceptanceCommand(
            NibrsReportSourceKind.Incident, incidentId, full.CurrentFingerprint!, AcceptedOn, null)));
        ActWith(null);

        Assert.False(Assert.Single(narrowed.Arrestees).CanOpen);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, narrowed.ReportStatus!.Status);
        Assert.Null(narrowed.ReportStatus.CurrentFingerprint);
        Assert.Equal("Changed since the state accepted it.", narrowed.ReportStatus.ChangeSummary);
        Assert.Equal("Changed since the state accepted it.", queued.ChangeSummary);
        Assert.Contains("arrest", accept.Message);

        // Every read but not nibrs.report: still no fingerprint, which is for recording acceptance.
        ActWith(Holding(Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead));
        Assert.Null((await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!.CurrentFingerprint);

        // nibrs.report and every arrestee: the fingerprint and the summary.
        ActWith(Holding(Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.NibrsReport));
        var records = (await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!;
        ActWith(null);
        Assert.Equal(full.CurrentFingerprint, records.CurrentFingerprint);
        Assert.Contains("Arrestee", records.ChangeSummary);
    }

    [Theory]
    [InlineData(NameLinkRecordTypes.IncidentVictim)]
    [InlineData(NameLinkRecordTypes.IncidentOffender)]
    public async Task A_name_link_moved_on_an_incident_segment_is_tracked_when_the_outbox_delivers_it(string recordType)
    {
        // An accepted robbery whose victim, or offender, is a person of the name index.
        var incidentId = await OpenRobberyAsync();
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        Guid segmentId;
        string table;
        if (recordType == NameLinkRecordTypes.IncidentVictim)
        {
            segmentId = await VictimIdAsync(incidentId);
            table = "IncidentVictims";
            await Send(new SaveIncidentVictimCommand(incidentId, segmentId, Victim("40") with { NameId = retired }));
        }
        else
        {
            await using (var db = CreateDb())
                segmentId = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).Offenders.Single().Id;
            table = "IncidentOffenders";
            await Send(new SaveIncidentOffenderCommand(incidentId, segmentId,
                new IncidentOffenderDetails { NameId = retired, Age = "36", Sex = "M", Race = "W" }));
        }
        await AcceptIncidentAsync(incidentId);

        // The merge moves the segment's link and raises NameLinkMovedDomainEvent, which names the incident only as its
        // aggregate. Delivered in process, it finds the report as accepted: the link is not report data.
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);

        // The segment's age then changes in the store with no event of its own, so only a delivery of the merge's event
        // can find the report changed.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET Age = '41' WHERE Id = {{0}}", segmentId));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);

        // The event as the outbox keeps it, read back as the outbox processor reads it, and delivered as the processor
        // delivers one the request's own delivery did not finish, with no signed-in user: the incident (its aggregate
        // id) survives the round trip, so the tracker marks the report.
        IDomainEvent redelivered;
        await using (var db = CreateDb())
        {
            var message = await db.OutboxMessages
                .Where(m => m.Type.Contains(nameof(NameLinkMovedDomainEvent)) && m.Content.Contains(segmentId.ToString()))
                .SingleAsync();
            Assert.True(new DomainEventTypeRegistry(typeof(IDomainEvent).Assembly).TryGet(message.Type, out var type));
            redelivered = (IDomainEvent)System.Text.Json.JsonSerializer.Deserialize(message.Content, type!)!;
        }
        var moved = Assert.IsType<NameLinkMovedDomainEvent>(redelivered);
        Assert.Equal((recordType, segmentId, incidentId), (moved.RecordType, moved.RecordId, moved.AggregateId));

        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await Publish(moved);
        }
        finally
        {
            ActAs(UserA, AgencyA);
        }
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);
    }

    [Fact]
    public async Task On_outbox_delivery_another_agencys_arrest_of_the_same_person_is_never_grouped_in()
    {
        // Two agencies of one jurisdiction share the name index; each arrests the same person on the same day for a
        // Group B offense, and each report is accepted. Agency B's arrest is the earlier one, so a jurisdiction-wide read
        // would make it the primary of A's apprehension and mark A's report for deletion.
        var person = await CreateNameAsync("Diaz", "Rosa", Dob);
        var arrestA = await DisorderlyConductArrestAsync(person, "AR-26-002", ArrestedAt);
        await AcceptArrestAsync(arrestA);
        ActAs(UserB, AgencyB);
        var arrestB = await DisorderlyConductArrestAsync(person, "AR-26-900", ArrestedAt.AddHours(-1));
        await AcceptArrestAsync(arrestB);
        ActAs(UserA, AgencyA);

        // The outbox processor delivers events with no signed-in user: its query filters are jurisdiction-wide.
        ActAs(Guid.Empty, Guid.Empty);
        await Publish(new ArrestNibrsArresteeUpdatedDomainEvent(arrestA, ["DE 47"], UserA));
        await Publish(new ArrestNibrsArresteeUpdatedDomainEvent(arrestB, ["DE 47"], UserB));
        await Publish(new LifecycleStatusChangedDomainEvent<Arrest>(arrestA, RecordStatus.Draft, RecordStatus.Open, UserA, isForced: false));
        ActAs(UserA, AgencyA);

        var a = await StoredAnyAgencyAsync(NibrsReportSourceKind.Arrest, arrestA);
        var b = await StoredAnyAgencyAsync(NibrsReportSourceKind.Arrest, arrestB);
        Assert.Equal((NibrsReportStatus.Accepted, (string?)null), (a!.Status, a.ChangeSummary));
        Assert.Equal((NibrsReportStatus.Accepted, (string?)null), (b!.Status, b.ChangeSummary));
        Assert.Equal((AgencyA, AgencyB), (a.AgencyId, b.AgencyId));
        Assert.Equal(NibrsReportStatus.Accepted, (await Send(new GetArrestNibrsQuery(arrestA))).ReportStatus!.Status);
    }

    // A save marks the events its own delivery finished, and the outbox processor does not deliver those again. In a
    // request the tracker sees one agency. The three tests below: an event that names another agency's record is left
    // to the processor, which does that agency's share; an event of the request's own agency is not delivered twice.

    [Fact]
    public async Task A_merge_that_moves_the_person_of_another_agencys_arrest_is_tracked_for_that_agency_by_the_outbox()
    {
        // Agency B's accepted arrest of a person whose name agency A then merges into another.
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        ActAs(UserB, AgencyB);
        var arrestB = await DisorderlyConductArrestAsync(retired, "AR-26-900");
        await AcceptArrestAsync(arrestB);
        // Its editor is done: a merge does not move the person of a record somebody is editing.
        await Send(new ReleaseArrestLockCommand(arrestB));
        ActAs(UserA, AgencyA);

        // The arrest then changes in the store with no event of its own, so only a delivery of the merge's event that
        // does agency B's share can find its report changed.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE Arrests SET NibrsAge = '37' WHERE Id = {0}", arrestB));

        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

        // In agency A's request the query filters hide agency B's arrest and its report row: nothing of agency B was
        // read or written, and the event that names the arrest is still in the outbox.
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAnyAgencyAsync(NibrsReportSourceKind.Arrest, arrestB))!.Status);
        Assert.Null((await MovedLinkMessageAsync()).ProcessedOnUtc);

        // The processor delivers it with no signed-in user, jurisdiction-wide, and the tracker does agency B's share
        // inside agency B.
        await DeliverOutboxAsync();

        var stored = await StoredAnyAgencyAsync(NibrsReportSourceKind.Arrest, arrestB);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, AgencyB), (stored!.Status, stored.AgencyId));
        Assert.NotNull((await MovedLinkMessageAsync()).ProcessedOnUtc);
        Assert.Equal([AgencyB], await ReportAgenciesAsync());

        async Task<OutboxMessage> MovedLinkMessageAsync()
        {
            await using var db = CreateDb();
            return await db.OutboxMessages.AsNoTracking()
                .SingleAsync(m => m.Type.Contains(nameof(NameLinkMovedDomainEvent)) && m.Content.Contains(arrestB.ToString()));
        }
    }

    [Fact]
    public async Task An_event_that_names_another_agencys_arrest_beside_this_agencys_incident_is_tracked_for_that_agency_by_the_outbox()
    {
        // Agency B's arrest linked to agency A's incident (a link no request of either agency can make; an import or a
        // record moved between agencies leaves one), and both reports accepted.
        var incidentId = await OpenRobberyAsync();
        ActAs(UserB, AgencyB);
        var arrestB = await DisorderlyConductArrestAsync(number: "AR-26-900");
        ActAs(Guid.Empty, Guid.Empty);
        Guid linkId;
        await using (var db = CreateDb())
        {
            var link = new IncidentArrestLink(JurisdictionId, incidentId, arrestB, UserA);
            db.IncidentArrestLinks.Add(link);
            await db.SaveChangesAsync();
            linkId = link.Id;
        }
        ActAs(UserB, AgencyB);
        await AcceptArrestAsync(arrestB);
        ActAs(UserA, AgencyA);
        await AcceptIncidentAsync(incidentId);

        // As above: the arrest changes with no event of its own.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE Arrests SET NibrsAge = '37' WHERE Id = {0}", arrestB));

        // Agency A changes the link, an event that names A's incident and B's arrest. The request does A's share.
        await using (var db = CreateDb())
        {
            (await db.IncidentArrestLinks.SingleAsync(l => l.Id == linkId)).SetReportAsArrestee(false, UserA);
            await db.SaveChangesAsync();
        }
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAnyAgencyAsync(NibrsReportSourceKind.Arrest, arrestB))!.Status);
        Assert.Null((await LinkMessageAsync()).ProcessedOnUtc);

        await DeliverOutboxAsync();

        var stored = await StoredAnyAgencyAsync(NibrsReportSourceKind.Arrest, arrestB);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, AgencyB), (stored!.Status, stored.AgencyId));
        Assert.NotNull((await LinkMessageAsync()).ProcessedOnUtc);
        // One row each, each its own agency's.
        Assert.Equal(AgencyA, (await StoredAnyAgencyAsync(NibrsReportSourceKind.Incident, incidentId))!.AgencyId);
        Assert.Equal(new[] { AgencyA, AgencyB }.Order(), (await ReportAgenciesAsync()).Order());

        async Task<OutboxMessage> LinkMessageAsync()
        {
            await using var db = CreateDb();
            return await db.OutboxMessages.AsNoTracking()
                .SingleAsync(m => m.Type.Contains(nameof(IncidentArrestLinkReportingChangedDomainEvent)) && m.AggregateId == linkId);
        }
    }

    [Fact]
    public async Task An_event_of_this_agencys_own_record_is_tracked_in_the_request_and_not_delivered_again()
    {
        var incidentId = await OpenRobberyAsync();
        await AcceptIncidentAsync(incidentId);
        await SetVictimAgeAsync(incidentId, "41");
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);
        await using (var db = CreateDb())
            Assert.All(await db.OutboxMessages.AsNoTracking().Where(m => m.AggregateId == incidentId).ToListAsync(), m => Assert.NotNull(m.ProcessedOnUtc));

        // The age goes back in the store with no event of its own. A second delivery of the change's event would find
        // the report as accepted again and clear the mark; the processor has nothing of this incident to deliver.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE IncidentVictims SET Age = '40' WHERE Id = {0}", await VictimIdAsync(incidentId)));
        await DeliverOutboxAsync();

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(NibrsReportSourceKind.Incident, incidentId))!.Status);
    }

    /// <summary>The agency of every stored report row, read as background work.</summary>
    private async Task<List<Guid>> ReportAgenciesAsync()
    {
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await db.NibrsReportStates.AsNoTracking().Select(s => s.AgencyId).ToListAsync();
        }
        finally
        {
            ActAs(UserA, AgencyA);
        }
    }

    [Fact]
    public async Task Deleting_the_draft_incident_an_arrest_was_reported_on_makes_it_a_group_b_report_again()
    {
        var arrestId = await DisorderlyConductArrestAsync();
        await AcceptArrestAsync(arrestId);
        var draftId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(draftId, null, "120", Robbery));

        // A draft incident with a Group A offense takes the arrest as its arrestee, reported once it is opened.
        await Send(new LinkArrestToIncidentCommand(arrestId, draftId));
        Assert.Equal(NibrsReportStatus.DeletionNeeded, (await StoredAsync(NibrsReportSourceKind.Arrest, arrestId))!.Status);

        await Send(new SoftDeleteIncidentCommand(draftId));

        var stored = await StoredAsync(NibrsReportSourceKind.Arrest, arrestId);
        Assert.Equal((NibrsReportStatus.Accepted, (string?)null), (stored!.Status, stored.ChangeSummary));
    }

    [Fact]
    public async Task A_deleted_arrests_report_is_deleted_only_by_a_reader_who_could_read_the_arrest()
    {
        var arrestId = await DisorderlyConductArrestAsync();
        await AcceptArrestAsync(arrestId);

        // Only a draft can be deleted now, so a reported record is deleted only by an older rule or an import: as if so.
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(u => u.SetProperty(a => a.IsDeleted, true));
        await Publish(new ArrestSoftDeletedDomainEvent(arrestId, UserA));

        var stored = await StoredAsync(NibrsReportSourceKind.Arrest, arrestId);
        Assert.Equal((NibrsReportStatus.DeletionNeeded, "The record is deleted."), (stored!.Status, stored.ChangeSummary));

        // The deleted arrest is read through every filter but the soft-delete one, so arrest.read is still needed.
        ActWith(Holding(Permissions.NibrsReport, Permissions.IncidentRead, Permissions.CitationRead));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn.AddDays(1))));
        ActWith(Holding(Permissions.NibrsReport, Permissions.ArrestRead));
        var deleted = await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn.AddDays(1)));
        ActWith(null);

        Assert.Equal(NibrsReportStatus.Deleted, deleted.Status);
        Assert.Null(deleted.CurrentFingerprint);
        Assert.Equal(new NibrsNotReported(NibrsNotReportedReason.Deleted, "").Neutral, deleted.NotReportedReason);
    }

    [Fact]
    public async Task A_deleted_records_report_is_listed_and_its_deletion_recorded_by_whoever_nibrs_report_reaches()
    {
        // Roadmap 1.3, PR 5: nibrs.report at own scope reaches the arrest its holder wrote, deleted or not (D42: the records
        // unit records the state's deletion without the arrest's delete permission), and no other.
        var arrestId = await DisorderlyConductArrestAsync();
        await AcceptArrestAsync(arrestId);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(u => u.SetProperty(a => a.IsDeleted, true));
        await Publish(new ArrestSoftDeletedDomainEvent(arrestId, UserA));
        var ownScope = new Dictionary<string, PermissionScope> { [Permissions.NibrsReport] = PermissionScope.Own };
        var reader = Holding(Permissions.NibrsReport, Permissions.ArrestRead);

        ActAs(UserB, AgencyA);
        ActWith(reader, ownScope);
        Assert.DoesNotContain(arrestId, (await Send(new GetNibrsWorkQueueQuery())).Items.Select(i => i.SourceId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn.AddDays(1))));

        ActAs(UserA, AgencyA);
        ActWith(reader, ownScope);
        Assert.Contains(arrestId, (await Send(new GetNibrsWorkQueueQuery())).Items.Select(i => i.SourceId));
        var deleted = await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn.AddDays(1)));
        ActWith(null);
        Assert.Equal(NibrsReportStatus.Deleted, deleted.Status);
    }

    [Fact]
    public async Task A_juvenile_arrests_report_is_listed_and_deleted_only_by_a_reader_who_may_see_the_arrest()
    {
        // The ruling lifts only the deleted-record rule for the state's deletion: a restriction on the source still
        // hides its report (roadmap 1.3, D17), in the queue and from the deletion alike.
        var child = await CreateNameAsync("Diaz", "Leo", ArrestedAt.AddYears(-15));
        var arrestId = await DisorderlyConductArrestAsync(child);
        await AcceptArrestAsync(arrestId);
        await using (var db = CreateDb())
        {
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == arrestId));
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(u => u.SetProperty(a => a.IsDeleted, true));
        }
        await Publish(new ArrestSoftDeletedDomainEvent(arrestId, UserA));
        Assert.Equal(NibrsReportStatus.DeletionNeeded, (await StoredAsync(NibrsReportSourceKind.Arrest, arrestId))!.Status);

        // A clerk who reads arrests and reports to the state, but does not qualify for juvenile records and took no part.
        ActAs(UserB, AgencyA);
        ActWith(Holding(Permissions.NibrsReport, Permissions.ArrestRead));
        Assert.DoesNotContain((await Send(new GetNibrsWorkQueueQuery())).Items, i => i.SourceId == arrestId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn.AddDays(1))));

        // One who qualifies sees it in the queue and records the deletion, without any delete permission.
        ActWith(Holding(Permissions.NibrsReport, Permissions.ArrestRead, Permissions.RestrictedJuvenile));
        Assert.Contains((await Send(new GetNibrsWorkQueueQuery())).Items, i => i.SourceId == arrestId);
        var deleted = await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Arrest, arrestId, AcceptedOn.AddDays(1)));
        ActAs(UserA, AgencyA);
        ActWith(null);

        Assert.Equal(NibrsReportStatus.Deleted, deleted.Status);
    }

    [Fact]
    public async Task Two_first_acceptances_at_once_are_a_conflict_not_a_server_error()
    {
        var incidentId = await OpenRobberyAsync();
        var shown = await IncidentStatusAsync(incidentId);
        await AcceptIncidentAsync(incidentId);

        // Stands in for a second clerk's row committed between this request's read and its save: the row is there for
        // the unique index but hidden from the read (here by the soft-delete filter).
        await using (var db = CreateDb())
            await db.NibrsReportStates.Where(s => s.SourceId == incidentId).ExecuteUpdateAsync(u => u.SetProperty(s => s.IsDeleted, true));

        var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, AcceptedOn, null)));
        Assert.Equal(RecordVersionConflictException.ConflictCode, refused.Code);
    }
}

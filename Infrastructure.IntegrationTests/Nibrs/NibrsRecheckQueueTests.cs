using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Nibrs;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// Roadmap 1.15 PR 5a (Risks 10): a change of a setting the projection reads queues the agency's re-check
/// (<see cref="NibrsRecheckQueueEntry"/>) and the save returns; <see cref="NibrsRecheckWorker"/> re-checks that agency's
/// accepted reports and no other's, keeps the row while a report can't be rebuilt, and answers two changes with one pass.
/// </summary>
public sealed class NibrsRecheckQueueTests : MasterIndexHarness
{
    private static readonly DateOnly AcceptedOn = new(2026, 7, 1);

    private static IncidentOffenseDetails Robbery => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    /// <summary>An opened robbery, its report accepted by the state as it stands, DE 2A answered No.</summary>
    private async Task<Guid> AcceptedRobberyAsync()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Robbery));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.UpdateDetails(incident.Details, new DateTime(2026, 6, 15, 22, 30, 0), new UserModificationContext(Acting.UserId));
            incident.Open(new UserModificationContext(Acting.UserId), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        var shown = (await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!;
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, AcceptedOn, null));
        return incidentId;
    }

    private async Task<NibrsReportState> StoredAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.NibrsReportStates.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleAsync(s => s.SourceKind == NibrsReportSourceKind.Incident && s.SourceId == incidentId);
    }

    private async Task<List<NibrsRecheckQueueEntry>> QueueAsync()
    {
        await using var db = CreateDb();
        return await db.NibrsRecheckQueue.IgnoreQueryFilters().AsNoTracking().OrderBy(q => q.QueuedAtUtc).ToListAsync();
    }

    /// <summary>DE 2A is written only while the agency reports cargo theft: turning it off changes every accepted report's Level 1.</summary>
    private Task StopReportingCargoTheftAsync() =>
        Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "No"));

    [Fact]
    public async Task A_setting_change_queues_one_row_for_its_agency_and_the_save_returns_without_re_checking()
    {
        var incidentId = await AcceptedRobberyAsync();

        await StopReportingCargoTheftAsync();

        // The save's own delivery finished the event (nothing is left to the outbox), queued the agency, and re-checked nothing.
        var row = Assert.Single(await QueueAsync());
        Assert.Equal((AgencyA, 0, (DateTime?)null), (row.AgencyId, row.Attempts, row.RetryAtUtc));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
        await using (var db = CreateDb())
            Assert.All(await db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(nameof(AgencyConfigurationSetDomainEvent))).ToListAsync(),
                m => Assert.NotNull(m.ProcessedOnUtc));

        // The outbox processor has nothing to add; the worker re-checks and lets the row go.
        await DeliverOutboxAsync();
        Assert.Single(await QueueAsync());
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(incidentId)).Status);
        Assert.Empty(await QueueAsync());

        // Nothing queued, nothing to do.
        Assert.Equal(0, await RunNibrsRecheckQueueAsync());
    }

    [Fact]
    public async Task An_agency_with_no_accepted_report_and_a_setting_no_report_follows_queue_nothing()
    {
        // No report accepted: nothing to re-check.
        await StopReportingCargoTheftAsync();
        Assert.Empty(await QueueAsync());

        // With one accepted, the ORI (kept beside a report, never in its fingerprint) and an unchanged value queue nothing.
        await AcceptedRobberyAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000001"));
        await StopReportingCargoTheftAsync();
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task The_pass_re_checks_the_queued_agency_and_no_other()
    {
        var ours = await AcceptedRobberyAsync();
        ActAs(UserB, AgencyB);
        var theirs = await AcceptedRobberyAsync();
        ActAs(UserA, AgencyA);

        // Agency B's row is made stale, so a re-check that reached it would put it back to Accepted.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.NibrsReportStates.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(s => s.SourceId == theirs)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, NibrsReportStatus.ChangedSinceAcceptance)
                    .SetProperty(s => s.ChangeSummary, "Stale on purpose.")));

        await StopReportingCargoTheftAsync();
        Assert.Equal(AgencyA, Assert.Single(await QueueAsync()).AgencyId);
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(ours)).Status);
        var untouched = await StoredAsync(theirs);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, "Stale on purpose."), (untouched.Status, untouched.ChangeSummary));
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task A_second_change_while_queued_is_one_pass()
    {
        var incidentId = await AcceptedRobberyAsync();

        await StopReportingCargoTheftAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "Yes"));
        Assert.Equal(2, (await QueueAsync()).Count);

        // One agency re-checked once, against the settings as they stand: the report is as accepted.
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Empty(await QueueAsync());
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
    }

    [Fact]
    public async Task A_row_queued_after_the_pass_began_is_left_for_the_next()
    {
        var incidentId = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();
        var queued = Assert.Single(await QueueAsync());

        // A pass that began before the row was queued neither reads nor deletes it.
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
        {
            var pass = await NibrsRecheckQueueWork.RunAsync(db, JurisdictionId, AgencyA, queued.QueuedAtUtc.AddTicks(-1),
                NibrsRecheckRetry.Default, NullLogger.Instance, CancellationToken.None);
            Assert.Equal(new NibrsRecheckPass(0, 0, 0, null), pass);
        }
        ActAs(UserA, AgencyA);
        Assert.Single(await QueueAsync());
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);

        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task A_report_that_cannot_be_rebuilt_keeps_the_row_counted_and_tried_again_later_while_the_rest_are_re_checked()
    {
        var broken = await AcceptedRobberyAsync();
        var good = await AcceptedRobberyAsync();
        Guid? location;
        await using (var db = CreateDb())
        {
            location = await db.Incidents.Where(i => i.Id == broken).Select(i => i.LocationId).SingleAsync();
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE Incidents SET LocationId = 'not-a-guid' WHERE Id = {0}", broken));
        }

        await StopReportingCargoTheftAsync();
        var before = DateTime.UtcNow;
        Assert.Equal(0, await RunNibrsRecheckQueueAsync());
        var after = DateTime.UtcNow;

        // The good report was re-checked; the broken one is left as it was; the row stays, counted, with a later try.
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(good)).Status);
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(broken)).Status);
        var row = Assert.Single(await QueueAsync());
        Assert.Equal(1, row.Attempts);
        Assert.InRange(row.RetryAtUtc!.Value, before + NibrsRecheckRetry.Default.First, after + NibrsRecheckRetry.Default.First);

        // Not due yet: the next poll leaves it.
        Assert.Equal(0, await RunNibrsRecheckQueueAsync());
        Assert.Equal(1, Assert.Single(await QueueAsync()).Attempts);

        // Its time comes (moved into the past here) and it is still broken: counted again, and the wait doubles.
        await using (var db = CreateDb())
            Assert.Equal(1, await db.NibrsRecheckQueue.IgnoreQueryFilters()
                .ExecuteUpdateAsync(u => u.SetProperty(q => q.RetryAtUtc, DateTime.UtcNow.AddSeconds(-1))));
        before = DateTime.UtcNow;
        Assert.Equal(0, await RunNibrsRecheckQueueAsync());
        after = DateTime.UtcNow;
        row = Assert.Single(await QueueAsync());
        Assert.Equal(2, row.Attempts);
        Assert.InRange(row.RetryAtUtc!.Value, before + NibrsRecheckRetry.Default.After(2), after + NibrsRecheckRetry.Default.After(2));

        // A change saved while the row waits is due at once, and the one re-check answers both rows: once the record is
        // put right, both go.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "Yes"));
        Assert.Equal(2, (await QueueAsync()).Count);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Incidents.Where(i => i.Id == broken).ExecuteUpdateAsync(u => u.SetProperty(i => i.LocationId, location)));
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Empty(await QueueAsync());
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(good)).Status);
    }

    [Fact]
    public async Task A_pass_that_stops_with_an_error_saves_nothing_of_it_and_counts_the_row_failed()
    {
        var incidentId = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();

        // A report row the re-check can't even read stops the whole pass (not one report's failure).
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE NibrsReportStates SET Status = 'Unknown' WHERE SourceId = {0}", incidentId));

        Assert.Equal(0, await RunNibrsRecheckQueueAsync());
        var row = Assert.Single(await QueueAsync());
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.RetryAtUtc);

        // A pass stopped by another save of a report row in between (a conflict) is tried again after the first wait, its
        // count left as it was: nothing needs putting right.
        ActAs(Guid.Empty, Guid.Empty);
        var before = DateTime.UtcNow;
        await using (var db = CreateDb())
            await NibrsRecheckQueueWork.MarkFailedAsync(db, JurisdictionId, AgencyA, DateTime.UtcNow, NibrsRecheckRetry.Default, conflict: true, CancellationToken.None);
        var after = DateTime.UtcNow;
        ActAs(UserA, AgencyA);
        row = Assert.Single(await QueueAsync());
        Assert.Equal(1, row.Attempts);
        Assert.InRange(row.RetryAtUtc!.Value, before + NibrsRecheckRetry.Default.First, after + NibrsRecheckRetry.Default.First);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(9, 256)]
    [InlineData(10, 360)]
    [InlineData(1000, 360)]
    public void The_wait_doubles_after_each_failure_up_to_the_longest(int attempts, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), NibrsRecheckRetry.Default.After(attempts));
}

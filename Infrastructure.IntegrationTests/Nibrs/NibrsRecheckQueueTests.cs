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

    /// <summary>One pass for agency A that began at <paramref name="nowUtc"/>, as the worker runs it: with no signed-in user.</summary>
    private async Task<NibrsRecheckPass> PassAsync(DateTime nowUtc)
    {
        var (userId, agencyId) = (Acting.UserId, Acting.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await NibrsRecheckQueueWork.RunAsync(db, JurisdictionId, AgencyA, nowUtc, NibrsRecheckRetry.Default, NullLogger.Instance, CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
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
    public async Task A_pass_reads_and_deletes_only_its_own_agencys_rows_and_the_other_agency_is_re_checked_in_its_own()
    {
        var ours = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();
        ActAs(UserB, AgencyB);
        var theirs = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();
        ActAs(UserA, AgencyA);
        // One row for each agency, whichever order the GUIDs sort in.
        Assert.Equal(new[] { AgencyA, AgencyB }.Order(), (await QueueAsync()).Select(q => q.AgencyId).Order());

        // Agency A's pass works A's row only: B's row stays, and B's report is not re-checked.
        var pass = await PassAsync(DateTime.UtcNow);
        Assert.Equal((1, 1), (pass.Rows, pass.Changed));
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(ours)).Status);
        Assert.Equal(AgencyB, Assert.Single(await QueueAsync()).AgencyId);
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(theirs)).Status);

        // The worker finds B's row and re-checks B in its own pass.
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Empty(await QueueAsync());
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(theirs)).Status);
    }

    [Fact]
    public async Task A_second_change_while_queued_is_one_pass()
    {
        var incidentId = await AcceptedRobberyAsync();

        await StopReportingCargoTheftAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsReportsCargoTheft, "Yes"));
        Assert.Equal(2, (await QueueAsync()).Count);

        // One pass works both rows, against the settings as they stand: the report is as accepted.
        Assert.Equal(new NibrsRecheckPass(2, 0, 0, null), await PassAsync(DateTime.UtcNow));
        Assert.Empty(await QueueAsync());
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(incidentId)).Status);
    }

    [Fact]
    public async Task A_pass_deletes_only_the_rows_it_read_and_a_change_queued_meanwhile_waits_for_the_next()
    {
        var incidentId = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();
        var first = Assert.Single(await QueueAsync());

        // A change saved while the pass runs: its row is queued after the pass began, so the pass neither reads nor deletes
        // it, though it re-checks the agency and deletes the row it did read.
        await using (var db = CreateDb())
        {
            db.NibrsRecheckQueue.Add(new NibrsRecheckQueueEntry(JurisdictionId, AgencyA, first.QueuedAtUtc.AddTicks(1)));
            await db.SaveChangesAsync();
        }
        var pass = await PassAsync(first.QueuedAtUtc);
        Assert.Equal((1, 1, 0), (pass.Rows, pass.Changed, pass.Failed));
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(incidentId)).Status);
        var waiting = Assert.Single(await QueueAsync());
        Assert.NotEqual(first.Id, waiting.Id);

        // The next pass answers it.
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Empty(await QueueAsync());
    }

    [Fact]
    public async Task A_setting_event_delivered_by_the_outbox_processor_queues_the_agency_as_the_save_does()
    {
        // A setting event the save's delivery did not finish (a failure there, or one left in the outbox by the previous image)
        // is delivered by the processor, with no user and jurisdiction-wide filters: the tracker queues the agency all the same.
        var incidentId = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();
        await using (var db = CreateDb())
        {
            Assert.Equal(1, await db.NibrsRecheckQueue.IgnoreQueryFilters().ExecuteDeleteAsync());
            Assert.Equal(1, await db.OutboxMessages
                .Where(m => m.Type.Contains(nameof(AgencyConfigurationSetDomainEvent)) && m.Content.Contains(ConfigurationKeys.NibrsReportsCargoTheft))
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.ProcessedOnUtc, (DateTime?)null)));
        }

        await DeliverOutboxAsync();
        var row = Assert.Single(await QueueAsync());
        Assert.Equal((JurisdictionId, AgencyA), (row.JurisdictionId, row.AgencyId));
        Assert.Equal(1, await RunNibrsRecheckQueueAsync());
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(incidentId)).Status);
    }

    [Fact]
    public async Task A_row_queued_after_the_pass_began_is_left_for_the_next()
    {
        var incidentId = await AcceptedRobberyAsync();
        await StopReportingCargoTheftAsync();
        var queued = Assert.Single(await QueueAsync());

        // A pass that began before the row was queued neither reads nor deletes it.
        Assert.Equal(new NibrsRecheckPass(0, 0, 0, null), await PassAsync(queued.QueuedAtUtc.AddTicks(-1)));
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

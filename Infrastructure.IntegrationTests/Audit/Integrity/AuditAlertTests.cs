using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Audit alerts and their acknowledgement (roadmap 1.4 PR 5e; spec, "Alerting" and "Acknowledgement"): a failed write, a
/// break, the sealer behind, the verifier overdue and a key that cannot be read each open an alert in the accounts
/// database, posted to the webhook; an alert is acknowledged only by the scope it belongs to (D20), with a recorded reason;
/// a break acknowledged is a known exception the verifier reports as such and retention may go past (the owner's ruling of
/// 8 December 2026), its record and BreakDetected row kept.
/// </summary>
public sealed class AuditAlertTests : IAsyncLifetime
{
    private AuditIntegrityHarness _h = null!;

    private static readonly Guid Jurisdiction = AuditIntegrityHarness.Jurisdiction;
    private static readonly Guid AgencyA = AuditIntegrityHarness.AgencyA;
    private static readonly Guid AgencyB = AuditIntegrityHarness.AgencyB;
    private static readonly string ChainA = AuditChains.For(AuditCategories.Of(AuditKind.View), Jurisdiction, AgencyA);
    private static readonly string ChainB = AuditChains.For(AuditCategories.Of(AuditKind.View), Jurisdiction, AgencyB);
    private static readonly string RecordsChain = $"records:{Jurisdiction:D}";
    private static readonly AuditIntegrityScope ScopeA = AuditIntegrityScope.Agency(Jurisdiction, AgencyA);
    private static readonly AuditIntegrityScope ScopeB = AuditIntegrityScope.Agency(Jurisdiction, AgencyB);
    private const string Reason = "Checked with the vendor: a test restore, not tampering.";

    /// <summary>Older than the default retention of three years.</summary>
    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-1200);

    public async Task InitializeAsync()
    {
        _h = await AuditIntegrityHarness.SqliteAsync();
        await _h.StartAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private async Task<List<Guid>> WriteOldAsync(Guid? agency, int count, DateTime? at = null)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
            ids.Add(await _h.WriteAccessAsync(agency, subjects: i % 2, at: (at ?? Old).AddMinutes(i)));
        return ids;
    }

    private async Task<HashSet<Guid>> RowIdsAsync()
    {
        await using var db = _h.RawRecords();
        return (await db.AuditLogReadModels.AsNoTracking().Select(r => r.Id).ToListAsync()).ToHashSet();
    }

    private async Task<List<AuditAlert>> AlertsAsync()
    {
        await using var auth = _h.RawAccounts();
        return await auth.AuditAlerts.AsNoTracking().OrderBy(a => a.OpenedUtc).ToListAsync();
    }

    private async Task AlterAsync(Guid id)
    {
        await using var db = _h.RawRecords();
        await db.AuditLogReadModels.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.UserDisplayName, "Someone else"));
    }

    private Task<AuditRetentionResult> RetainAsync() => _h.Retention.ApplyAsync(CancellationToken.None);

    /// <summary>The first run keeps everything and starts the 30-day wait; the clock then moves past it.</summary>
    private async Task ArmAsync()
    {
        Assert.Equal(0, (await RetainAsync()).Removed);
        _h.Clock.Now += TimeSpan.FromDays(31);
    }

    private async Task<T> WithIntegrityAsync<T>(Func<IAuditIntegrity, Task<T>> act)
    {
        await using var scope = _h.Services.CreateAsyncScope();
        return await act(scope.ServiceProvider.GetRequiredService<IAuditIntegrity>());
    }

    private Task<AuditAcknowledgement> AcknowledgeAsync(AuditIntegrityScope scope, Guid alertId, string reason = Reason) =>
        WithIntegrityAsync(i => i.AcknowledgeAsync(scope, alertId, reason, AuditIntegrityHarness.User, CancellationToken.None));

    private async Task<AuditAlert> BreakAlertAsync(string chainId, long sequence)
    {
        var found = Assert.Single(await _h.BreaksAsync(), b => b.ChainId == chainId && b.Sequence == sequence);
        return Assert.Single(await AlertsAsync(), a => a.BreakId == found.Id);
    }

    [Fact]
    public async Task A_break_opens_one_alert_refreshed_while_it_is_found_again_and_posted_once_to_the_webhook()
    {
        _h.Settings[AuditAlertWebhook.UrlSetting] = "https://hooks.example.test/audit";
        _h.Settings[AuditAlertWebhook.HostNameSetting] = "rms-demo";
        await _h.RestartAsync();
        var rows = await WriteOldAsync(AgencyA, 3);
        await _h.SealAllAsync();
        await AlterAsync(rows[1]);

        Assert.Equal(1, (await _h.VerifyAsync(full: true)).NewBreaks);
        var alert = await BreakAlertAsync(ChainA, 2);
        Assert.Equal((AuditAlertKinds.Break, ChainA, 1), (alert.Kind, alert.ChainId, alert.Count));
        Assert.Contains("Altered row at entry 2 of the agency's access log", alert.Detail);
        // The break's own BreakDetected row stands for the alert: no AlertOpened row besides.
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.AlertOpened));

        var again = await _h.VerifyAsync(full: true);
        Assert.Equal((1, 0), (again.Breaks, again.NewBreaks));
        Assert.Equal(2, (await BreakAlertAsync(ChainA, 2)).Count);

        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        var post = Assert.Single(_h.Webhook.Posts);
        Assert.Equal("https://hooks.example.test/audit", post.Uri.ToString());
        // Only the kind, the time and the host: nothing of which log, entry or agency.
        using var body = JsonDocument.Parse(post.Body);
        Assert.Equal(["kind", "openedUtc", "host"], body.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("Break", "rms-demo"), (body.RootElement.GetProperty("kind").GetString(), body.RootElement.GetProperty("host").GetString()));
        Assert.DoesNotContain(Jurisdiction.ToString("D"), post.Body);
        Assert.NotNull((await BreakAlertAsync(ChainA, 2)).NotifiedUtc);
    }

    [Fact]
    public async Task A_webhook_that_fails_is_tried_again_with_a_growing_delay()
    {
        _h.Settings[AuditAlertWebhook.UrlSetting] = "https://hooks.example.test/audit";
        await _h.RestartAsync();
        _h.Webhook.Answer = System.Net.HttpStatusCode.ServiceUnavailable;
        await _h.Alerts.OpenOrRefreshAsync(AuditAlertKinds.VerifierOverdue, null, null, "Overdue.", CancellationToken.None);

        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Single(_h.Webhook.Posts);
        var waiting = Assert.Single(await AlertsAsync());
        Assert.Equal(1, waiting.NotifyAttempts);
        Assert.Null(waiting.NotifiedUtc);

        _h.Clock.Now += TimeSpan.FromSeconds(31);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, _h.Webhook.Posts.Count);
        Assert.Equal(2, Assert.Single(await AlertsAsync()).NotifyAttempts);

        // The second wait is twice the first.
        _h.Webhook.Answer = System.Net.HttpStatusCode.OK;
        _h.Clock.Now += TimeSpan.FromSeconds(31);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, _h.Webhook.Posts.Count);
        _h.Clock.Now += TimeSpan.FromSeconds(30);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Equal(3, _h.Webhook.Posts.Count);
        Assert.NotNull(Assert.Single(await AlertsAsync()).NotifiedUtc);
    }

    [Fact]
    public async Task A_failed_write_opens_an_alert_on_its_log_that_survives_a_restart()
    {
        await WriteOldAsync(AgencyA, 1);
        await using (var db = _h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"AuditTrailEntries\" RENAME TO \"AuditTrailEntriesAway\"");

        await Assert.ThrowsAnyAsync<Exception>(() => _h.WriteAccessAsync(AgencyA));
        await Assert.ThrowsAnyAsync<Exception>(() => _h.WriteAccessAsync(AgencyA));
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);

        await using (var db = _h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"AuditTrailEntriesAway\" RENAME TO \"AuditTrailEntries\"");
        await _h.RestartAsync();

        var alert = Assert.Single(await AlertsAsync(), a => a.Kind == AuditAlertKinds.WriteFailed && a.ChainId == ChainA);
        Assert.Equal(2, alert.Count);
        Assert.Contains("ViewThingQuery", alert.Detail);
        Assert.Null(alert.AcknowledgedUtc);
        // Its AlertOpened row could not be written either, so that failure opened the change log's own alert in the same flush.
        Assert.Contains(await AlertsAsync(), a => a.Kind == AuditAlertKinds.WriteFailed && a.ChainId == RecordsChain);

        // The agency's audit managers see and acknowledge their log's alert; another agency neither.
        var a = AuditStatusViews.For(ScopeA, await WithIntegrityAsync(i => i.ReadAsync(ScopeA, CancellationToken.None)));
        Assert.Contains(a.Alerts, x => x.Id == alert.Id && x.Acknowledgeable);
        Assert.False(a.Healthy);
        var b = AuditStatusViews.For(ScopeB, await WithIntegrityAsync(i => i.ReadAsync(ScopeB, CancellationToken.None)));
        Assert.DoesNotContain(b.Alerts, x => x.Id == alert.Id);
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(ScopeB, alert.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, alert.Id)).Outcome);
    }

    [Fact]
    public async Task Acknowledging_a_break_records_it_and_lets_retention_remove_the_entries_after_it_keeping_its_record()
    {
        var old = await WriteOldAsync(AgencyA, 6);
        await _h.SealAllAsync();
        await AlterAsync(old[3]);
        await _h.VerifyAsync(full: true);
        await ArmAsync();
        Assert.Equal(3, (await RetainAsync()).Removed);

        var alert = await BreakAlertAsync(ChainA, 4);
        var acknowledged = await AcknowledgeAsync(ScopeA, alert.Id);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, acknowledged.Outcome);

        // Recorded first, with its reason, in the jurisdiction's never-purged change log, as the agency's.
        var row = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged));
        Assert.Equal((RecordsChain, AgencyA, AuditIntegrityHarness.User), (AuditChains.For(row.Category, row.JurisdictionId, row.AgencyId), row.AgencyId, row.UserId));
        Assert.Contains("altered row at entry 4 of the agency's access log", row.Message);
        Assert.Contains(Reason, row.Message);
        var found = Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 4);
        Assert.Equal((AuditIntegrityHarness.User, Reason), (found.AcknowledgedByUserId, found.AcknowledgedReason));
        Assert.Null(Assert.Single(await AlertsAsync()).OpenKey);

        // The verifier still checks the entry, reports the break as acknowledged, and passes.
        var verified = await _h.VerifyAsync(full: true);
        Assert.Equal((0, 1), (verified.Breaks, verified.Acknowledged));
        Assert.Contains("acknowledged as known exceptions", Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed)).Message);
        Assert.Single(await AlertsAsync());

        // Retention goes on past it: the altered entry and the entries after it, all past the cutoff, go.
        Assert.Equal(3, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(old, id => Assert.DoesNotContain(id, left));
        var applied = (await _h.IntegrityRowsAsync(IntegrityActions.RetentionApplied)).OrderBy(r => r.OccurredOnUtc).Last();
        Assert.Contains("1 of them the entries of breaks acknowledged as known exceptions, whose records stay", applied.Message);

        // The break's record and its BreakDetected row stay; the chain verifies from its new checkpoint.
        Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 4);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected), r => r.Message.Contains("at entry 4"));
        await _h.SealAllAsync();
        var after = await _h.VerifyAsync(full: true);
        Assert.Equal((0, 0), (after.Breaks, after.NewBreaks));
    }

    [Fact]
    public async Task A_broken_entry_goes_only_with_a_later_entry_past_the_cutoff_and_an_unacknowledged_break_still_stops_retention()
    {
        var old = await WriteOldAsync(AgencyA, 6);
        await _h.SealAllAsync();
        await AlterAsync(old[1]);
        await AlterAsync(old[3]);
        await _h.VerifyAsync(full: true);
        await ArmAsync();
        Assert.Equal(1, (await RetainAsync()).Removed);

        // Only the first break is acknowledged: retention passes it and stops at the second.
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 2)).Id)).Outcome);
        Assert.Equal(2, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(old.Take(3), id => Assert.DoesNotContain(id, left));
        Assert.All(old.Skip(3), id => Assert.Contains(id, left));

        // The second acknowledged, the entries after it are not past the cutoff: its altered entry, whose own time cannot be
        // trusted, waits for a later entry that is.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[4] || r.Id == old[5]).ExecuteDeleteAsync();
        await _h.WriteAccessAsync(AgencyA);
        await _h.SealAllAsync();
        await _h.VerifyAsync(full: true);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 4)).Id)).Outcome);
        Assert.Equal(0, (await RetainAsync()).Removed);
        Assert.Contains(old[3], await RowIdsAsync());
    }

    [Fact]
    public async Task Rows_inserted_after_an_acknowledged_run_are_a_break_of_their_own_and_stop_retention()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        var first = await InsertUnauthenticatedAsync(2, Old.AddHours(1));
        await WriteOldAsync(AgencyA, 2, Old.AddHours(2));
        await _h.SealAllAsync();
        var second = await InsertUnauthenticatedAsync(2, Old.AddHours(3));
        await WriteOldAsync(AgencyA, 1, Old.AddHours(4));
        await _h.SealAllAsync();
        await _h.VerifyAsync(full: true);
        await ArmAsync();

        var runs = (await _h.BreaksAsync()).Where(b => b.ChainId == ChainA && b.Kind == AuditBreakKinds.UnauthenticatedInsert).OrderBy(b => b.Sequence).ToList();
        Assert.Equal([3L, 7L], runs.Select(b => b.Sequence));
        var alert = Assert.Single(await AlertsAsync(), a => a.BreakId == runs[0].Id);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, alert.Id)).Outcome);

        Assert.Equal(6, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(first, id => Assert.DoesNotContain(id, left));
        Assert.All(second, id => Assert.Contains(id, left));
    }

    [Fact]
    public async Task An_acknowledged_run_never_covers_a_later_run_whose_break_is_not_recorded_yet()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        var first = await InsertUnauthenticatedAsync(2, Old.AddHours(1));
        await WriteOldAsync(AgencyA, 2, Old.AddHours(2));
        await _h.SealAllAsync();
        var second = await InsertUnauthenticatedAsync(2, Old.AddHours(3));
        await WriteOldAsync(AgencyA, 1, Old.AddHours(4));
        await _h.SealAllAsync();
        await ArmAsync();

        // The later run's break is not recorded (the sealer's report of it failed, and no verification has run since).
        var runs = (await _h.BreaksAsync()).Where(b => b.ChainId == ChainA && b.Kind == AuditBreakKinds.UnauthenticatedInsert).OrderBy(b => b.Sequence).ToList();
        await using (var auth = _h.RawAccounts())
        {
            await auth.AuditAlerts.Where(a => a.BreakId == runs[1].Id).ExecuteDeleteAsync();
            await auth.AuditChainBreaks.Where(b => b.Id == runs[1].Id).ExecuteDeleteAsync();
        }
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 3)).Id)).Outcome);

        // The earlier run's break is the nearest of its kind, but outside the later run: retention stops at the later run.
        Assert.Equal(6, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(first, id => Assert.DoesNotContain(id, left));
        Assert.All(second, id => Assert.Contains(id, left));
    }

    [Fact]
    public async Task An_entry_rewritten_after_its_break_was_acknowledged_reopens_the_break_and_stops_retention()
    {
        var old = await WriteOldAsync(AgencyA, 6);
        await _h.SealAllAsync();
        await AlterAsync(old[2]);
        await _h.VerifyAsync(full: true);
        var alert = await BreakAlertAsync(ChainA, 3);
        Assert.NotNull(Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 3).EntryFingerprint);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, alert.Id)).Outcome);
        var before = await _h.VerifyAsync(full: true);
        Assert.Equal((0, 1), (before.Breaks, before.Acknowledged));

        // Someone with the records database alone rewrites the acknowledged entry, its digest recomputed (it has no key).
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[2]).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Message, "Viewed nothing at all.").SetProperty(r => r.UserId, Guid.NewGuid()));
        await using (var db = _h.RawRecords())
        {
            var row = await db.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.Id == old[2]);
            var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, []));
            await db.AuditLogReadModels.Where(r => r.Id == old[2]).ExecuteUpdateAsync(set => set.SetProperty(r => r.ContentDigest, digest));
        }

        // Retention, before any verification, does not take the rewritten entry as acknowledged.
        await ArmAsync();
        Assert.Equal(2, (await RetainAsync()).Removed);
        Assert.Contains(old[2], await RowIdsAsync());

        // The verifier reopens the break: a new alert, its BreakDetected row, and no verification passed.
        var found = await _h.VerifyAsync(full: true);
        Assert.Equal((1, 1), (found.Breaks, found.NewBreaks));
        var reopened = Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 3);
        Assert.Null(reopened.AcknowledgedUtc);
        Assert.StartsWith("(Reopened: its entries changed after it was acknowledged", reopened.Detail);
        Assert.Contains(await AlertsAsync(), a => a.BreakId == reopened.Id && a.AcknowledgedUtc == null);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected), r => r.Message.Contains("is open again"));
        // The earlier acknowledgement stays in the trail.
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged));
    }

    [Fact]
    public async Task An_open_key_put_back_on_an_acknowledged_alert_takes_in_no_later_alert()
    {
        var (overdue, _) = await _h.Alerts.OpenOrRefreshAsync(AuditAlertKinds.VerifierOverdue, null, null, "Overdue.", CancellationToken.None);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(AuditIntegrityScope.Everything, overdue.Id)).Outcome);
        await using (var auth = _h.RawAccounts())
            await auth.AuditAlerts.Where(a => a.Id == overdue.Id).ExecuteUpdateAsync(set => set.SetProperty(a => a.OpenKey, "VerifierOverdue||"));

        var (again, opened) = await _h.Alerts.OpenOrRefreshAsync(AuditAlertKinds.VerifierOverdue, null, null, "Overdue again.", CancellationToken.None);

        Assert.True(opened);
        Assert.NotEqual(overdue.Id, again.Id);
        Assert.Equal(2, (await _h.IntegrityRowsAsync(IntegrityActions.AlertOpened)).Count);
        Assert.Null(Assert.Single(await AlertsAsync(), a => a.Id == overdue.Id).OpenKey);
    }

    [Fact]
    public async Task An_acknowledgement_whose_row_cannot_be_written_is_not_made()
    {
        var old = await WriteOldAsync(AgencyA, 3);
        await _h.SealAllAsync();
        await AlterAsync(old[1]);
        await _h.VerifyAsync(full: true);
        var alert = await BreakAlertAsync(ChainA, 2);
        await using (var db = _h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"AuditTrailEntries\" RENAME TO \"AuditTrailEntriesAway\"");

        await Assert.ThrowsAsync<AuditUnavailableException>(() => AcknowledgeAsync(ScopeA, alert.Id));

        await using (var db = _h.RawRecords())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"AuditTrailEntriesAway\" RENAME TO \"AuditTrailEntries\"");
        Assert.Null(Assert.Single(await AlertsAsync(), a => a.Id == alert.Id).AcknowledgedUtc);
        Assert.Null(Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 2).AcknowledgedUtc);
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged));
    }

    [Fact]
    public async Task An_on_demand_verification_writes_no_row_saying_nothing_was_found_and_an_open_gap_that_grows_is_said_again()
    {
        var old = await WriteOldAsync(AgencyA, 8);
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[2]).ExecuteDeleteAsync();
        await _h.VerifyAsync(full: true);
        var passed = (await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed)).Count;
        await _h.WriteAccessAsync(AgencyA);
        await _h.SealAllAsync();
        Assert.True(await WithIntegrityAsync(i => i.VerifyAsync(ScopeA, CancellationToken.None)));
        Assert.Equal(passed, (await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed)).Count);

        // The gap, still open, grows: recorded further, and said again.
        var detected = (await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected)).Count;
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[3] || r.Id == old[4]).ExecuteDeleteAsync();
        await _h.VerifyAsync(full: true);
        Assert.Equal(5L, Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 3).ThroughSequence);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected), r => r.Message.Contains("now reaches entry 5"));
        Assert.Equal(detected + 1, (await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected)).Count);
    }

    [Fact]
    public async Task A_gaps_scope_cleared_by_hand_covers_only_its_own_entry_and_its_record_still_checks_out_as_before_PR_5e()
    {
        var old = await WriteOldAsync(AgencyA, 8);
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[2] || r.Id == old[3] || r.Id == old[4]).ExecuteDeleteAsync();
        await _h.VerifyAsync(full: true);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 3)).Id)).Outcome);

        // The scope's MAC taken off (an image from before PR 5e never sets one): the record's own MAC, of the form PR 5d
        // checks, still holds, so that image finds it genuine; this one trusts its extent no further than its own entry.
        await using (var auth = _h.RawAccounts())
            await auth.AuditChainBreaks.ExecuteUpdateAsync(set => set.SetProperty(b => b.ScopeMac, (string?)null));
        var record = Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 3);
        Assert.True(await AuditBreakReporter.ChecksOutAsync(_h.Keys, record, CancellationToken.None));

        var found = await _h.VerifyAsync(full: true);
        Assert.Equal(1, found.NewBreaks);
        Assert.Equal(5L, Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 4).ThroughSequence);
    }

    [Fact]
    public async Task Rows_added_onto_an_acknowledged_run_are_a_break_of_their_own()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        await InsertUnauthenticatedAsync(2, Old.AddHours(1));
        await _h.SealAllAsync();
        await _h.VerifyAsync(full: true);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 3)).Id)).Outcome);

        // More rows written outside the application, sealed right after the acknowledged run: the sealer reports them.
        var added = await InsertUnauthenticatedAsync(2, Old.AddHours(2));
        await _h.SealAllAsync();
        var appended = Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 5);
        Assert.Equal(AuditBreakKinds.UnauthenticatedInsert, appended.Kind);
        Assert.Contains(await AlertsAsync(), a => a.BreakId == appended.Id && a.AcknowledgedUtc == null);
        await WriteOldAsync(AgencyA, 1, Old.AddHours(3));
        await _h.SealAllAsync();

        // A full verification counts them as open, and retention stops at them, keeping the acknowledged run before them too.
        var verified = await _h.VerifyAsync(full: true);
        Assert.True(verified.Breaks > 0);
        Assert.Equal(1, verified.Acknowledged);
        await ArmAsync();
        Assert.Equal(2, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(added, id => Assert.Contains(id, left));
    }

    [Fact]
    public async Task A_second_entry_slipped_into_a_place_stops_retention_while_its_break_is_open()
    {
        var old = await WriteOldAsync(AgencyA, 4);
        await _h.SealAllAsync();
        AuditLogReadModel genuine;
        await using (var read = _h.RawRecords())
            genuine = await read.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.ChainId == ChainA && r.ChainSequence == 2);
        var inserted = await _h.InsertWithoutMacAsync(Old.AddSeconds(30));
        await using (var db = _h.RawRecords())
        {
            await db.Database.ExecuteSqlRawAsync("DROP INDEX \"IX_AuditTrailEntries_ChainId_ChainSequence\"");
            await db.AuditLogReadModels.Where(r => r.Id == inserted).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.ChainId, ChainA).SetProperty(r => r.ChainSequence, 2)
                .SetProperty(r => r.PreviousHash, genuine.PreviousHash).SetProperty(r => r.Hash, genuine.Hash));
        }
        await _h.VerifyAsync(full: true);

        // Every break at entry 2 acknowledged but the shared place.
        var atTwo = (await _h.BreaksAsync()).Where(b => b.ChainId == ChainA && b.Sequence == 2).ToList();
        Assert.Contains(atTwo, b => b.Kind == AuditBreakKinds.UnauthenticatedInsert);
        foreach (var other in atTwo.Where(b => b.Kind != AuditBreakKinds.UnauthenticatedInsert))
        {
            var alert = Assert.Single(await AlertsAsync(), a => a.BreakId == other.Id);
            Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, alert.Id)).Outcome);
        }

        await ArmAsync();
        Assert.True((await RetainAsync()).Removed <= 2);
        var left = await RowIdsAsync();
        Assert.Contains(inserted, left);
        Assert.All(old.Skip(2), id => Assert.Contains(id, left));
    }

    [Fact]
    public void Each_of_a_breaks_two_MACs_is_a_concurrency_token()
    {
        // An acknowledgement changes the record's MAC; a run recording the break further changes only its scope's: each save
        // must be refused when the other came first (review round 3).
        using var auth = _h.RawAccounts();
        var entity = auth.Model.FindEntityType(typeof(AuditChainBreak))!;
        Assert.True(entity.FindProperty(nameof(AuditChainBreak.Mac))!.IsConcurrencyToken);
        Assert.True(entity.FindProperty(nameof(AuditChainBreak.ScopeMac))!.IsConcurrencyToken);
    }

    private async Task<List<Guid>> InsertUnauthenticatedAsync(int count, DateTime at)
    {
        var ids = new List<Guid>();
        await using var db = _h.RawRecords();
        for (var i = 0; i < count; i++)
        {
            var row = AuditLogReadModel.CreateAccess(new AuditAccessEntry
            {
                Category = AuditCategories.Of(AuditKind.View), ActionType = nameof(AuditKind.View), EventType = "ViewThing",
                Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = at.AddMinutes(i),
                JurisdictionId = Jurisdiction, AgencyId = AgencyA, Source = AuditSources.Web,
                Message = "Viewed a thing.", Payload = "{}",
            }, null);
            db.AuditLogReadModels.Add(row);
            ids.Add(row.Id);
        }
        await db.SaveChangesAsync();
        return ids;
    }

    [Fact]
    public async Task Each_alert_is_acknowledged_only_by_its_own_scope_and_only_once()
    {
        var a = await WriteOldAsync(AgencyA, 2);
        var b = await WriteOldAsync(AgencyB, 2);
        var change = await _h.WriteChangeAsync(Old);
        await _h.SealAllAsync();
        await AlterAsync(a[0]);
        await AlterAsync(b[0]);
        await AlterAsync(change);
        await _h.VerifyAsync(full: true);
        var alertA = await BreakAlertAsync(ChainA, 1);
        var alertRecords = await BreakAlertAsync(RecordsChain, 1);

        // Another agency's, a shared log's (Super's), and none at all read the same.
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(ScopeB, alertA.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(ScopeA, alertRecords.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(AuditIntegrityScope.Everything, alertA.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(ScopeA, Guid.NewGuid())).Outcome);
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged));

        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(AuditIntegrityScope.Everything, alertRecords.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, alertA.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.AlreadyAcknowledged, (await AcknowledgeAsync(ScopeA, alertA.Id)).Outcome);
        Assert.Equal(2, (await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged)).Count);
        var super = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged), r => r.AgencyId is null);
        Assert.Equal(Jurisdiction, super.JurisdictionId);
    }

    [Fact]
    public async Task An_alert_or_break_record_altered_by_hand_cannot_move_into_an_agencys_reach_or_be_signed_again()
    {
        var b = await WriteOldAsync(AgencyB, 2);
        var change = await _h.WriteChangeAsync(Old);
        await _h.SealAllAsync();
        await AlterAsync(b[0]);
        await AlterAsync(change);
        await _h.VerifyAsync(full: true);
        var shared = await BreakAlertAsync(RecordsChain, 1);
        var alertB = await BreakAlertAsync(ChainB, 1);

        // A shared alert moved to agency A's log by hand fails its MAC: agency A cannot acknowledge it.
        await using (var auth = _h.RawAccounts())
            await auth.AuditAlerts.Where(x => x.Id == shared.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ChainId, ChainA));
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(ScopeA, shared.Id)).Outcome);
        var status = AuditStatusViews.For(AuditIntegrityScope.Everything, await WithIntegrityAsync(i => i.ReadAsync(AuditIntegrityScope.Everything, CancellationToken.None)));
        Assert.Contains(status.Alerts, x => x.Id == shared.Id && x.RecordAltered);

        // Super may close it (it no longer says whose it is), but that closes the alert alone: the agency-or-shared break it
        // names is not acknowledged, and the monitor gives the break, still open, an alert of its own.
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(AuditIntegrityScope.Everything, shared.Id)).Outcome);
        Assert.Null(Assert.Single(await _h.BreaksAsync(), x => x.Id == shared.BreakId).AcknowledgedUtc);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Contains(await AlertsAsync(), x => x.BreakId == shared.BreakId && x.AcknowledgedUtc == null && x.ChainId == RecordsChain);

        // A break record moved to another entry by hand is not signed again by an acknowledgement.
        await using (var auth = _h.RawAccounts())
            await auth.AuditChainBreaks.Where(x => x.Id == alertB.BreakId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Sequence, 2L));
        Assert.Equal(AuditAcknowledgementOutcome.BreakRecordAltered, (await AcknowledgeAsync(ScopeB, alertB.Id)).Outcome);
        Assert.Null(Assert.Single(await _h.BreaksAsync(), x => x.Id == alertB.BreakId).AcknowledgedUtc);
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.AlertAcknowledged));
    }

    [Fact]
    public async Task An_agency_sees_its_own_log_in_full_and_the_logs_it_shares_only_as_healthy_or_not()
    {
        var a = await WriteOldAsync(AgencyA, 2);
        var b = await WriteOldAsync(AgencyB, 2);
        var change = await _h.WriteChangeAsync(Old);
        await _h.SealAllAsync();
        await AlterAsync(b[1]);
        await AlterAsync(change);
        await _h.VerifyAsync(full: true);

        var view = AuditStatusViews.For(ScopeA, await WithIntegrityAsync(i => i.ReadAsync(ScopeA, CancellationToken.None)));
        var own = Assert.Single(view.Logs);
        Assert.Equal((ChainA, true), (own.ChainId, own.Healthy));
        // Not how many entries it has, which is a custodian's of records to know (roadmap 1.20 PR 10d).
        Assert.Equal((false, null, null), (view.ShowsEntryNumbers, own.SealedThrough, own.VerifiedThrough));
        Assert.Empty(view.Alerts);
        Assert.False(view.Healthy);
        Assert.Contains(view.SharedLogs, s => s.Name == "The jurisdiction's change log" && !s.Healthy);
        Assert.Contains(view.SharedLogs, s => s.Name == "The system's access log" && s.Healthy);
        // Nothing of agency B's log, nor the detail of the shared break.
        var json = JsonSerializer.Serialize(view);
        Assert.DoesNotContain(ChainB, json);
        Assert.DoesNotContain(RecordsChain, json);

        var super = AuditStatusViews.For(AuditIntegrityScope.Everything, await WithIntegrityAsync(i => i.ReadAsync(AuditIntegrityScope.Everything, CancellationToken.None)));
        Assert.Contains(super.Logs, l => l.ChainId == ChainA && l is { SealedThrough: 2L, VerifiedThrough: 2L });
        Assert.Contains(super.Logs, l => l.ChainId == ChainB && !l.Healthy && l.OpenBreaks.Single().Sequence == 2);
        Assert.Contains(super.Alerts, x => x.ChainId == RecordsChain && x.Acknowledgeable);
        Assert.Contains(super.Alerts, x => x.ChainId == ChainB && !x.Acknowledgeable);
        Assert.Empty(super.SharedLogs);
        Assert.NotNull(super.LastVerificationUtc);
    }

    [Fact]
    public async Task An_on_demand_verification_reads_only_what_is_new_in_the_agencys_logs()
    {
        await WriteOldAsync(AgencyA, 2);
        await WriteOldAsync(AgencyB, 2);
        await _h.WriteChangeAsync(Old);
        await _h.SealAllAsync();

        // A chain never verified would be read from its start: left to the scheduled run.
        Assert.True(await WithIntegrityAsync(i => i.VerifyAsync(ScopeA, CancellationToken.None)));
        await using (var auth = _h.RawAccounts())
            Assert.Empty(await auth.AuditChainVerifications.ToListAsync());

        await _h.VerifyAsync();
        await using (var auth = _h.RawAccounts())
            await auth.AuditVerifierRuns.ExecuteDeleteAsync();
        await WriteOldAsync(AgencyA, 1, Old.AddDays(1));
        await WriteOldAsync(AgencyB, 1, Old.AddDays(1));
        await _h.WriteChangeAsync(Old.AddDays(1));
        await _h.SealAllAsync();
        Assert.True(await WithIntegrityAsync(i => i.VerifyAsync(ScopeA, CancellationToken.None)));

        await using var after = _h.RawAccounts();
        var progress = await after.AuditChainVerifications.AsNoTracking().ToDictionaryAsync(v => v.ChainId, v => v.VerifiedSequence);
        Assert.Equal((3L, 2L, 2L), (progress[ChainA], progress[ChainB], progress[RecordsChain]));
        // Not the scheduled run: it records no completed run, so an overdue scheduled verification is still found.
        Assert.Empty(await after.AuditVerifierRuns.ToListAsync());
    }

    [Fact]
    public async Task Rows_deleted_next_to_an_acknowledged_gap_are_a_break_of_their_own_and_stop_retention()
    {
        var old = await WriteOldAsync(AgencyA, 10);
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[3]).ExecuteDeleteAsync();
        await _h.VerifyAsync(full: true);
        var gap = Assert.Single(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.MissingRows);
        Assert.Equal((4L, 4L), (gap.Sequence, gap.ThroughSequence));
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 4)).Id)).Outcome);
        var acknowledged = await _h.VerifyAsync(full: true);
        Assert.Equal((0, 1), (acknowledged.Breaks, acknowledged.Acknowledged));
        var passed = (await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed)).Count;

        // Someone with the records database deletes the entries after the acknowledged gap: the gap now starts at the same
        // place, but reaches further, and the rest is a new break with its own alert.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[4] || r.Id == old[5] || r.Id == old[6]).ExecuteDeleteAsync();
        var found = await _h.VerifyAsync(full: true);
        Assert.Equal((1, 1), (found.Breaks, found.NewBreaks));
        var past = Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 5);
        Assert.Equal((AuditBreakKinds.MissingRows, 7L), (past.Kind, past.ThroughSequence));
        Assert.Contains(await AlertsAsync(), a => a.BreakId == past.Id && a.AcknowledgedUtc == null);
        Assert.Equal(passed, (await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed)).Count);

        // Retention passes the acknowledged part only.
        await ArmAsync();
        Assert.Equal(3, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(old.Skip(7), id => Assert.Contains(id, left));

        // Acknowledged too, retention takes the whole gap in.
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 5)).Id)).Outcome);
        Assert.Equal(3, (await RetainAsync()).Removed);
    }

    [Fact]
    public async Task A_tail_deleted_again_after_its_acknowledgement_is_a_new_break_past_what_was_acknowledged()
    {
        var old = await WriteOldAsync(AgencyA, 6);
        await _h.SealAllAsync();
        await _h.VerifyAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[4] || r.Id == old[5]).ExecuteDeleteAsync();
        await _h.VerifyAsync(full: true);
        var tail = Assert.Single(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.DeletedTail);
        Assert.Equal((5L, 6L), (tail.Sequence, tail.ThroughSequence));
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 5)).Id)).Outcome);

        // The chain grows past the gap (the sealer goes on from its head): still the acknowledged gap, missing 5 and 6.
        var later = await WriteOldAsync(AgencyA, 3, Old.AddDays(1));
        await _h.SealAllAsync();
        var grown = await _h.VerifyAsync(full: true);
        Assert.Equal((0, 0), (grown.Breaks, grown.NewBreaks));

        // The same backup put back again: the tail now reaches entry 9, past what was acknowledged.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => later.Contains(r.Id)).ExecuteDeleteAsync();
        var again = await _h.VerifyAsync(full: true);
        Assert.Equal(1, again.NewBreaks);
        var past = Assert.Single(await _h.BreaksAsync(), b => b.Sequence == 7);
        Assert.Equal((AuditBreakKinds.MissingRows, 9L), (past.Kind, past.ThroughSequence));
    }

    [Fact]
    public async Task A_run_sealed_over_several_batches_is_one_break_the_verifier_and_retention_read_alike()
    {
        await WriteOldAsync(AgencyA, 1);
        await _h.SealAllAsync();
        var run = await InsertUnauthenticatedAsync(AuditChainSealer.BatchSize + 50, Old.AddHours(1));
        await WriteOldAsync(AgencyA, 1, Old.AddDays(2));
        await _h.SealAllAsync();

        var runs = (await _h.BreaksAsync()).Where(b => b.ChainId == ChainA && b.Kind == AuditBreakKinds.UnauthenticatedInsert).ToList();
        Assert.Equal(2L, Assert.Single(runs).Sequence);
        await _h.VerifyAsync(full: true);
        Assert.Single((await _h.BreaksAsync()).Where(b => b.ChainId == ChainA && b.Kind == AuditBreakKinds.UnauthenticatedInsert));

        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 2)).Id)).Outcome);
        var verified = await _h.VerifyAsync(full: true);
        Assert.Equal(0, verified.Breaks);
        var status = AuditStatusViews.For(ScopeA, await WithIntegrityAsync(i => i.ReadAsync(ScopeA, CancellationToken.None)));
        Assert.True(Assert.Single(status.Logs).Healthy);

        await ArmAsync();
        Assert.Equal(run.Count + 2, (await RetainAsync()).Removed);
    }

    [Fact]
    public async Task A_record_inside_a_run_still_open_keeps_the_verifier_from_passing_the_run()
    {
        await WriteOldAsync(AgencyA, 1);
        await _h.SealAllAsync();
        await InsertUnauthenticatedAsync(4, Old.AddHours(1));
        await WriteOldAsync(AgencyA, 1, Old.AddDays(2));
        await _h.SealAllAsync();
        // A second record inside the run (as the sealer wrote one for each batch before PR 5e), still open.
        var key = await _h.Keys.CurrentAsync();
        await using (var auth = _h.RawAccounts())
        {
            var epoch = await auth.AuditEpochs.MaxAsync(e => e.Number);
            auth.AuditChainBreaks.Add(AuditChainBreak.Detected(ChainA, epoch, 4, AuditBreakKinds.UnauthenticatedInsert, "A batch's report.", DateTime.UtcNow, key));
            await auth.SaveChangesAsync();
        }
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(ScopeA, (await BreakAlertAsync(ChainA, 2)).Id)).Outcome);

        var verified = await _h.VerifyAsync(full: true);
        Assert.True(verified.Breaks > 0);
        await ArmAsync();
        Assert.Equal(1, (await RetainAsync()).Removed);
    }

    [Fact]
    public async Task The_sealer_behind_and_the_verifier_overdue_each_open_an_alert_until_acknowledged()
    {
        // The sealer counts from its start, as the host starts it with the process.
        Assert.Equal(_h.Clock.Now.UtcDateTime, _h.Sealer.CaughtUpUtc);
        await _h.WriteAccessAsync(AgencyA, at: _h.Clock.Now.UtcDateTime.AddMinutes(-1));
        _h.Clock.Now += TimeSpan.FromMinutes(14);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Empty(await AlertsAsync());
        _h.Clock.Now += TimeSpan.FromMinutes(2);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        var behind = Assert.Single(await AlertsAsync(), a => a.Kind == AuditAlertKinds.SealerBehind);
        Assert.Null(behind.ChainId);
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.AlertOpened));

        // Caught up: no new alert; the open one stays until Super acknowledges it (it is about the audit trail as a whole).
        await _h.SealAllAsync();
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Equal(1, Assert.Single(await AlertsAsync(), a => a.Kind == AuditAlertKinds.SealerBehind).Count);
        Assert.Equal(AuditAcknowledgementOutcome.NotFound, (await AcknowledgeAsync(ScopeA, behind.Id)).Outcome);
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(AuditIntegrityScope.Everything, behind.Id)).Outcome);

        // No verification since the epoch began, 48 hours ago.
        _h.Clock.Now += TimeSpan.FromHours(48);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        var overdue = Assert.Single(await AlertsAsync(), a => a.Kind == AuditAlertKinds.VerifierOverdue);
        await _h.VerifyAsync();
        Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await AcknowledgeAsync(AuditIntegrityScope.Everything, overdue.Id)).Outcome);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Single(await AlertsAsync(), a => a.Kind == AuditAlertKinds.VerifierOverdue);

        // A record of the last run moved forward by hand fails its MAC, and counts as none.
        _h.Clock.Now += TimeSpan.FromHours(49);
        await using (var auth = _h.RawAccounts())
            await auth.AuditVerifierRuns.ExecuteUpdateAsync(s => s.SetProperty(r => r.CompletedUtc, _h.Clock.Now.UtcDateTime));
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        Assert.Equal(2, (await AlertsAsync()).Count(a => a.Kind == AuditAlertKinds.VerifierOverdue));
    }

    [Fact]
    public async Task A_lost_key_opens_an_alert_and_a_break_recorded_before_alerts_existed_is_given_one()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        Assert.Single(await AlertsAsync(), a => a.Kind == AuditAlertKinds.KeyUnavailable && a.ChainId == "key:integrity");

        // A break recorded with no alert (before PR 5e, or its alert not written) is given one by the monitor.
        await _h.VerifyAsync(full: true);
        await using (var auth = _h.RawAccounts())
            await auth.AuditAlerts.Where(a => a.Kind == AuditAlertKinds.Break).ExecuteDeleteAsync();
        Assert.DoesNotContain(await AlertsAsync(), a => a.Kind == AuditAlertKinds.Break);
        await _h.AlertMonitor.CheckAsync(CancellationToken.None);
        var keyBreak = Assert.Single(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Kind == AuditBreakKinds.KeyUnavailable);
        Assert.Single(await AlertsAsync(), a => a.BreakId == keyBreak.Id);
    }
}

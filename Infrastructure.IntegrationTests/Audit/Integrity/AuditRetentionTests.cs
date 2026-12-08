using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Roadmap 1.4 PR 5d (CJIS AU-11, AU-9): retention removes an agency's access entries older than its retention, from the
/// start of its chain, behind a MAC'd checkpoint the verifier and the sealer continue from; a cut waits 30 days, a longer
/// period applies at once, a suspension keeps everything; change rows, unsealed rows and anything past an entry that does
/// not check out are never removed; and rows removed from a chain's start by anyone else are still missing rows.
/// </summary>
public sealed class AuditRetentionTests : IAsyncLifetime
{
    private AuditIntegrityHarness _h = null!;

    private static readonly Guid AgencyA = AuditIntegrityHarness.AgencyA;
    private static readonly Guid AgencyB = AuditIntegrityHarness.AgencyB;
    private static readonly string ChainA = AuditChains.For(AuditCategories.Of(AuditKind.View), AuditIntegrityHarness.Jurisdiction, AgencyA);
    private static readonly string RecordsChain = $"records:{AuditIntegrityHarness.Jurisdiction:D}";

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

    private async Task<List<Guid>> WriteNewAsync(Guid? agency, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
            ids.Add(await _h.WriteAccessAsync(agency));
        return ids;
    }

    private async Task<HashSet<Guid>> RowIdsAsync()
    {
        await using var db = _h.RawRecords();
        return (await db.AuditLogReadModels.AsNoTracking().Select(r => r.Id).ToListAsync()).ToHashSet();
    }

    private async Task<List<AuditChainCheckpoint>> CheckpointsAsync()
    {
        await using var auth = _h.RawAccounts();
        return await auth.AuditChainCheckpoints.AsNoTracking().OrderBy(c => c.PurgedThroughSequence).ToListAsync();
    }

    /// <summary>Saves an agency setting through the application's context, so the change rows it writes are MAC'd.</summary>
    private async Task SetAsync(Guid agency, string key, string value)
    {
        await using var scope = _h.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AgencyConfigurations.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.AgencyId == agency && c.Key == key);
        if (row is null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(AuditIntegrityHarness.Jurisdiction, agency, key, value));
        else
            row.Update(value);
        await db.SaveChangesAsync();
    }

    private Task<AuditRetentionResult> RetainAsync() => _h.Retention.ApplyAsync(CancellationToken.None);

    /// <summary>
    /// The first run: with no state yet a chain keeps everything, as before retention existed, so the saved period waits
    /// 30 days; the clock then moves past them, and the next run applies it.
    /// </summary>
    private async Task ArmAsync()
    {
        Assert.Equal(0, (await RetainAsync()).Removed);
        _h.Clock.Now += TimeSpan.FromDays(31);
    }

    [Fact]
    public async Task Old_access_entries_are_removed_from_the_chains_start_behind_a_checkpoint_and_every_chain_still_verifies()
    {
        var oldA = await WriteOldAsync(AgencyA, 5);
        var oldChange = await _h.WriteChangeAsync(Old);
        var newA = await WriteNewAsync(AgencyA, 3);
        var newB = await WriteNewAsync(AgencyB, 2);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
        await ArmAsync();

        var result = await RetainAsync();

        Assert.Equal(5, result.Removed);
        var left = await RowIdsAsync();
        Assert.All(oldA, id => Assert.DoesNotContain(id, left));
        Assert.All(newA.Concat(newB).Append(oldChange), id => Assert.Contains(id, left));
        await using (var db = _h.RawRecords())
            Assert.False(await db.Set<AuditEntrySubjectReadModel>().AnyAsync(s => oldA.Contains(s.AuditEntryId)));

        var checkpoint = Assert.Single(await CheckpointsAsync());
        Assert.Equal((ChainA, 5L, 5L, 1095), (checkpoint.ChainId, checkpoint.PurgedThroughSequence, checkpoint.RowsPurged, checkpoint.RetentionDays));
        var applied = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionApplied));
        Assert.Equal((RecordsChain, AgencyA), (AuditChains.For(applied.Category, applied.JurisdictionId, applied.AgencyId), applied.AgencyId));
        Assert.Contains("Removed 5 access entries older than", applied.Message);
        Assert.Contains("1,095-day retention", applied.Message);

        // The verifier continues from the checkpoint, in full and day by day, and so does the sealer.
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
        var later = await _h.WriteAccessAsync(AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(9L, (await _h.RowAsync(later)).ChainSequence);
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
        Assert.Empty(await _h.BreaksAsync());

        // Nothing more is old: the next run removes nothing and writes no row.
        Assert.Equal(0, (await RetainAsync()).Removed);
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionApplied));
    }

    [Fact]
    public async Task A_chain_removed_whole_continues_from_its_checkpoint_even_when_its_head_is_forged()
    {
        await WriteOldAsync(AgencyA, 4);
        await _h.SealAllAsync();
        await _h.VerifyAsync(full: true);
        await ArmAsync();

        Assert.Equal(4, (await RetainAsync()).Removed);
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);

        // With no head to trust the sealer would start again at 1; it continues from the checkpoint.
        await using (var auth = _h.RawAccounts())
            await auth.AuditChainHeads.Where(h => h.ChainId == ChainA).ExecuteUpdateAsync(s => s.SetProperty(h => h.Mac, new string('0', 64)));
        var next = await _h.WriteAccessAsync(AgencyA);
        await _h.SealAllAsync();
        var row = await _h.RowAsync(next);
        Assert.Equal(5L, row.ChainSequence);
        Assert.Equal((await CheckpointsAsync()).Single().HashAtSequence, row.PreviousHash);

        await _h.VerifyAsync(full: true);
        Assert.All(await _h.BreaksAsync(), b => Assert.Equal(AuditBreakKinds.AlteredHead, b.Kind));
    }

    [Fact]
    public async Task Rows_removed_from_a_chains_start_by_anyone_else_are_missing_rows_and_a_forged_checkpoint_covers_nothing()
    {
        await WriteOldAsync(AgencyA, 3);
        await WriteNewAsync(AgencyA, 3);
        await _h.SealAllAsync();
        await ArmAsync();
        await RetainAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);

        // The entry after the checkpoint deleted by hand: missing, not covered.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainId == ChainA && r.ChainSequence == 4).ExecuteDeleteAsync();
        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Sequence == 4 && b.Kind == AuditBreakKinds.MissingRows);

        // A checkpoint moved by hand fails its MAC: reported, and passed over, so the rows it was moved past are missing.
        await using (var auth = _h.RawAccounts())
        {
            var checkpoint = await auth.AuditChainCheckpoints.SingleAsync();
            await auth.AuditChainCheckpoints.ExecuteDeleteAsync();
            auth.AuditChainCheckpoints.Add(AuditChainCheckpoint.Create(ChainA, 1, 4, checkpoint.HashAtSequence, 4, checkpoint.CutoffUtc,
                1095, DateTime.UtcNow, await _h.Keys.CurrentAsync()));
            await auth.SaveChangesAsync();
            await auth.AuditChainCheckpoints.ExecuteUpdateAsync(s => s.SetProperty(c => c.PurgedThroughSequence, 9));
        }
        await _h.VerifyAsync(full: true);
        var breaks = await _h.BreaksAsync();
        Assert.Contains(breaks, b => b.ChainId == ChainA && b.Sequence == 9 && b.Kind == AuditBreakKinds.AlteredHead);
        Assert.Contains(breaks, b => b.ChainId == ChainA && b.Sequence == 1 && b.Kind == AuditBreakKinds.MissingRows);
    }

    [Fact]
    public async Task A_checkpoint_on_a_chain_retention_never_touches_covers_nothing_even_with_a_valid_MAC()
    {
        var changes = new List<Guid>();
        for (var i = 0; i < 4; i++)
            changes.Add(await _h.WriteChangeAsync());
        await _h.SealAllAsync();
        var third = await _h.RowAsync(changes[2]);

        // Someone who could MAC it still cannot make change rows removable: retention never writes one there.
        await using (var auth = _h.RawAccounts())
        {
            auth.AuditChainCheckpoints.Add(AuditChainCheckpoint.Create(RecordsChain, 1, third.ChainSequence!.Value, third.Hash!, 3,
                DateTime.UtcNow, 1095, DateTime.UtcNow, await _h.Keys.CurrentAsync()));
            await auth.SaveChangesAsync();
        }
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => changes.Take(3).Contains(r.Id)).ExecuteDeleteAsync();

        await _h.VerifyAsync(full: true);
        var breaks = await _h.BreaksAsync();
        Assert.Contains(breaks, b => b.ChainId == RecordsChain && b.Kind == AuditBreakKinds.AlteredHead && b.Detail!.Contains("never removes"));
        Assert.Contains(breaks, b => b.ChainId == RecordsChain && b.Sequence == 1 && b.Kind == AuditBreakKinds.MissingRows);
    }

    [Fact]
    public async Task A_checkpoint_whose_key_was_lost_is_not_taken_on_trust_and_its_entries_count_as_missing()
    {
        await WriteOldAsync(AgencyA, 3);
        await WriteNewAsync(AgencyA, 2);
        await _h.SealAllAsync();
        await ArmAsync();
        Assert.Equal(3, (await RetainAsync()).Removed);

        // The Data Protection keys are lost: a new key and epoch. The old checkpoint cannot be checked any more, so it is
        // reported and the entries it covered are missing rows, never quietly accepted (security review).
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        await _h.VerifyAsync(full: true);

        var breaks = await _h.BreaksAsync();
        Assert.Contains(breaks, b => b.ChainId == ChainA && b.Sequence == 3 && b.Kind == AuditBreakKinds.KeyUnavailable && b.Detail!.Contains("checkpoint"));
        Assert.Contains(breaks, b => b.ChainId == ChainA && b.Sequence == 1 && b.Kind == AuditBreakKinds.MissingRows);
    }

    [Fact]
    public async Task A_purge_that_stopped_after_its_checkpoint_verifies_meanwhile_and_the_next_run_finishes_it()
    {
        var old = await WriteOldAsync(AgencyA, 5);
        await WriteNewAsync(AgencyA, 2);
        await _h.SealAllAsync();

        // The checkpoint was written and the process stopped after removing two of the five rows it covers.
        var fifth = await _h.RowAsync(old[4]);
        await using (var auth = _h.RawAccounts())
        {
            auth.AuditChainCheckpoints.Add(AuditChainCheckpoint.Create(ChainA, 1, 5, fifth.Hash!, 5, DateTime.UtcNow.AddDays(-1095),
                1095, DateTime.UtcNow, await _h.Keys.CurrentAsync()));
            await auth.SaveChangesAsync();
        }
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => old.Take(2).Contains(r.Id)).ExecuteDeleteAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);

        // The rows it still covers are checked as they were: one altered is found, and retention stops before it.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[3]).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Nothing."));
        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.Sequence == 4 && b.Kind == AuditBreakKinds.AlteredContent);
        await ArmAsync();

        // The one entry it removes was left behind its checkpoint by the stopped run, and is still counted and named.
        var result = await RetainAsync();
        Assert.Equal(1, result.Removed);
        Assert.Contains("left behind its checkpoint", Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionApplied)).Message);
        var left = await RowIdsAsync();
        Assert.DoesNotContain(old[2], left);
        Assert.Contains(old[3], left);
        Assert.Contains(old[4], left);
        Assert.Single(await CheckpointsAsync());
    }

    [Fact]
    public async Task Retention_stops_before_the_first_entry_that_does_not_check_out_and_never_past_the_head()
    {
        var old = await WriteOldAsync(AgencyA, 6);
        await _h.SealAllAsync();
        var unsealed = await _h.WriteAccessAsync(AgencyA, at: Old.AddHours(1));
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old[3]).ExecuteUpdateAsync(s => s.SetProperty(r => r.UserDisplayName, "Someone else"));
        await ArmAsync();

        var result = await RetainAsync();

        Assert.Equal(3, result.Removed);
        var left = await RowIdsAsync();
        Assert.All(old.Take(3), id => Assert.DoesNotContain(id, left));
        Assert.All(old.Skip(3).Append(unsealed), id => Assert.Contains(id, left));
        Assert.Equal(3L, Assert.Single(await CheckpointsAsync()).PurgedThroughSequence);
        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Sequence == 4 && b.Kind == AuditBreakKinds.AlteredRow);
    }

    [Fact]
    public async Task Entries_the_sealer_flagged_are_a_breaks_evidence_and_stop_retention()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        // Written outside the application (no MAC), as an image from before PR 5a would after a rollback.
        var inserted = new List<Guid>();
        await using (var db = _h.RawRecords())
        {
            for (var i = 0; i < 2; i++)
            {
                var row = AuditLogReadModel.CreateAccess(new AuditAccessEntry
                {
                    Category = AuditCategories.Of(AuditKind.View), ActionType = nameof(AuditKind.View), EventType = "ViewThing",
                    Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = Old.AddHours(1 + i),
                    JurisdictionId = AuditIntegrityHarness.Jurisdiction, AgencyId = AgencyA, Source = AuditSources.Web,
                    Message = "Viewed a thing.", Payload = "{}",
                }, null);
                db.AuditLogReadModels.Add(row);
                inserted.Add(row.Id);
            }
            await db.SaveChangesAsync();
        }
        await WriteOldAsync(AgencyA, 1, Old.AddHours(5));
        await _h.SealAllAsync();
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Kind == AuditBreakKinds.UnauthenticatedInsert);
        await ArmAsync();

        Assert.Equal(2, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(inserted, id => Assert.Contains(id, left));
        Assert.Equal(2L, Assert.Single(await CheckpointsAsync()).PurgedThroughSequence);
    }

    [Fact]
    public async Task The_daily_verification_continues_from_a_checkpoint_past_where_it_had_checked()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        await ArmAsync();
        await _h.VerifyAsync();
        await WriteOldAsync(AgencyA, 3, Old.AddDays(1));
        await WriteNewAsync(AgencyA, 2);
        await _h.SealAllAsync();
        Assert.Equal(5, (await RetainAsync()).Removed);

        // The verifier had checked through entry 2; retention removed through 5: the daily run starts after the checkpoint,
        // without checking the chain in full.
        _h.Clock.Now += TimeSpan.FromDays(1);
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);
        await using var auth = _h.RawAccounts();
        var progress = await auth.AuditChainVerifications.AsNoTracking().SingleAsync(v => v.ChainId == ChainA);
        Assert.Equal(7L, progress.VerifiedSequence);
        Assert.True(progress.FullVerifiedUtc < progress.VerifiedUtc);
    }

    [Fact]
    public async Task Entries_whose_key_was_lost_are_kept_since_their_time_cannot_be_checked()
    {
        var old = await WriteOldAsync(AgencyA, 3);
        await _h.SealAllAsync();

        // A new key and epoch: someone with the records database alone could now change those entries' time unseen, so
        // retention keeps them rather than remove them on their link alone (review round 2).
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        await WriteNewAsync(AgencyA, 1);
        await _h.SealAllAsync();
        await ArmAsync();

        Assert.Equal(0, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(old, id => Assert.Contains(id, left));
    }

    [Fact]
    public async Task Checkpoints_that_cannot_be_checked_after_a_lost_key_are_one_break_not_one_each()
    {
        await WriteOldAsync(AgencyA, AuditRetention.PageSize * 2 + 1);
        await WriteNewAsync(AgencyA, 1);
        await _h.SealAllAsync();
        await ArmAsync();
        await RetainAsync();
        Assert.Equal(3, (await CheckpointsAsync()).Count);

        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        await _h.VerifyAsync(full: true);

        var lost = (await _h.BreaksAsync()).Where(b => b.ChainId == ChainA && b.Detail!.Contains("checkpoint")).ToList();
        var only = Assert.Single(lost);
        Assert.Equal((AuditBreakKinds.KeyUnavailable, (long)AuditRetention.PageSize * 2 + 1), (only.Kind, only.Sequence));
        Assert.Contains("3 such checkpoints", only.Detail);
    }

    [Fact]
    public async Task A_cut_waits_30_days_a_longer_period_applies_at_once_and_each_change_is_an_integrity_row()
    {
        await WriteOldAsync(AgencyA, 3, DateTime.UtcNow.AddDays(-500));
        await _h.SealAllAsync();

        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "400");
        Assert.Equal(0, (await RetainAsync()).Removed);
        var saved = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged));
        Assert.Contains("are to be kept 400 days", saved.Message);
        Assert.Contains("Until then none is removed", saved.Message);
        Assert.Equal(AgencyA, saved.AgencyId);

        _h.Clock.Now += TimeSpan.FromDays(29);
        Assert.Equal(0, (await RetainAsync()).Removed);
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged));

        _h.Clock.Now += TimeSpan.FromDays(2);
        Assert.Equal(3, (await RetainAsync()).Removed);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged), r => r.Message.Contains("kept 400 days from now on (until now none was removed)"));
        Assert.Contains("400-day retention", Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionApplied)).Message);

        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "2000");
        await RetainAsync();
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged), r => r.Message.Contains("kept 2,000 days from now on (they were kept 400)"));
        await using (var auth = _h.RawAccounts())
        {
            var state = await auth.AuditRetentionStates.AsNoTracking().SingleAsync(x => x.ChainId == ChainA);
            Assert.Equal((2000, (int?)null), (state.AppliedDays, state.PendingDays));
        }
        // Every change matched the trail's record of it: no break.
        Assert.Empty(await _h.BreaksAsync());
    }

    [Fact]
    public async Task An_older_retention_state_put_back_is_found_against_the_trail_and_a_cut_still_waits()
    {
        // Entries of four years. The first run starts the default's wait; that state is copied. The agency then keeps ten
        // years, which applies once its own wait is over, and the entries stay.
        var kept = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-1500));
        await _h.SealAllAsync();
        Assert.Equal(0, (await RetainAsync()).Removed);
        AuditRetentionState copy;
        await using (var auth = _h.RawAccounts())
            copy = await auth.AuditRetentionStates.AsNoTracking().SingleAsync(x => x.ChainId == ChainA);
        Assert.Equal((int?)1095, copy.PendingDays);
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "3650");
        await RetainAsync();
        _h.Clock.Now += TimeSpan.FromDays(31);
        Assert.Equal(0, (await RetainAsync()).Removed);

        // Someone puts the copied state back (its MAC still checks out: its cut waiting since the first run, long enough)
        // and saves 1,095 again. Without the trail's record of the state, the cut would apply the same day (review round 3).
        await using (var auth = _h.RawAccounts())
        {
            await auth.AuditRetentionStates.Where(x => x.ChainId == ChainA).ExecuteUpdateAsync(set => set
                .SetProperty(x => x.AppliedDays, copy.AppliedDays)
                .SetProperty(x => x.PendingDays, copy.PendingDays)
                .SetProperty(x => x.PendingSinceUtc, copy.PendingSinceUtc)
                .SetProperty(x => x.UpdatedUtc, copy.UpdatedUtc)
                .SetProperty(x => x.KeyId, copy.KeyId)
                .SetProperty(x => x.Mac, copy.Mac));
        }
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "1095");

        Assert.Equal(0, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(kept, id => Assert.Contains(id, left));
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Sequence == 0 && b.Kind == AuditBreakKinds.AlteredHead
            && b.Detail!.Contains("does not match the audit trail's last record"));
    }

    [Fact]
    public async Task A_cut_changed_while_it_waits_starts_its_wait_again_and_one_withdrawn_is_recorded()
    {
        await WriteNewAsync(AgencyA, 1);
        await _h.SealAllAsync();
        await ArmAsync();
        await RetainAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "700");
        await RetainAsync();

        _h.Clock.Now += TimeSpan.FromDays(20);
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "600");
        await RetainAsync();
        _h.Clock.Now += TimeSpan.FromDays(20);
        await RetainAsync();
        await using (var auth = _h.RawAccounts())
        {
            var state = await auth.AuditRetentionStates.AsNoTracking().SingleAsync(s => s.ChainId == ChainA);
            Assert.Equal((1095, (int?)600), (state.AppliedDays, state.PendingDays));
        }

        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "1095");
        await RetainAsync();
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged), r => r.Message.Contains("no longer saved"));
        await using (var auth = _h.RawAccounts())
            Assert.Null((await auth.AuditRetentionStates.AsNoTracking().SingleAsync(s => s.ChainId == ChainA)).PendingDays);
    }

    [Fact]
    public async Task A_retention_state_deleted_by_hand_is_reported_and_a_waiting_cut_never_applies_early()
    {
        // Kept ten years, entries older than that already removed (so the chain has a checkpoint), and a cut to the
        // default waiting: someone with the accounts database deletes the state to skip the wait (security review).
        var ancient = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-4000));
        var older = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-2000));
        await _h.SealAllAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "3650");
        await ArmAsync();
        Assert.Equal(2, (await RetainAsync()).Removed);
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "1095");
        Assert.Equal(0, (await RetainAsync()).Removed);

        await using (var auth = _h.RawAccounts())
            await auth.AuditRetentionStates.Where(x => x.ChainId == ChainA).ExecuteDeleteAsync();

        Assert.Equal(0, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(older, id => Assert.Contains(id, left));
        Assert.All(ancient, id => Assert.DoesNotContain(id, left));
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Sequence == 0 && b.Kind == AuditBreakKinds.AlteredHead);
        await using (var auth = _h.RawAccounts())
        {
            var state = await auth.AuditRetentionStates.AsNoTracking().SingleAsync(x => x.ChainId == ChainA);
            Assert.Equal((ConfigurationKeys.MaxAuditAccessRetentionDays, (int?)1095), (state.AppliedDays, state.PendingDays));
        }
    }

    [Fact]
    public async Task A_retention_state_changed_by_hand_is_reported_and_its_cut_waits_again()
    {
        await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-500));
        await _h.SealAllAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "400");
        await RetainAsync();

        // Someone with the accounts database backdates the wait.
        await using (var auth = _h.RawAccounts())
            await auth.AuditRetentionStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PendingSinceUtc, DateTime.UtcNow.AddDays(-60)));

        Assert.Equal(0, (await RetainAsync()).Removed);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Sequence == 0 && b.Kind == AuditBreakKinds.AlteredHead);
        Assert.Equal(2, (await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged)).Count);
    }

    [Fact]
    public async Task A_suspension_keeps_every_entry_until_it_is_lifted()
    {
        await WriteOldAsync(AgencyA, 3);
        await _h.SealAllAsync();
        await ArmAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditPurgeSuspended, "true");

        var held = await RetainAsync();
        Assert.Equal((0L, 1), (held.Removed, held.Suspended));
        Assert.Empty(await CheckpointsAsync());
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged), r => r.Message.Contains("suspended (a hold)"));

        // Lifting the hold is a cut from keeping everything: it waits 30 days and is recorded, however it was lifted
        // (review round 2: a row changed in the records database would otherwise purge the next day).
        await SetAsync(AgencyA, ConfigurationKeys.AuditPurgeSuspended, "false");
        Assert.Equal(0, (await RetainAsync()).Removed);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged), r => r.Message.Contains("until then none is removed"));
        _h.Clock.Now += TimeSpan.FromDays(31);
        Assert.Equal(3, (await RetainAsync()).Removed);
    }

    [Fact]
    public async Task The_systems_access_log_is_kept_the_default_and_change_rows_are_never_removed()
    {
        var system = await WriteOldAsync(agency: null, 2, DateTime.UtcNow.AddDays(-1100));
        var change = await _h.WriteChangeAsync(DateTime.UtcNow.AddDays(-5000));
        await _h.SealAllAsync();
        await ArmAsync();

        Assert.Equal(2, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(system, id => Assert.DoesNotContain(id, left));
        Assert.Contains(change, left);
        Assert.Equal(AuditChains.AccessSystem, Assert.Single(await CheckpointsAsync()).ChainId);
        var applied = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.RetentionApplied));
        Assert.Equal((null, null), (applied.JurisdictionId, applied.AgencyId));
    }

    [Fact]
    public async Task A_records_database_created_afresh_does_not_continue_from_the_old_epochs_checkpoints()
    {
        await WriteOldAsync(AgencyA, 3);
        await _h.SealAllAsync();
        await ArmAsync();
        await RetainAsync();
        Assert.Single(await CheckpointsAsync());

        await _h.RecreateRecordsDatabaseAsync();
        await _h.RestartAsync();
        await _h.StartAsync(recordsDatabaseEmpty: true);
        var first = await _h.WriteAccessAsync(AgencyA);
        await _h.SealAllAsync();

        Assert.Equal(1L, (await _h.RowAsync(first)).ChainSequence);
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);

        // The state kept in the accounts database meets a trail with no record of it and no checkpoint: nothing to hold it
        // to, and nothing reported (review round 4).
        await RetainAsync();
        Assert.Empty(await _h.BreaksAsync());
    }

    [Fact]
    public async Task A_state_carried_into_a_records_database_created_afresh_is_recorded_again_and_held_to_it()
    {
        await WriteOldAsync(AgencyA, 2);
        await _h.SealAllAsync();
        await ArmAsync();
        Assert.Equal(2, (await RetainAsync()).Removed);

        await _h.RecreateRecordsDatabaseAsync();
        await _h.RestartAsync();
        await _h.StartAsync(recordsDatabaseEmpty: true);
        await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-2000));
        await _h.SealAllAsync();

        // The state has nothing to be held to in the new database: it is recorded again, and its period applies. Once
        // retention has removed entries there (a checkpoint), the next run holds the state to that record: no false break
        // (review round 5).
        Assert.Equal(2, (await RetainAsync()).Removed);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged), r => r.Message.Contains("recorded again"));
        await RetainAsync();
        Assert.Empty(await _h.BreaksAsync());
    }

    /// <summary>Copies a chain's retention state as it stands, and puts a copy back over it, as someone holding the accounts database could.</summary>
    private async Task<AuditRetentionState> CopyStateAsync()
    {
        await using var auth = _h.RawAccounts();
        return await auth.AuditRetentionStates.AsNoTracking().SingleAsync(x => x.ChainId == ChainA);
    }

    private async Task PutBackAsync(AuditRetentionState copy)
    {
        await using var auth = _h.RawAccounts();
        await auth.AuditRetentionStates.Where(x => x.ChainId == ChainA).ExecuteUpdateAsync(set => set
            .SetProperty(x => x.AppliedDays, copy.AppliedDays)
            .SetProperty(x => x.PendingDays, copy.PendingDays)
            .SetProperty(x => x.PendingSinceUtc, copy.PendingSinceUtc)
            .SetProperty(x => x.UpdatedUtc, copy.UpdatedUtc)
            .SetProperty(x => x.KeyId, copy.KeyId)
            .SetProperty(x => x.Mac, copy.Mac));
    }

    private async Task AssertKeptAndReportedAsync(List<Guid> kept, string detail)
    {
        Assert.Equal(0, (await RetainAsync()).Removed);
        var left = await RowIdsAsync();
        Assert.All(kept, id => Assert.Contains(id, left));
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == ChainA && b.Sequence == 0 && b.Kind == AuditBreakKinds.AlteredHead
            && b.Detail!.Contains(detail));
    }

    [Fact]
    public async Task A_state_put_back_with_the_same_cut_but_an_earlier_wait_is_found()
    {
        // The first run starts the default's wait; that state is copied. A hold, then its lift a month later, starts the same
        // cut's wait again: the copy says the same period and cut, but waiting since the first run (review round 4).
        var kept = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-1500));
        await _h.SealAllAsync();
        await RetainAsync();
        var copy = await CopyStateAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditPurgeSuspended, "true");
        await RetainAsync();
        _h.Clock.Now += TimeSpan.FromDays(31);
        await SetAsync(AgencyA, ConfigurationKeys.AuditPurgeSuspended, "false");
        await RetainAsync();
        Assert.Equal(((int?)1095, copy.AppliedDays), ((await CopyStateAsync()).PendingDays, (await CopyStateAsync()).AppliedDays));

        await PutBackAsync(copy);

        await AssertKeptAndReportedAsync(kept, "does not match the audit trail's last record");
    }

    [Fact]
    public async Task A_last_record_of_the_state_that_cannot_be_read_or_does_not_check_out_stops_the_cut()
    {
        var kept = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-1500));
        await _h.SealAllAsync();
        await RetainAsync();
        _h.Clock.Now += TimeSpan.FromDays(31);

        // The default's wait is over, but the trail's record of it was changed: the state is held to nothing it can trust.
        await using (var db = _h.RawRecords())
        {
            await db.AuditLogReadModels.Where(r => r.ActionType == IntegrityActions.RetentionChanged)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Payload, "{}"));
        }

        await AssertKeptAndReportedAsync(kept, "cannot be read");
    }

    /// <summary>
    /// The put-back of a copied state, with the agency kept ten years since and 1,095 saved again, as in the tests above: the
    /// entries of four years must stay. Returns them and the copy, the trail's records sealed.
    /// </summary>
    private async Task<(List<Guid> Kept, AuditRetentionState Copy)> CopyLengthenAndCutAsync()
    {
        var kept = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-1500));
        await _h.SealAllAsync();
        await RetainAsync();
        var copy = await CopyStateAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "3650");
        await RetainAsync();
        _h.Clock.Now += TimeSpan.FromDays(31);
        await RetainAsync();
        await _h.SealAllAsync();
        await PutBackAsync(copy);
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "1095");
        return (kept, copy);
    }

    private static string RecordOf(AuditRetentionState copy) => System.Text.Json.JsonSerializer.Serialize(new
    {
        chainId = ChainA,
        change = "Began",
        retentionDays = copy.AppliedDays,
        pendingDays = copy.PendingDays,
        pendingSinceUtc = copy.PendingSinceUtc,
    });

    [Fact]
    public async Task A_record_rewritten_to_match_a_copied_state_does_not_check_out()
    {
        var (kept, copy) = await CopyLengthenAndCutAsync();
        var latest = (await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged)).OrderBy(r => r.ChainSequence).Last();
        await using (var db = _h.RawRecords())
        {
            // The digest is a plain SHA-256, so it is recomputed as anyone could: only the MAC is left to catch it.
            await db.AuditLogReadModels.Where(r => r.Id == latest.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Payload, RecordOf(copy)));
            var rewritten = await db.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.Id == latest.Id);
            var digest = AuditCanonical.Sha256(AuditCanonical.Content(rewritten, []));
            await db.AuditLogReadModels.Where(r => r.Id == latest.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.ContentDigest, digest));
        }

        await AssertKeptAndReportedAsync(kept, "does not check out as the application wrote it");
    }

    [Fact]
    public async Task A_forged_record_sealed_as_an_unauthenticated_insert_with_its_flag_cleared_does_not_check_out()
    {
        // Someone with both databases but not the Data Protection keys adds a record matching the copy; the sealer seals it,
        // MAC'd as found and flagged; the flag is then cleared. Its chain hash binds the flag (review round 5).
        var (kept, copy) = await CopyLengthenAndCutAsync();
        var forged = AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Integrity, ActionType = IntegrityActions.RetentionChanged, EventType = AuditRetention.Writer,
            Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = DateTime.UtcNow.AddMinutes(1),
            JurisdictionId = AuditIntegrityHarness.Jurisdiction, AgencyId = AgencyA, Source = AuditSources.System,
            Message = "Access entries are to be kept 1,095 days.", Payload = RecordOf(copy),
        }, null);
        await using (var db = _h.RawRecords())
        {
            db.AuditLogReadModels.Add(forged);
            await db.SaveChangesAsync();
        }
        await _h.SealAllAsync();
        Assert.Equal(AuditSealFlags.Unauthenticated, (await _h.RowAsync(forged.Id)).SealFlag);
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == forged.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.SealFlag, (string?)null));

        await AssertKeptAndReportedAsync(kept, "does not check out as the application sealed it");
    }

    [Fact]
    public async Task An_older_record_taken_out_of_its_change_log_to_sit_at_its_end_is_found()
    {
        // The newer records deleted and the copy's record unsealed, so no gap after it is counted; the sealer would seal it
        // again at the log's end. It sits unsealed behind newer sealed entries, which the sealer never leaves (review round 5).
        var (kept, copy) = await CopyLengthenAndCutAsync();
        await _h.WriteChangeAsync(DateTime.UtcNow.AddHours(2));
        await _h.SealAllAsync();
        var records = (await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged)).OrderBy(r => r.ChainSequence).ToList();
        await using (var db = _h.RawRecords())
        {
            await db.AuditLogReadModels.Where(r => r.ActionType == IntegrityActions.RetentionChanged && r.Id != records[0].Id).ExecuteDeleteAsync();
            await db.AuditLogReadModels.Where(r => r.Id == records[0].Id).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.ChainSequence, (long?)null)
                .SetProperty(r => r.ChainId, (string?)null));
        }

        await AssertKeptAndReportedAsync(kept, "unsealed behind newer sealed entries");
    }

    [Fact]
    public async Task No_record_of_the_state_on_a_chain_retention_has_removed_from_is_found()
    {
        var old = await WriteOldAsync(AgencyA, 2);
        var kept = await WriteOldAsync(AgencyA, 1, DateTime.UtcNow.AddDays(-400));
        await _h.SealAllAsync();
        await ArmAsync();
        Assert.Equal(2, (await RetainAsync()).Removed);
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ActionType == IntegrityActions.RetentionChanged).ExecuteDeleteAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "365");

        await AssertKeptAndReportedAsync(kept, "holds no record of its retention state");
    }

    [Fact]
    public async Task Newer_records_of_the_state_removed_to_bring_an_older_one_to_the_top_are_found()
    {
        // As the put-back test, but the newer records are deleted too, so the copy matches the latest record left.
        var kept = await WriteOldAsync(AgencyA, 2, DateTime.UtcNow.AddDays(-1500));
        await _h.SealAllAsync();
        await RetainAsync();
        var copy = await CopyStateAsync();
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "3650");
        await RetainAsync();
        _h.Clock.Now += TimeSpan.FromDays(31);
        await RetainAsync();
        await _h.SealAllAsync();
        var first = (await _h.IntegrityRowsAsync(IntegrityActions.RetentionChanged)).OrderBy(r => r.ChainSequence).First();
        await using (var db = _h.RawRecords())
        {
            await db.AuditLogReadModels.Where(r => r.ActionType == IntegrityActions.RetentionChanged && r.Id != first.Id)
                .ExecuteDeleteAsync();
        }
        await PutBackAsync(copy);
        await SetAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "1095");

        await AssertKeptAndReportedAsync(kept, "are missing");
    }

    /// <summary>
    /// Nothing but retention removes an audit entry or its subjects (spec, "Retention"): not the read-model rebuild, the
    /// outbox cleanup, the lock cleanup, the demo visitor cleanup, nor anything added later. Every statement of the
    /// application's code that names the audit tables and deletes is in <see cref="AuditRetention"/>.
    /// </summary>
    [Fact]
    public void Nothing_but_retention_removes_audit_entries()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Authority.Records.sln")))
            root = root.Parent;
        Assert.NotNull(root);

        var names = new System.Text.RegularExpressions.Regex(@"AuditLogReadModel|AuditEntrySubjectReadModel|AuditTrailEntries|AuditEntrySubjects");
        var deletes = new System.Text.RegularExpressions.Regex(@"ExecuteDelete|\.Remove\(|RemoveRange\(|DELETE\s+FROM|TRUNCATE\s", System.Text.RegularExpressions.RegexOptions.None);
        var found = new List<string>();
        foreach (var project in new[] { "Shared.Infrastructure", "Modules.Records.Application", "Modules.Records.Domain", "Modules.Records.UI", "Api" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, project), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root.FullName, file).Replace('\\', '/');
                // Migrations too: a migration's SQL must never delete audit entries either.
                if (relative.Contains("/bin/") || relative.Contains("/obj/") || relative.EndsWith(".Designer.cs", StringComparison.Ordinal)
                    || relative.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal))
                    continue;
                foreach (var statement in File.ReadAllText(file).Split(';'))
                {
                    if (names.IsMatch(statement) && deletes.IsMatch(statement))
                        found.Add(relative);
                }
            }
        }

        Assert.NotEmpty(found);
        Assert.All(found, file => Assert.Equal("Shared.Infrastructure/Audit/Integrity/AuditRetention.cs", file));
    }

    [Theory]
    [InlineData(null, 400, 36500, 400, AuditRetentionChange.Began)]
    [InlineData(null, 2000, 36500, 2000, AuditRetentionChange.Began)]
    [InlineData(null, 36500, 36500, null, AuditRetentionChange.Began)]
    [InlineData(1095, 3000, 3000, null, AuditRetentionChange.Lengthened)]
    [InlineData(1095, 100, 1095, 365, AuditRetentionChange.CutSaved)]
    public void A_shorter_period_waits_and_a_longer_one_applies_at_once(int? applied, int stored, int expectedApplied, int? expectedPending, AuditRetentionChange change)
    {
        var state = applied is { } days ? StateOf(days, null, null) : null;
        var decision = AuditRetention.Decide(state, stored, DateTime.UtcNow);
        Assert.Equal((expectedApplied, expectedPending, change), (decision.AppliedDays, decision.PendingDays, decision.Change));
    }

    [Fact]
    public void A_waiting_cut_applies_once_30_days_have_passed_and_not_before()
    {
        var since = DateTime.UtcNow.AddDays(-30);
        var waiting = StateOf(1095, 400, since);
        Assert.Equal((1095, AuditRetentionChange.None), Pair(AuditRetention.Decide(waiting, 400, since.AddDays(30).AddSeconds(-1))));
        Assert.Equal((400, AuditRetentionChange.CutApplied), Pair(AuditRetention.Decide(waiting, 400, since.AddDays(30))));
        // A different cut starts again.
        var other = AuditRetention.Decide(waiting, 500, since.AddDays(40));
        Assert.Equal((1095, (int?)500, AuditRetentionChange.CutSaved), (other.AppliedDays, other.PendingDays, other.Change));

        static (int, AuditRetentionChange) Pair(AuditRetentionDecision d) => (d.AppliedDays, d.Change);
    }

    private static AuditRetentionState StateOf(int applied, int? pending, DateTime? since)
    {
        var state = AuditRetentionState.Create("access:test");
        state.Set(applied, pending, since, DateTime.UtcNow, TestKey);
        return state;
    }

    private static readonly AuditIntegrityKey TestKey = new(Guid.NewGuid(), new byte[32]);
}

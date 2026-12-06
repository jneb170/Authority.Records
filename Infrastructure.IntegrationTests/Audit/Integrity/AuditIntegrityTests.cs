using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Audit.Integrity;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Roadmap 1.4 PR 5 (CJIS AU-9): every audit row is MAC'd when it is saved, the sealer links the rows into hash chains whose
/// heads are kept in the accounts database, and the verifier finds, at the right entry and of the right kind, an altered
/// row, a deleted row, an inserted row, a deleted tail, a deleted chain and a forged head. A fresh records database starts a
/// new epoch rather than reading as every chain deleted, and rows written before integrity began are sealed as legacy.
/// </summary>
public sealed class AuditIntegrityTests : IAsyncLifetime
{
    private AuditIntegrityHarness _h = null!;

    private static string AgencyChain(Guid agency) => AuditChains.For(AuditCategories.Of(AuditKind.View), AuditIntegrityHarness.Jurisdiction, agency);

    private static readonly string RecordsChain = $"records:{AuditIntegrityHarness.Jurisdiction:D}";

    public async Task InitializeAsync()
    {
        _h = await AuditIntegrityHarness.SqliteAsync();
        await _h.StartAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task Rows_are_MACd_when_saved_sealed_into_their_chains_and_verify()
    {
        var a1 = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        var b1 = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB, subjects: 3);
        var a2 = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        var system = await _h.WriteAccessAsync(agency: null);
        var change = await _h.WriteChangeAsync();

        // MAC'd at write, before any sealing.
        var written = await _h.RowAsync(a1);
        Assert.Matches("^[0-9a-f]{64}$", written.RowMac!);
        Assert.Matches("^[0-9a-f]{64}$", written.ContentDigest!);
        Assert.Equal((await _h.Keys.CurrentAsync()).Id, written.RowMacKeyId);
        Assert.Null(written.ChainSequence);
        Assert.Equal(0, written.OccurredOnUtc.Ticks % TimeSpan.TicksPerMillisecond);

        await _h.SealAllAsync();

        Assert.Equal((AgencyChain(AuditIntegrityHarness.AgencyA), 1L, (string?)null), Place(await _h.RowAsync(a1)));
        Assert.Equal((AgencyChain(AuditIntegrityHarness.AgencyA), 2L, (await _h.RowAsync(a1)).Hash), Place(await _h.RowAsync(a2)));
        Assert.Equal((AgencyChain(AuditIntegrityHarness.AgencyB), 1L, (string?)null), Place(await _h.RowAsync(b1)));
        Assert.Equal((AuditChains.AccessSystem, 1L, (string?)null), Place(await _h.RowAsync(system)));
        Assert.Equal((RecordsChain, 1L, (string?)null), Place(await _h.RowAsync(change)));
        foreach (var id in new[] { a1, a2, b1, system, change })
            Assert.Null((await _h.RowAsync(id)).SealFlag);

        // Each chain's head, in the accounts database, names its last row.
        await using (var auth = _h.RawAccounts())
        {
            var head = await auth.AuditChainHeads.SingleAsync(h => h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA));
            Assert.Equal((2L, (await _h.RowAsync(a2)).Hash), (head.Sequence, head.Hash));
        }

        var result = await _h.VerifyAsync();
        Assert.Equal(0, result.Breaks);
        Assert.Equal(5, result.Entries);
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed));
        Assert.Empty(await _h.BreaksAsync());
    }

    private static (string?, long?, string?) Place(AuditLogReadModel row) => (row.ChainId, row.ChainSequence, row.PreviousHash);

    public static TheoryData<string, string> Alterations => new()
    {
        { nameof(AuditLogReadModel.Message), AuditBreakKinds.AlteredContent },
        { nameof(AuditLogReadModel.Payload), AuditBreakKinds.AlteredContent },
        { nameof(AuditLogReadModel.RecordNumber), AuditBreakKinds.AlteredContent },
        { nameof(AuditLogReadModel.AggregateId), AuditBreakKinds.AlteredContent },
        { nameof(AuditLogReadModel.UserId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.UserDisplayName), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.OccurredOnUtc), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.Outcome), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.ClientAddress), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.Severity), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.AgencyId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.ContentDigest), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.RowMac), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.Hash), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.PreviousHash), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.SealFlag), AuditBreakKinds.AlteredRow },
    };

    [Theory]
    [MemberData(nameof(Alterations))]
    public async Task An_altered_column_is_found_at_its_entry(string column, string kind)
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        var target = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);

        await using (var db = _h.RawRecords())
        {
            var rows = db.AuditLogReadModels.Where(r => r.Id == target);
            await (column switch
            {
                nameof(AuditLogReadModel.Message) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Viewed nothing.")),
                nameof(AuditLogReadModel.Payload) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Payload, "{}")),
                nameof(AuditLogReadModel.RecordNumber) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.RecordNumber, 99)),
                nameof(AuditLogReadModel.AggregateId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.AggregateId, Guid.NewGuid())),
                nameof(AuditLogReadModel.UserId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.UserId, Guid.NewGuid())),
                nameof(AuditLogReadModel.UserDisplayName) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.UserDisplayName, "Someone else")),
                nameof(AuditLogReadModel.OccurredOnUtc) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.OccurredOnUtc, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc))),
                nameof(AuditLogReadModel.Outcome) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Outcome, AuditOutcomes.Denied)),
                nameof(AuditLogReadModel.ClientAddress) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.ClientAddress, "203.0.113.9")),
                nameof(AuditLogReadModel.Severity) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Severity, "Warning")),
                nameof(AuditLogReadModel.AgencyId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.AgencyId, AuditIntegrityHarness.AgencyB)),
                nameof(AuditLogReadModel.ContentDigest) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.ContentDigest, new string('0', 64))),
                nameof(AuditLogReadModel.RowMac) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.RowMac, new string('0', 64))),
                nameof(AuditLogReadModel.Hash) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Hash, new string('0', 64))),
                nameof(AuditLogReadModel.PreviousHash) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.PreviousHash, new string('0', 64))),
                nameof(AuditLogReadModel.SealFlag) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.SealFlag, AuditSealFlags.Legacy)),
                _ => throw new ArgumentOutOfRangeException(nameof(column)),
            });
        }

        var result = await _h.VerifyAsync(full: true);

        Assert.True(result.NewBreaks > 0);
        var found = await _h.BreaksAsync();
        Assert.Contains(found, b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA) && b.Sequence == 2 && b.Kind == kind);
        // Nothing is reported anywhere else: the rows before and after it still verify.
        Assert.All(found, b => Assert.Equal(2, b.Sequence));
        var row = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected), r => r.Payload.Contains(kind));
        Assert.Equal((AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA), (row.JurisdictionId, row.AgencyId));
    }

    [Fact]
    public async Task A_records_listed_subjects_are_part_of_its_content()
    {
        var search = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: 3);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);

        await using (var db = _h.RawRecords())
            await db.Set<AuditEntrySubjectReadModel>().Where(s => s.AuditEntryId == search && s.Ordinal == 1)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RecordNumber, 777));

        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.Sequence == 1 && b.Kind == AuditBreakKinds.AlteredContent);
    }

    [Theory]
    [InlineData(2, AuditBreakKinds.MissingRows)]
    [InlineData(1, AuditBreakKinds.MissingRows)]
    [InlineData(3, AuditBreakKinds.DeletedTail)]
    public async Task A_deleted_row_is_found_at_its_entry(long deleted, string kind)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
            ids.Add(await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA));
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);

        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainSequence == deleted).ExecuteDeleteAsync();

        // Found by the next daily run, not only the weekly one in full: the chain no longer runs without a gap.
        await _h.VerifyAsync();
        var found = Assert.Single(await _h.BreaksAsync());
        Assert.Equal((AgencyChain(AuditIntegrityHarness.AgencyA), deleted, kind), (found.ChainId, found.Sequence, found.Kind));
    }

    [Fact]
    public async Task A_row_given_a_sequence_another_row_has_is_found_with_the_unique_index_dropped()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        AuditLogReadModel genuine;
        await using (var read = _h.RawRecords())
            genuine = await read.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.ChainSequence == 2);

        // Someone with the database drops the index that keeps sequences unique, and slips a row in at entry 2.
        var inserted = await _h.InsertWithoutMacAsync();
        await using (var db = _h.RawRecords())
        {
            await db.Database.ExecuteSqlRawAsync("DROP INDEX \"IX_AuditTrailEntries_ChainId_ChainSequence\"");
            await db.AuditLogReadModels.Where(r => r.Id == inserted).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ChainId, genuine.ChainId)
                .SetProperty(r => r.ChainSequence, 2)
                .SetProperty(r => r.PreviousHash, genuine.PreviousHash)
                .SetProperty(r => r.Hash, genuine.Hash));
        }

        await _h.VerifyAsync();
        Assert.Contains(await _h.BreaksAsync(), b =>
            b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA) && b.Sequence == 2 && b.Kind == AuditBreakKinds.UnauthenticatedInsert);
    }

    [Fact]
    public async Task A_deleted_tail_stays_a_gap_once_the_chain_grows_past_it()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainSequence == 2).ExecuteDeleteAsync();

        // The next row continues from the head, not from what the table still holds.
        var next = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(3, (await _h.RowAsync(next)).ChainSequence);

        await _h.VerifyAsync(full: true);
        var found = Assert.Single(await _h.BreaksAsync());
        Assert.Equal((2L, AuditBreakKinds.MissingRows), (found.Sequence, found.Kind));
    }

    [Fact]
    public async Task A_deleted_chain_is_found_from_its_head()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainId == AgencyChain(AuditIntegrityHarness.AgencyB)).ExecuteDeleteAsync();

        await _h.VerifyAsync();
        var found = Assert.Single(await _h.BreaksAsync());
        Assert.Equal((AgencyChain(AuditIntegrityHarness.AgencyB), AuditBreakKinds.DeletedChain), (found.ChainId, found.Kind));
    }

    [Fact]
    public async Task A_row_inserted_without_a_MAC_is_sealed_flagged_and_reported_once()
    {
        await _h.WriteChangeAsync();
        var inserted = await _h.InsertWithoutMacAsync();
        await _h.WriteChangeAsync();

        await _h.SealAllAsync();

        var row = await _h.RowAsync(inserted);
        Assert.Equal(AuditSealFlags.Unauthenticated, row.SealFlag);
        var found = Assert.Single(await _h.BreaksAsync());
        Assert.Equal((RecordsChain, row.ChainSequence!.Value, AuditBreakKinds.UnauthenticatedInsert), (found.ChainId, found.Sequence, found.Kind));

        // Known from now on: verifying finds it again and reports nothing new, and it is MAC'd as it was found.
        var result = await _h.VerifyAsync(full: true);
        Assert.Equal((1, 0), (result.Breaks, result.NewBreaks));
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected));
    }

    [Fact]
    public async Task A_row_given_a_sequence_but_no_chain_is_still_sealed_into_its_chain_and_reported()
    {
        // From the security review: a sequence with no chain once kept a row out of the sealer and the verifier alike.
        await _h.WriteChangeAsync();
        var inserted = await _h.InsertWithoutMacAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == inserted).ExecuteUpdateAsync(s => s.SetProperty(r => r.ChainSequence, 1));

        await _h.SealAllAsync();

        var row = await _h.RowAsync(inserted);
        Assert.Equal((RecordsChain, AuditSealFlags.Unauthenticated), (row.ChainId, row.SealFlag));
        var found = await _h.BreaksAsync();
        Assert.Contains(found, b => b.Sequence == row.ChainSequence && b.Kind == AuditBreakKinds.UnauthenticatedInsert);
        Assert.Contains(found, b => b.Sequence == row.ChainSequence && b.Kind == AuditBreakKinds.AlteredRow);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_the_epochs_never_opens_a_legacy_window_for_rows_inserted_since(bool restart)
    {
        // From the security review: with the epochs gone, a start (or the sealer itself) once took the installation for
        // one where integrity was only beginning, and sealed backdated rows with no MAC as legacy, under the real key.
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        var forged = await _h.InsertWithoutMacAsync(DateTime.UtcNow.AddDays(-3));
        await using (var auth = _h.RawAccounts())
            await auth.AuditEpochs.ExecuteDeleteAsync();

        if (restart)
        {
            await _h.RestartAsync();
            var epoch = await _h.StartAsync();
            Assert.Equal((1, AuditEpochReasons.EpochsMissing, false), (epoch!.Number, epoch.Reason, epoch.LegacyWindowOpen));
        }
        await _h.SealAllAsync();

        Assert.Equal(AuditSealFlags.Unauthenticated, (await _h.RowAsync(forged)).SealFlag);
        var found = await _h.BreaksAsync();
        Assert.Contains(found, b => b.ChainId == AuditChainVerifier.EpochsChain && b.Kind == AuditBreakKinds.AlteredHead);
        Assert.Contains(found, b => b.Kind == AuditBreakKinds.UnauthenticatedInsert);
    }

    [Fact]
    public async Task A_row_inserted_with_another_rows_MAC_is_an_unauthenticated_insert()
    {
        var genuine = await _h.WriteChangeAsync();
        var inserted = await _h.InsertWithoutMacAsync();
        var copied = await _h.RowAsync(genuine);
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == inserted).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.RowMac, copied.RowMac)
                .SetProperty(r => r.ContentDigest, copied.ContentDigest)
                .SetProperty(r => r.RowMacKeyId, copied.RowMacKeyId));

        await _h.SealAllAsync();

        var row = await _h.RowAsync(inserted);
        Assert.Equal(AuditSealFlags.Unauthenticated, row.SealFlag);
        Assert.Contains(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.UnauthenticatedInsert && b.Sequence == row.ChainSequence);
    }

    [Fact]
    public async Task A_row_changed_before_it_is_sealed_is_found_by_its_write_time_MAC()
    {
        var target = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == target).ExecuteUpdateAsync(s => s.SetProperty(r => r.Outcome, AuditOutcomes.Denied));

        await _h.SealAllAsync();

        Assert.Equal(AuditSealFlags.Unauthenticated, (await _h.RowAsync(target)).SealFlag);
        var found = Assert.Single(await _h.BreaksAsync());
        Assert.Equal(AuditBreakKinds.UnauthenticatedInsert, found.Kind);
        Assert.Contains("does not match its write-time MAC", found.Detail);
    }

    [Fact]
    public async Task Rows_written_before_integrity_began_are_sealed_as_legacy_and_protected_from_then_on()
    {
        // A records database whose rows predate integrity, as the demo's did at this deploy.
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        var before = DateTime.UtcNow.AddMinutes(-10);
        var legacy = await h.InsertWithoutMacAsync(before);
        // Not cut to the millisecond, as rows written before it were not.
        var finer = await h.InsertWithoutMacAsync(before.AddTicks(9_999));

        var epoch = await h.StartAsync();
        Assert.Equal((1, AuditEpochReasons.IntegrityStarted, true), (epoch!.Number, epoch.Reason, epoch.LegacyWindowOpen));
        Assert.Single(await h.IntegrityRowsAsync(IntegrityActions.EpochStarted));

        await h.SealAllAsync();
        Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(legacy)).SealFlag);
        Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(finer)).SealFlag);
        Assert.Empty(await h.BreaksAsync());

        // Once every legacy row is sealed the window closes, with a row that says so, and a row with no MAC is then an
        // unauthenticated insert, however old it claims to be.
        var late = await h.InsertWithoutMacAsync(before);
        await h.SealAllAsync();
        Assert.Single(await h.IntegrityRowsAsync(IntegrityActions.Sealed));
        Assert.Equal(AuditSealFlags.Unauthenticated, (await h.RowAsync(late)).SealFlag);

        // A legacy row is MAC'd when sealed: changing it afterwards is found.
        await using (var db = h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == legacy).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Nothing happened."));
        await h.VerifyAsync(full: true);
        Assert.Contains(await h.BreaksAsync(), b => b.Sequence == 1 && b.Kind == AuditBreakKinds.AlteredContent);
        Assert.DoesNotContain(await h.BreaksAsync(), b => b.Sequence == 2);
    }

    [Fact]
    public async Task A_records_database_created_afresh_starts_a_new_epoch_and_keeps_the_old_heads()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteChangeAsync();
        await _h.SealAllAsync();

        // The demo's reset: an empty records database, the same accounts database.
        await _h.RecreateRecordsDatabaseAsync();
        await _h.RestartAsync();
        var epoch = await _h.StartAsync(recordsDatabaseEmpty: true);
        Assert.Equal((2, AuditEpochReasons.RecordsDatabaseEmpty), (epoch!.Number, epoch.Reason));
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.EpochStarted));

        var next = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(1, (await _h.RowAsync(next)).ChainSequence);

        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);
        await using var auth = _h.RawAccounts();
        Assert.Equal(2, await auth.AuditChainHeads.CountAsync(h => h.Epoch == 1));
        Assert.True(await auth.AuditChainHeads.AnyAsync(h => h.Epoch == 2 && h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA)));
    }

    [Fact]
    public async Task An_empty_records_database_under_an_epoch_that_sealed_nothing_keeps_that_epoch()
    {
        // A start over an empty database that stopped before writing anything, then started again: nothing to lose.
        await _h.RestartAsync();
        Assert.Null(await _h.StartAsync(recordsDatabaseEmpty: true));
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.EpochStarted));
    }

    [Fact]
    public async Task A_forged_head_is_replaced_by_the_next_batch_so_a_tail_deleted_later_is_still_found()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await using (var auth = _h.RawAccounts())
            await auth.AuditChainHeads.Where(h => h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA))
                .ExecuteUpdateAsync(s => s.SetProperty(h => h.Sequence, 1_000_000));

        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        // The sealer did not continue from the forged head, reported it, and signed the true one in its place.
        Assert.Contains(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.AlteredHead && b.Sequence == 1_000_000);
        await using (var auth = _h.RawAccounts())
            Assert.Equal(3, (await auth.AuditChainHeads.SingleAsync(h => h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA))).Sequence);

        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA) && r.ChainSequence == 3).ExecuteDeleteAsync();
        await _h.VerifyAsync();
        Assert.Contains(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.DeletedTail && b.Sequence == 3);
    }

    [Fact]
    public async Task Changing_a_configured_key_starts_a_new_epoch_and_the_new_epoch_verifies()
    {
        var first = new byte[32];
        Random.Shared.NextBytes(first);
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = Convert.ToBase64String(first);
        await _h.RestartAsync();
        await _h.StartAsync();
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        var second = new byte[32];
        Random.Shared.NextBytes(second);
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = Convert.ToBase64String(second);
        await _h.RestartAsync();
        var epoch = await _h.StartAsync();
        Assert.Equal(AuditEpochReasons.KeyUnavailable, epoch!.Reason);

        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await _h.VerifyAsync(full: true);

        // The new epoch, its heads and its progress check out; only the rows the first key MAC'd cannot be checked.
        var found = await _h.BreaksAsync();
        Assert.DoesNotContain(found, b => b.Kind == AuditBreakKinds.AlteredHead);
        Assert.Contains(found, b => b.Kind == AuditBreakKinds.KeyUnavailable);
    }

    [Fact]
    public async Task Rows_naming_a_key_the_accounts_database_no_longer_has_are_one_break_not_one_each()
    {
        for (var i = 0; i < 5; i++)
            await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        // The accounts database restored from before the key was made: the key's row is gone.
        await using (var auth = _h.RawAccounts())
            await auth.AuditKeys.ExecuteDeleteAsync();
        await _h.RestartAsync();
        await _h.StartAsync();
        await _h.VerifyAsync(full: true);

        var chain = (await _h.BreaksAsync()).Where(b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA)).ToList();
        Assert.Single(chain, b => b.Kind == AuditBreakKinds.AlteredRow);
    }

    [Fact]
    public async Task Emptying_the_records_database_without_recreating_it_is_every_chain_deleted()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteChangeAsync();
        await _h.SealAllAsync();

        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.ExecuteDeleteAsync();
        await _h.RestartAsync();
        Assert.Null(await _h.StartAsync(recordsDatabaseEmpty: false));

        await _h.VerifyAsync();
        Assert.Equal(2, (await _h.BreaksAsync()).Count(b => b.Kind == AuditBreakKinds.DeletedChain));
    }

    [Fact]
    public async Task Lost_data_protection_keys_start_a_new_key_and_epoch_and_the_old_rows_cannot_be_checked()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        var oldKey = (await _h.Keys.CurrentAsync()).Id;

        await _h.RestartAsync(loseDataProtectionKeys: true);
        var epoch = await _h.StartAsync();
        Assert.Equal(AuditEpochReasons.KeyUnavailable, epoch!.Reason);
        Assert.NotEqual(oldKey, (await _h.Keys.CurrentAsync()).Id);
        Assert.Equal(AuditKeyState.Unavailable, (await _h.Keys.FindAsync(oldKey)).State);

        // The chain goes on with the new key, from where it was.
        var next = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(3, (await _h.RowAsync(next)).ChainSequence);

        await _h.VerifyAsync(full: true);
        var found = Assert.Single(await _h.BreaksAsync());
        Assert.Equal((1L, AuditBreakKinds.KeyUnavailable), (found.Sequence, found.Kind));
    }

    [Fact]
    public async Task A_configured_key_takes_over_and_is_never_stored_and_earlier_rows_still_verify()
    {
        var before = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        var generated = (await _h.Keys.CurrentAsync()).Id;

        var configured = new byte[32];
        Random.Shared.NextBytes(configured);
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = Convert.ToBase64String(configured);
        await _h.RestartAsync();
        await _h.StartAsync();

        var after = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);

        var key = await _h.Keys.CurrentAsync();
        Assert.NotEqual(generated, key.Id);
        Assert.Equal(generated, (await _h.RowAsync(before)).RowMacKeyId);
        Assert.Equal(key.Id, (await _h.RowAsync(after)).RowMacKeyId);
        await using var auth = _h.RawAccounts();
        var stored = await auth.AuditKeys.SingleAsync(k => k.Id == key.Id);
        Assert.Equal((AuditKeySources.Configured, (string?)null), (stored.Source, stored.ProtectedKey));
        Assert.DoesNotContain(Convert.ToHexString(configured).ToLowerInvariant()[..16], stored.KeyCheck);
        Assert.NotNull((await auth.AuditKeys.SingleAsync(k => k.Id == generated)).RetiredUtc);
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA==")]
    public async Task A_configured_key_that_is_not_32_bytes_of_base64_fails_without_quoting_it(string value)
    {
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = value;
        await _h.RestartAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _h.Keys.EnsureLoadedAsync());
        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public async Task A_generated_key_is_stored_only_protected_and_never_shows_in_its_text()
    {
        var key = await _h.Keys.CurrentAsync();
        await using var auth = _h.RawAccounts();
        var stored = await auth.AuditKeys.SingleAsync();
        Assert.Equal((AuditKeySources.Generated, AuditKeyPurposes.Integrity), (stored.Source, stored.Purpose));
        Assert.NotNull(stored.ProtectedKey);
        Assert.Equal($"Audit key {key.Id}", key.ToString());

        // The protected value cannot be read without this host's Data Protection keys.
        await _h.RestartAsync(loseDataProtectionKeys: true);
        Assert.NotEqual(key.Id, (await _h.Keys.CurrentAsync()).Id);
    }

    [Theory]
    [InlineData("head")]
    [InlineData("epoch")]
    [InlineData("progress")]
    public async Task A_forged_record_in_the_accounts_database_is_an_altered_head(string what)
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await _h.VerifyAsync();

        await using (var auth = _h.RawAccounts())
        {
            await (what switch
            {
                "head" => auth.AuditChainHeads.ExecuteUpdateAsync(s => s.SetProperty(h => h.Sequence, 1)),
                "epoch" => auth.AuditEpochs.ExecuteUpdateAsync(s => s.SetProperty(e => e.Reason, AuditEpochReasons.RecordsDatabaseEmpty)),
                _ => auth.AuditChainVerifications.ExecuteUpdateAsync(s => s.SetProperty(v => v.FullVerifiedUtc, DateTime.UtcNow.AddYears(1))),
            });
        }

        await _h.VerifyAsync();
        Assert.Contains(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.AlteredHead);
    }

    [Fact]
    public async Task The_daily_run_reads_only_new_rows_and_each_chain_is_checked_in_full_weekly()
    {
        var old = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(1, (await _h.VerifyAsync()).Entries);

        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == old).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Viewed nothing."));
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        // The next day: the agency's chain from its new row only (the system's chain, new since, is read from its start).
        _h.Clock.Now = _h.Clock.Now.AddDays(1);
        var daily = await _h.VerifyAsync();
        Assert.Equal(0, daily.Breaks);

        // A week after its last check in full, the agency's chain is read again from its start.
        _h.Clock.Now = _h.Clock.Now.AddDays(6);
        var weekly = await _h.VerifyAsync();
        Assert.Equal(1, weekly.FullChains);
        Assert.Contains(await _h.BreaksAsync(), b => b.Sequence == 1 && b.Kind == AuditBreakKinds.AlteredContent);
    }

    [Fact]
    public async Task Moving_heads_and_keys_writes_no_account_rows()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await _h.VerifyAsync();

        await using var db = _h.RawRecords();
        Assert.False(await db.AuditLogReadModels.AnyAsync(r => r.Category == AuditCategories.Account));
    }

    [Fact]
    public async Task Two_sealers_at_once_never_give_one_entry_two_places()
    {
        for (var i = 0; i < 60; i++)
            await _h.WriteAccessAsync(i % 2 == 0 ? AuditIntegrityHarness.AgencyA : AuditIntegrityHarness.AgencyB);

        // A second process's sealer: its own services over the same databases and the same key.
        await using var other = await _h.SecondProcessAsync();
        await Task.WhenAll(
            Task.Run(_h.SealAllAsync),
            Task.Run(other.SealAllAsync));
        await _h.SealAllAsync();

        await using var raw = _h.RawRecords();
        var places = await raw.AuditLogReadModels.Where(r => r.Category != AuditCategories.Integrity)
            .Select(r => new { r.ChainId, r.ChainSequence }).ToListAsync();
        Assert.All(places, p => Assert.NotNull(p.ChainSequence));
        Assert.Equal(places.Count, places.Distinct().Count());
        Assert.Equal(0, (await _h.VerifyAsync()).Breaks);
    }
}

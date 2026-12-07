using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
        { nameof(AuditLogReadModel.Id), AuditBreakKinds.AlteredRow },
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
        { nameof(AuditLogReadModel.RecordType), AuditBreakKinds.AlteredContent },
        { nameof(AuditLogReadModel.RestrictedRecordId), AuditBreakKinds.AlteredContent },
        { nameof(AuditLogReadModel.EventId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.EventType), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.ActionType), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.Category), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.Source), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.SessionId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.CorrelationId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.RequestName), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.DurationMs), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.ResponseBytes), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.SubjectCount), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.JurisdictionId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.AggregateVersion), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.RowMacKeyId), AuditBreakKinds.AlteredRow },
        { nameof(AuditLogReadModel.HashKeyId), AuditBreakKinds.AlteredRow },
    };

    // Every column of an audit row is covered by the canonical form (AuditCanonical, version 1), or is the chain's own.
    // A column added later fails here until it is added to a version 2 of the form and to this list.
    [Fact]
    public async Task Every_column_of_an_audit_row_is_covered_by_the_canonical_form()
    {
        await using var db = _h.RawRecords();
        var columns = db.Model.FindEntityType(typeof(AuditLogReadModel))!.GetProperties().Select(p => p.Name).Order().ToList();
        string[] content = ["RecordType", "AggregateId", "RecordNumber", "RestrictedRecordId", "Message", "Payload"];
        string[] row = ["Id", "EventId", "EventType", "Severity", "OccurredOnUtc", "JurisdictionId", "AgencyId", "AggregateVersion",
            "ActionType", "Category", "Outcome", "Source", "UserId", "UserDisplayName", "ClientAddress", "SessionId", "CorrelationId",
            "RequestName", "DurationMs", "ResponseBytes", "SubjectCount", "ContentDigest", "RowMacKeyId"];
        string[] chain = ["ChainId", "ChainSequence", "PreviousHash", "RowMac", "SealFlag", "HashKeyId", "Hash"];
        Assert.Equal(content.Concat(row).Concat(chain).Order().ToList(), columns);
    }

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
                nameof(AuditLogReadModel.Id) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Id, Guid.NewGuid())),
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
                nameof(AuditLogReadModel.RecordType) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.RecordType, "Incident")),
                nameof(AuditLogReadModel.RestrictedRecordId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.RestrictedRecordId, Guid.NewGuid())),
                nameof(AuditLogReadModel.EventId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.EventId, Guid.NewGuid())),
                nameof(AuditLogReadModel.EventType) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.EventType, "Other")),
                nameof(AuditLogReadModel.ActionType) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.ActionType, "Search")),
                nameof(AuditLogReadModel.Category) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Category, "Search")),
                nameof(AuditLogReadModel.Source) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.Source, AuditSources.Api)),
                nameof(AuditLogReadModel.SessionId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.SessionId, "sid-2")),
                nameof(AuditLogReadModel.CorrelationId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.CorrelationId, Guid.NewGuid())),
                nameof(AuditLogReadModel.RequestName) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.RequestName, "OtherQuery")),
                nameof(AuditLogReadModel.DurationMs) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.DurationMs, 999)),
                nameof(AuditLogReadModel.ResponseBytes) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.ResponseBytes, 1)),
                nameof(AuditLogReadModel.SubjectCount) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.SubjectCount, 7)),
                nameof(AuditLogReadModel.JurisdictionId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.JurisdictionId, Guid.NewGuid())),
                nameof(AuditLogReadModel.AggregateVersion) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.AggregateVersion, 9)),
                nameof(AuditLogReadModel.RowMacKeyId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.RowMacKeyId, Guid.NewGuid())),
                nameof(AuditLogReadModel.HashKeyId) => rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.HashKeyId, Guid.NewGuid())),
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
    public async Task Rows_written_before_integrity_began_are_MACd_at_startup_and_a_row_with_no_MAC_is_never_legacy_after()
    {
        // A records database whose rows predate integrity, as the demo's did at this deploy.
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        var before = DateTime.UtcNow.AddMinutes(-10);
        var legacy = await h.InsertWithoutMacAsync(before);
        // Not cut to the millisecond, as rows written before it were not.
        var finer = await h.InsertWithoutMacAsync(before.AddTicks(9_999));

        var epoch = await h.StartAsync();
        Assert.Equal((1, AuditEpochReasons.IntegrityStarted), (epoch!.Number, epoch.Reason));

        // MAC'd by the start itself, before anything is served, and the window closed there: nobody can have a row slipped
        // in later taken for one of them (from the integrity review).
        foreach (var id in new[] { legacy, finer })
        {
            var row = await h.RowAsync(id);
            Assert.Equal(AuditSealFlags.Legacy, row.SealFlag);
            Assert.NotNull(row.RowMac);
            Assert.Null(row.ChainSequence);
        }
        await using (var auth = h.RawAccounts())
        {
            var stored = await auth.AuditEpochs.SingleAsync();
            Assert.NotNull(stored.LegacyBeforeUtc);
            Assert.False(stored.LegacyWindowOpen);
        }
        Assert.Contains("2 entries", Assert.Single(await h.IntegrityRowsAsync(IntegrityActions.EpochStarted)).Message);

        var late = await h.InsertWithoutMacAsync(before);
        await h.SealAllAsync();
        Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(legacy)).SealFlag);
        Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(finer)).SealFlag);
        Assert.Equal(AuditSealFlags.Unauthenticated, (await h.RowAsync(late)).SealFlag);
        var lateSequence = (await h.RowAsync(late)).ChainSequence;
        Assert.All(await h.BreaksAsync(), b => Assert.Equal((AuditBreakKinds.UnauthenticatedInsert, lateSequence), (b.Kind, (long?)b.Sequence)));

        // A legacy row cannot change unseen afterwards.
        await using (var db = h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == legacy).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Nothing happened."));
        await h.VerifyAsync(full: true);
        var legacySequence = (await h.RowAsync(legacy)).ChainSequence;
        Assert.Contains(await h.BreaksAsync(), b => b.Sequence == legacySequence && b.Kind == AuditBreakKinds.AlteredContent);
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

    // From the integrity review (round 1): attacks by someone who can write the records database alone.

    [Fact]
    public async Task A_row_sealed_in_this_epoch_relabelled_with_a_lost_key_is_an_altered_row()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        var oldKey = (await _h.Keys.CurrentAsync()).Id;
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        var target = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        // Rewritten, with a digest that matches, and named as sealed by the key that can no longer be checked.
        var row = await _h.RowAsync(target);
        await using (var db = _h.RawRecords())
        {
            await db.AuditLogReadModels.Where(r => r.Id == target).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Viewed nothing."));
            var altered = await db.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.Id == target);
            var digest = AuditCanonical.Sha256(AuditCanonical.Content(altered, []));
            await db.AuditLogReadModels.Where(r => r.Id == target).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ContentDigest, digest)
                .SetProperty(r => r.RowMacKeyId, oldKey)
                .SetProperty(r => r.HashKeyId, oldKey));
        }

        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.Sequence == row.ChainSequence && b.Kind == AuditBreakKinds.AlteredRow);
    }

    [Fact]
    public async Task A_row_whose_time_cannot_be_read_stops_neither_the_sealer_nor_the_verifier()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, message: "Sealed before.");
        await _h.SealAllAsync();
        var unsealed = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, message: "Spoiled unsealed.");
        var after = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        await using (var db = _h.RawRecords())
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE \"AuditTrailEntries\" SET \"OccurredOnUtc\" = '50000-01-01 00:00:00' WHERE \"Message\" = 'Spoiled unsealed.'");
            await db.Database.ExecuteSqlRawAsync("UPDATE \"AuditTrailEntries\" SET \"OccurredOnUtc\" = '50000-01-01 00:00:00' WHERE \"Message\" = 'Sealed before.'");
        }

        await _h.SealAllAsync();
        Assert.NotNull((await _h.RowAsync(after)).ChainSequence);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AuditChainSealer.UnreadablePrefix + unsealed.ToString("D"));
        // Its Integrity row is the system's, not filed under a jurisdiction named after the row's id.
        var reported = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected), r => r.Payload.Contains(unsealed.ToString("D")));
        Assert.Equal((null, null), (reported.JurisdictionId, reported.AgencyId));

        var result = await _h.VerifyAsync(full: true);
        Assert.True(result.Chains >= 2);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA) && b.Sequence == 1 && b.Kind == AuditBreakKinds.AlteredRow);
    }

    [Fact]
    public async Task A_row_given_the_largest_sequence_stops_nothing_and_is_found()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        var planted = await _h.InsertWithoutMacAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == planted).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ChainId, AgencyChain(AuditIntegrityHarness.AgencyA))
                .SetProperty(r => r.ChainSequence, long.MaxValue));

        var next = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(2, (await _h.RowAsync(next)).ChainSequence);

        await _h.VerifyAsync(full: true);
        Assert.NotEmpty((await _h.BreaksAsync()).Where(b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA)));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-7L)]
    public async Task A_row_placed_below_the_first_entry_of_a_chain_is_found(long place)
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);

        // A row with any content, placed where the walk from entry 1 never reads (round 2 review).
        var planted = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, message: "Viewed incident 10023.");
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == planted).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ChainId, AgencyChain(AuditIntegrityHarness.AgencyA))
                .SetProperty(r => r.ChainSequence, place));

        var result = await _h.VerifyAsync();
        Assert.True(result.Breaks > 0);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA)
            && b.Sequence == place && b.Kind == AuditBreakKinds.UnauthenticatedInsert);
        // Only the clean run before it passed.
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.VerificationPassed));
    }

    [Fact]
    public async Task A_full_page_of_rows_ending_at_the_largest_sequence_ends_the_walk_and_later_chains_are_still_checked()
    {
        // A whole page planted at the top of an access chain, which is checked before the records chain (round 2 review).
        var planted = new List<Guid>();
        for (var i = 0; i < AuditChainVerifier.PageSize; i++)
            planted.Add(await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB));
        await using (var db = _h.RawRecords())
        {
            for (var i = 0; i < planted.Count; i++)
            {
                var place = long.MaxValue - planted.Count + 1 + i;
                await db.AuditLogReadModels.Where(r => r.Id == planted[i]).ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.ChainId, AgencyChain(AuditIntegrityHarness.AgencyB))
                    .SetProperty(r => r.ChainSequence, place));
            }
        }
        var change = await _h.WriteChangeAsync();
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == change).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Nothing changed."));

        await _h.VerifyAsync(full: true).WaitAsync(TimeSpan.FromMinutes(2));

        var found = await _h.BreaksAsync();
        Assert.Contains(found, b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyB) && b.Kind == AuditBreakKinds.MissingRows && b.Sequence == 1);
        Assert.DoesNotContain(found, b => b.Sequence < 1);
        Assert.Contains(found, b => b.ChainId == RecordsChain && b.Kind == AuditBreakKinds.AlteredContent);
    }

    [Fact]
    public async Task A_chain_deleted_whole_after_a_new_keys_epoch_is_found_though_it_sealed_nothing_since()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB);
        await _h.SealAllAsync();
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        // Only agency A writes in the new epoch; then agency B's chain is deleted whole (round 2 review).
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainId == AgencyChain(AuditIntegrityHarness.AgencyB)).ExecuteDeleteAsync();

        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyB) && b.Kind == AuditBreakKinds.DeletedChain);
    }

    [Fact]
    public async Task A_first_start_MACs_rows_from_before_integrity_in_batches_that_end_inside_a_millisecond()
    {
        // More than two batches, three rows to a millisecond so a batch ends inside one, some with listed subjects (1.4 PR
        // 5d: the step is set-based, so a real agency's rows do not outlast the deploy's health wait).
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        var ids = await h.InsertManyWithoutMacAsync(2 * AuditEpochService.LegacyBatch + 37, DateTime.UtcNow.AddDays(-30));

        await h.StartAsync();

        await using (var db = h.RawRecords())
        {
            var rows = await db.AuditLogReadModels.AsNoTracking().Where(r => r.Category != AuditCategories.Integrity).ToListAsync();
            Assert.Equal(ids.Count, rows.Count);
            Assert.All(rows, r => Assert.Equal((AuditSealFlags.Legacy, true, true), (r.SealFlag, r.RowMac is not null, r.ContentDigest is not null)));
        }
        Assert.Contains($"{ids.Count:N0} entries", Assert.Single(await h.IntegrityRowsAsync(IntegrityActions.EpochStarted)).Message);

        await h.SealAllAsync();
        var verified = await h.VerifyAsync(full: true);
        Assert.Equal(0, verified.Breaks);

        // The digest covers a legacy row's listed subjects.
        await using (var db = h.RawRecords())
        {
            await db.Set<AuditEntrySubjectReadModel>().Where(s => s.AuditEntryId == ids[7] && s.Ordinal == 0)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RecordNumber, 1));
        }
        await h.VerifyAsync(full: true);
        var sequence = (await h.RowAsync(ids[7])).ChainSequence;
        Assert.Contains(await h.BreaksAsync(), b => b.Kind == AuditBreakKinds.AlteredContent && b.Sequence == sequence);
    }

    [Fact]
    public async Task A_first_start_that_stopped_while_it_MACd_the_legacy_rows_is_finished_by_the_next()
    {
        await using var h = await AuditIntegrityHarness.SqliteAsync();
        var before = DateTime.UtcNow.AddMinutes(-10);
        var done = await h.InsertWithoutMacAsync(before);
        var left = await h.InsertWithoutMacAsync(before);

        // The first start saved its epoch with the window open, and stopped after it MAC'd one row (round 2 review).
        var key = await h.Keys.EnsureLoadedAsync();
        await using (var auth = h.RawAccounts())
        {
            auth.AuditEpochs.Add(AuditEpoch.Start(1, DateTime.UtcNow, AuditEpochReasons.IntegrityStarted, DateTime.UtcNow, key));
            await auth.SaveChangesAsync();
        }
        await using (var db = h.RawRecords())
        {
            var row = await db.AuditLogReadModels.AsNoTracking().SingleAsync(r => r.Id == done);
            var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, []));
            await db.AuditLogReadModels.Where(r => r.Id == done).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ContentDigest, digest)
                .SetProperty(r => r.RowMac, key.Mac(AuditCanonical.Row(row, digest, key.Id)))
                .SetProperty(r => r.RowMacKeyId, key.Id)
                .SetProperty(r => r.SealFlag, AuditSealFlags.Legacy));
        }

        Assert.Null(await h.StartAsync());

        foreach (var id in new[] { done, left })
            Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(id)).SealFlag);
        await using (var auth = h.RawAccounts())
            Assert.False((await auth.AuditEpochs.SingleAsync()).LegacyWindowOpen);
        Assert.Contains("stopped", Assert.Single(await h.IntegrityRowsAsync(IntegrityActions.EpochStarted)).Message);

        // And the window stays closed: a row with no MAC after it is an unauthenticated insert, on this start or the next.
        Assert.Null(await h.StartAsync());
        var late = await h.InsertWithoutMacAsync(before);
        await h.SealAllAsync();
        await h.VerifyAsync(full: true);
        Assert.Equal(AuditSealFlags.Unauthenticated, (await h.RowAsync(late)).SealFlag);
        Assert.All(await h.BreaksAsync(), b => Assert.Equal(AuditBreakKinds.UnauthenticatedInsert, b.Kind));
        Assert.Equal(AuditSealFlags.Legacy, (await h.RowAsync(left)).SealFlag);
    }

    [Fact]
    public async Task A_head_left_behind_when_the_key_is_lost_does_not_make_the_next_row_an_altered_one()
    {
        var first = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await PutHeadBackAsync(AgencyChain(AuditIntegrityHarness.AgencyA), first);
        // The same restart loses the key, so the sealer cannot walk past the head to entry 2 and links entry 3 to entry 1.
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        await _h.Sealer.CatchUpHeadsAsync(CancellationToken.None);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        await _h.VerifyAsync(full: true);
        var found = await _h.BreaksAsync();
        Assert.Contains(found, b => b.Kind == AuditBreakKinds.KeyUnavailable);
        Assert.DoesNotContain(found, b => b.Kind == AuditBreakKinds.AlteredRow);
    }

    [Fact]
    public async Task A_forged_head_found_when_the_sealer_starts_is_replaced_and_reported()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await using (var auth = _h.RawAccounts())
            await auth.AuditChainHeads.ExecuteUpdateAsync(s => s.SetProperty(h => h.Sequence, 1));

        await _h.Sealer.CatchUpHeadsAsync(CancellationToken.None);

        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA) && b.Kind == AuditBreakKinds.AlteredHead);
        await using (var auth = _h.RawAccounts())
            Assert.Equal(2, (await auth.AuditChainHeads.SingleAsync(h => h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA))).Sequence);
    }

    [Fact]
    public async Task A_break_the_accounts_database_cannot_record_is_still_written_to_the_trail()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        var target = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        // The break records cannot be written (the accounts database fails on them), and a row is altered (round 3 review).
        await using (var auth = _h.RawAccounts())
            await auth.Database.ExecuteSqlRawAsync("DROP TABLE \"AuditChainBreaks\"");
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == target).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Viewed nothing."));

        var result = await _h.VerifyAsync(full: true);

        Assert.True(result.NewBreaks > 0);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected), r => r.Payload.Contains(AuditBreakKinds.AlteredContent));
    }

    [Fact]
    public async Task The_sealer_service_catches_up_the_heads_then_seals_each_row_as_it_is_saved()
    {
        var first = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await PutHeadBackAsync(AgencyChain(AuditIntegrityHarness.AgencyA), first);

        var service = new AuditChainSealerService(
            _h.Sealer, _h.Services.GetRequiredService<AuditSealSignal>(), NullLogger<AuditChainSealerService>.Instance);
        await service.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(2, await EventuallyAsync(async () =>
            {
                await using var auth = _h.RawAccounts();
                return (long?)(await auth.AuditChainHeads.AsNoTracking().SingleAsync(h => h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA))).Sequence;
            }, 2));

            var saved = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
            Assert.Equal(3, await EventuallyAsync(async () => (await _h.RowAsync(saved)).ChainSequence, 3));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Reads a value until it is the one expected, for up to 30 seconds; returns the last read.</summary>
    private static async Task<long?> EventuallyAsync(Func<Task<long?>> read, long expected)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var value = await read();
            if (value == expected || DateTime.UtcNow > until)
                return value;
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Rows_deleted_past_a_head_left_behind_are_found_from_the_verifiers_own_progress()
    {
        var first = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await _h.VerifyAsync();
        await PutHeadBackAsync(AgencyChain(AuditIntegrityHarness.AgencyA), first);

        // Entries 2 and 3 deleted, and the sealer, walking from the head, fills their places again.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainSequence > 1).ExecuteDeleteAsync();
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();

        await _h.VerifyAsync();
        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA)
            && b.Kind is AuditBreakKinds.DeletedTail or AuditBreakKinds.AlteredRow);
    }

    [Fact]
    public async Task A_head_left_behind_is_caught_up_when_the_sealer_starts()
    {
        var first = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await PutHeadBackAsync(AgencyChain(AuditIntegrityHarness.AgencyA), first);

        await _h.Sealer.CatchUpHeadsAsync(CancellationToken.None);

        await using var auth = _h.RawAccounts();
        Assert.Equal(2, (await auth.AuditChainHeads.SingleAsync(h => h.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA))).Sequence);
    }

    [Fact]
    public async Task A_tail_deleted_across_a_new_key_is_found_from_the_earlier_epochs_head()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();

        // Before the chain's next row is sealed under the new key, its last row is deleted.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA) && r.ChainSequence == 2).ExecuteDeleteAsync();

        await _h.VerifyAsync(full: true);
        Assert.Contains(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.DeletedTail && b.Sequence == 2);
    }

    [Fact]
    public async Task Rows_left_unsealed_when_the_key_is_lost_are_MACd_again_and_reported_once()
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        await _h.SealAllAsync();

        var current = (await _h.Keys.CurrentAsync()).Id;
        await using (var db = _h.RawRecords())
        {
            var rows = await db.AuditLogReadModels.AsNoTracking().Where(r => r.ChainId == AgencyChain(AuditIntegrityHarness.AgencyA)).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.Equal((AuditSealFlags.Unverified, (Guid?)current), (r.SealFlag, r.RowMacKeyId)));
        }
        Assert.Single(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.KeyUnavailable);
        // MAC'd again with the new key, so they verify from now on.
        await _h.VerifyAsync(full: true);
        Assert.Single(await _h.BreaksAsync());
    }

    [Fact]
    public async Task A_break_record_planted_in_advance_does_not_silence_the_break()
    {
        var target = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        await _h.SealAllAsync();
        var sequence = (await _h.RowAsync(target)).ChainSequence!.Value;
        var key = await _h.Keys.CurrentAsync();
        await using (var auth = _h.RawAccounts())
        {
            var planted = AuditChainBreak.Detected(AgencyChain(AuditIntegrityHarness.AgencyA), 1, sequence, AuditBreakKinds.AlteredContent, "planted", DateTime.UtcNow, key);
            auth.AuditChainBreaks.Add(planted);
            await auth.SaveChangesAsync();
            await auth.AuditChainBreaks.ExecuteUpdateAsync(s => s.SetProperty(b => b.Mac, new string('0', 64)));
        }
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == target).ExecuteUpdateAsync(s => s.SetProperty(r => r.Message, "Viewed nothing."));

        var result = await _h.VerifyAsync(full: true);
        Assert.Equal(1, result.NewBreaks);
        Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.BreakDetected));
    }

    /// <summary>A head moved back to an earlier row and signed, as one left behind by a process that stopped mid-batch.</summary>
    private async Task PutHeadBackAsync(string chainId, Guid toRow)
    {
        var row = await _h.RowAsync(toRow);
        var key = await _h.Keys.CurrentAsync();
        await using var auth = _h.RawAccounts();
        var head = await auth.AuditChainHeads.AsNoTracking().SingleAsync(h => h.ChainId == chainId);
        await auth.AuditChainHeads.Where(h => h.ChainId == chainId).ExecuteDeleteAsync();
        var back = AuditChainHead.Create(chainId, head.Epoch, head.FirstSequence);
        back.MoveTo(row.ChainSequence!.Value, row.Hash!, DateTime.UtcNow, key);
        auth.AuditChainHeads.Add(back);
        await auth.SaveChangesAsync();
    }
}

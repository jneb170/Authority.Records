using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore (roadmap 1.20 PR 4c, D29 and A4): what an old backup brings back is removed again by the journal
/// that the backup does not hold, or hidden until somebody has dealt with it, and what the journal does not prove is left alone.
/// </summary>
public sealed class CourtOrderRestoreCheckTests : CourtOrderRestoreHarness
{
    private static readonly IReadOnlySet<string> NoExecutor = new HashSet<string>(Permissions.Agency.Except([Permissions.CourtOrderCarryOut]));

    /// <summary>The backup has the pairs and the merges as they were, with what the arrest told: they are put right with the details.</summary>
    [Fact]
    public async Task What_names_were_matched_on_is_put_right_again_after_a_restore()
    {
        var r = await ArrestWithEverythingAsync();
        var matched = await MatchedByTheArrestAsync(r);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId); // why the names were merged
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await using (var db = CreateDb())
            Assert.Equal(4, await db.NameDuplicateCandidates.CountAsync());

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);

        await AssertMatchedOnWhatIsLeftAsync(matched);
    }

    [Fact]
    public async Task What_a_restored_backup_brought_back_is_removed_again_and_the_order_says_so()
    {
        var (r, orderId, ids) = await RemovedAsync();
        var first = await GetAsync(orderId);
        await RestoreAsync();
        Assert.True((await TracesAsync(ids, MayNameIt)).Count > 20);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);

        var report = await CheckAsync();

        Assert.Equal(new CourtOrderRestoreReport(Entries: 1, RemovedAgain: 1, Unresolved: 0, Held: 0, Damaged: 0), report);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.DoesNotContain(StoredFiles.Files.Keys, k => k.Contains(r.PhotoId.ToString("N"), StringComparison.Ordinal));
        Assert.Contains(StoredFiles.Files.Keys, k => k.Contains(r.KeptPhotoId.ToString("N"), StringComparison.Ordinal));
        Assert.Empty(RecordFiles.Files);

        // The order stands as it did, on the day the journal says.
        var entry = await EntryAsync();
        var order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, first.Status), (order.Status, order.Status));
        await using (var db = CreateDb())
        {
            var stored = await db.CourtOrders.SingleAsync(o => o.Id == orderId);
            Assert.Equal((entry.CompletedAtUtc, (Guid?)null), (stored.CarriedOutAtUtc, stored.CarriedOutByUserId));
            Assert.Equal(entry.Id, Assert.Single(stored.ScopeLines).JournalEntryId);
            Assert.True(await db.CourtOrderStoreCounts.CountAsync(c => c.OrderId == orderId) > 20);
            Assert.Empty(await db.CourtOrderPendingFiles.ToListAsync());
        }
        var row = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal((AuditCategories.Integrity, IntegrityActions.RestoredRecordsRemoved, (Guid?)orderId), (row.Category, row.ActionType, row.AggregateId));
        Assert.DoesNotContain(ids, id => $"{row.Message}{row.Payload}".Contains(id.ToString()!, StringComparison.OrdinalIgnoreCase));
        // Records were deleted with nobody asking: somebody hears of it, also when nothing is left to do.
        Assert.Single(await AlertsAsync());
        Assert.False(Status.Failed || Status.Last!.NeedsAttention);

        // And the next check finds nothing to do.
        var content = await ContentAsync();
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(content, await ContentAsync());
        Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal(1, Assert.Single(await AlertsAsync()).Count);
    }

    /// <summary>The backup has the entry of the rewording as it was written, and what it said before goes again with the rest (3.3, "Old and new values in the trail").</summary>
    [Fact]
    public async Task What_a_restored_backup_brings_back_of_a_reworded_text_is_emptied_again()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await TellAsync(r.IncidentId, "Statement", "Wexcombe was booked.");
        await using (var db = CreateDb())
        {
            var narrative = await db.Narratives.Select(n => new { n.Id, n.ContentVersion }).SingleAsync();
            await Send(new UpdateNarrativeContentCommand(narrative.Id, "Statement", "The suspect was booked.", narrative.ContentVersion));
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.Contains("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));

        await CheckAsync();

        Assert.DoesNotContain("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
    }

    /// <summary>And of one that was cleared before the order, which the journal says nothing of: the report is asked for its texts again.</summary>
    [Fact]
    public async Task What_a_restored_backup_brings_back_of_a_cleared_text_is_emptied_again()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var vehicle = await VehicleOnReportAsync(r.IncidentId, "Wexcombe drove it");
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput()));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.Contains("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));

        await CheckAsync();

        Assert.DoesNotContain("AuditTrailEntries.Payload", await TracesAsync(["Wexcombe"]));
    }

    [Theory]
    [InlineData("the order's agency")]
    [InlineData("another agency")]
    public async Task On_whoevers_request_it_runs_it_acts_as_nobody(string from)
    {
        var (_, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        var caller = new SignedIn(Guid.NewGuid(), from == "another agency" ? AgencyB : AgencyA);

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync(caller));

        // Theirs is not what decides whether the order is found, and nothing says that they did it.
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Empty(await TracesAsync([caller.UserId]));
    }

    [Fact]
    public async Task A_check_that_does_not_end_says_so_once_and_the_next_one_that_does_clears_it()
    {
        var (_, _, ids) = await RemovedAsync();
        Executor.JournalUnreadable = new UnauthorizedAccessException("The volume is somebody else's.");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CheckAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CheckAsync());

        Assert.True(Status.Failed);
        var alert = Assert.Single(await AlertsAsync());
        Assert.Equal(1, alert.Count);
        Assert.Contains("did not finish", alert.Detail, StringComparison.Ordinal);
        // What cannot be read is not missing: no copy is written there again.
        Assert.DoesNotContain(Executor.Said.Lines, l => l.Message.Contains("was missing from one of its two homes", StringComparison.Ordinal));

        // It did not end, and still what the accounts database knows of is gone.
        await RestoreAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CheckAsync());
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.True(Status.Failed);

        await RestoreAsync();
        Executor.JournalUnreadable = null;
        using (var stopping = new CancellationTokenSource())
        {
            // The application stopping is no failure.
            stopping.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check.RunAsync(stopping.Token));
        }
        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        Assert.False(Status.Failed);
    }

    [Fact]
    public async Task An_order_the_backup_never_had_is_not_made_up_and_somebody_is_told()
    {
        var r = await ArrestWithEverythingAsync();
        var ids = await IdsOfAsync(r.ArrestId);
        BackUp();
        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        await RestoreAsync();

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        await using var db = CreateDb();
        Assert.Empty(await db.CourtOrders.IgnoreQueryFilters().ToListAsync());
        Assert.Contains("The order itself is not in the register as carried out", Assert.Single(await RowsOfTheCheckAsync()).Message, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_empty_records_database_is_left_alone_whatever_the_epoch(bool epochChanged)
    {
        BackUp();
        await RemovedAsync();
        BackUpAndRestoreEmpty();
        if (epochChanged)
            await StartEpochAsync();
        var content = await ContentAsync();

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        Assert.Equal(content, await ContentAsync());
        Assert.Empty(await RowsOfTheCheckAsync());
        await using var db = CreateDb();
        Assert.Empty(await db.CourtOrders.IgnoreQueryFilters().ToListAsync());
    }

    /// <summary>The nightly reset of the demo: the records database starts again from nothing.</summary>
    private void BackUpAndRestoreEmpty()
    {
        using var db = CreateDb();
        db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = OFF");
        foreach (var table in db.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct())
            db.Database.ExecuteSqlRaw($"DELETE FROM \"{table}\"");
        db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON");
    }

    private async Task StartEpochAsync()
    {
        var key = await Provider.GetRequiredService<AuditKeyRing>().CurrentAsync(CancellationToken.None);
        await using var accounts = CreateAccountsDb();
        accounts.AuditEpochs.Add(AuditEpoch.Start(9, DateTime.UtcNow, "KeyUnavailable", null, key));
        await accounts.SaveChangesAsync();
    }

    [Fact]
    public async Task A_new_epoch_does_not_hide_that_a_record_came_back()
    {
        var (_, _, ids) = await RemovedAsync();
        await StartEpochAsync();
        await RestoreAsync();

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
    }

    [Fact]
    public async Task A_look_changes_nothing_and_says_what_it_found()
    {
        var (_, _, ids) = await RemovedAsync();
        var entry = await EntryAsync();
        await RestoreAsync();
        File.Delete(IntentPath(entry.Id));
        var before = (await ContentAsync(), string.Join('\n', Directory.GetFiles(Executor.JournalFolder)), StoredFiles.Files.Count);

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, 0, 0), await Check.LookAsync(CancellationToken.None));

        Assert.Equal(before, (await ContentAsync(), string.Join('\n', Directory.GetFiles(Executor.JournalFolder)), StoredFiles.Files.Count));
        Assert.True((await TracesAsync(ids, MayNameIt)).Count > 20);
        Assert.Empty(await RowsOfTheCheckAsync());
        Assert.Empty(await AlertsAsync());
        Assert.True(Status.Last!.NeedsAttention);
    }

    [Fact]
    public async Task A_file_put_back_by_itself_is_deleted_again()
    {
        var (r, _, _) = await RemovedAsync();
        await RestoreFilesAsync();
        Assert.Single(RecordFiles.Files);

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);

        Assert.Empty(RecordFiles.Files);
        Assert.DoesNotContain(StoredFiles.Files.Keys, k => k.Contains(r.PhotoId.ToString("N"), StringComparison.Ordinal));
        Assert.Contains("\"files\":2", Assert.Single(await RowsOfTheCheckAsync()).Payload, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());
    }

    [Theory]
    [InlineData("accounts")]
    [InlineData("intent")]
    [InlineData("completion")]
    [InlineData("files")]
    public async Task One_home_is_enough_and_the_other_gets_its_copy_back(string lost)
    {
        var (_, _, ids) = await RemovedAsync();
        var entry = await EntryAsync();
        var files = Directory.GetFiles(Executor.JournalFolder).ToDictionary(f => f, File.ReadAllText);
        await RestoreAsync();
        if (lost == "accounts")
            await using (var accounts = CreateAccountsDb())
                await accounts.CourtOrderJournalEntries.ExecuteDeleteAsync();
        if (lost is "intent" or "files")
            File.Delete(IntentPath(entry.Id));
        if (lost is "completion" or "files")
            File.Delete(CompletionPath(entry.Id));

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        var again = await EntryAsync();
        Assert.Equal((entry.Id, entry.Content, entry.ContentSha256, entry.OrderId, entry.LineId), (again.Id, again.Content, again.ContentSha256, again.OrderId, again.LineId));
        Assert.Equal(entry.CompletedAtUtc!.Value, again.CompletedAtUtc!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(files.Keys.Order(), Directory.GetFiles(Executor.JournalFolder).Order());
    }

    [Fact]
    public async Task An_attempt_that_was_undone_proves_nothing()
    {
        var (r, orderId, _) = await RemovedAsync();
        var entry = await EntryAsync();
        await RestoreAsync();
        // As the attempt of a process that stopped before its commit leaves it: in both homes, complete in neither.
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, (DateTime?)null)
                .SetProperty(e => e.WrittenAtUtc, DateTime.UtcNow.AddHours(-1)));
        File.Delete(CompletionPath(entry.Id));
        var content = await ContentAsync();

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());

        Assert.Equal(content, await ContentAsync());
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        // The pass after a commit is what tells a person, and it does not say that nothing went: after a restore it cannot know.
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Contains(Executor.Said.Lines, l => l.Level == LogLevel.Warning && l.Message.Contains($"{entry.Id} of court order {orderId} was never completed", StringComparison.Ordinal));
    }

    private async Task AssertHeldAsync(Guid arrestId, Guid orderId)
    {
        Assert.True((await MarksOfAsync(arrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        // Its own author no longer sees it (nor is told that it exists); whoever carries orders out does.
        ActWith(NoExecutor);
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));
        ActWith(Clerk);
        Assert.NotNull(await Send(new GetArrestByIdQuery(arrestId)));
        var row = Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredRecordsHeld);
        Assert.Equal((Guid?)orderId, row.AggregateId);
        Assert.DoesNotContain(arrestId.ToString(), $"{row.Message}{row.Payload}", StringComparison.OrdinalIgnoreCase);
        Assert.Single(await AlertsAsync());
        Assert.True(Status.Last!.NeedsAttention);
    }

    [Theory]
    [InlineData("disposition")]
    [InlineData("format")]
    [InlineData("table")]
    [InlineData("store")]
    [InlineData("a table no removal deletes from")]
    [InlineData("a column that says nothing of what a row goes with")]
    [InlineData("no row")]
    [InlineData("not its own record")]
    [InlineData("no file")]
    [InlineData("a file outside the store")]
    [InlineData("a text named twice")]
    [InlineData("a text of who holds an item now, redacted")]
    public async Task An_entry_this_version_would_not_write_hides_its_record_and_deletes_nothing(string unknown)
    {
        var (r, orderId, ids) = await RemovedAsync();
        static JsonNode Text(string table, string column, string spans) => new JsonObject
        {
            ["table"] = table, ["column"] = column, ["id"] = "6b1c5f0e-3f0a-4c55-9d43-0f6a2a7f9b11", ["spans"] = spans, ["digest"] = new string('A', 64),
        };
        await RewriteAsync(
            json =>
            {
                var (rows, files) = (json["rows"]!, json["files"]!.AsArray());
                switch (unknown)
                {
                    case "table":
                        rows["TableOfALaterVersion"] = new JsonArray(Guid.NewGuid().ToString("D"));
                        break;
                    case "store":
                        files.Add(new JsonObject { ["store"] = "Tape", ["key"] = "1" });
                        break;
                    case "a table no removal deletes from":
                        rows["CourtOrders"] = new JsonArray(orderId.ToString("D"));
                        break;
                    case "a column that says nothing of what a row goes with":
                        rows["Arrests"]!.AsArray().Add($"AgencyId={AgencyA:D}");
                        break;
                    case "no row":
                        rows["Narratives"] = new JsonArray((JsonNode?)null);
                        break;
                    case "not its own record":
                        rows.AsObject().Remove("Arrests");
                        break;
                    case "no file":
                        files.Add(null);
                        break;
                    case "a file outside the store":
                        files.Add(new JsonObject { ["store"] = "RecordFile", ["key"] = "../../etc/passwd" });
                        break;
                    case "a text named twice":
                        json["texts"] = new JsonArray(Text("Narratives", "Content", "0:5"), Text("Narratives", "Content", ""));
                        break;
                    case "a text of who holds an item now, redacted":
                        json["texts"] = new JsonArray(Text("EvidenceItems", "HolderPartyPersonName", "0:5"));
                        break;
                }
            },
            unknown == "disposition" ? CourtOrders.Obliterate : null, unknown == "format" ? 7 : unknown.StartsWith("a text", StringComparison.Ordinal) ? 2 : null);
        // Nothing is back: there is nothing to hide.
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        await RestoreAsync();
        var there = (await TracesAsync(ids, MayNameIt)).Count;

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, 0), await CheckAsync());

        await AssertHeldAsync(r.ArrestId, orderId);
        Assert.True((await TracesAsync(ids, MayNameIt)).Count >= there);
        // Said once, however often it is asked.
        await CheckAsync();
        Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal(1, Assert.Single(await AlertsAsync()).Count);
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("of another entry")]
    [InlineData("without its beginning")]
    public async Task An_end_that_cannot_be_relied_on_hides_the_record_and_deletes_nothing(string end)
    {
        var (r, orderId, ids) = await RemovedAsync();
        var entry = await EntryAsync();
        // What an attempt that was undone leaves, but for a second file.
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, (DateTime?)null));
        if (end == "without its beginning")
            File.Delete(IntentPath(entry.Id));
        else
            await File.WriteAllTextAsync(CompletionPath(entry.Id),
                end == "unreadable" ? "{ \"id\"" : $"{{\"id\":\"{entry.Id}\",\"contentSha256\":\"{new string('0', 64)}\",\"completedAtUtc\":\"2026-12-01T00:00:00Z\"}}");
        await RestoreAsync();
        var there = (await TracesAsync(ids, MayNameIt)).Count;

        var report = await CheckAsync();

        Assert.Equal((0, 1, 1), (report.RemovedAgain, report.Unresolved, report.Held));
        Assert.True((await TracesAsync(ids, MayNameIt)).Count >= there);
        await AssertHeldAsync(r.ArrestId, orderId);
        // Nor does the check make the end good by writing it where it was missing.
        Assert.Null((await EntryAsync()).CompletedAtUtc);
        Assert.Equal(report, await CheckAsync());
    }

    [Theory]
    [InlineData("is another agency's")]
    [InlineData("was closed with nothing removed")]
    [InlineData("removed another record")]
    public async Task An_entry_the_register_contradicts_hides_the_record_and_deletes_nothing(string order)
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        await using (var db = CreateDb())
        {
            var orders = db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == orderId);
            await (order switch
            {
                "is another agency's" => orders.ExecuteUpdateAsync(s => s.SetProperty(o => o.AgencyId, AgencyB)),
                "was closed with nothing removed" => orders.ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, CourtOrders.NoRecords)),
                _ => orders.ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, CourtOrders.CarriedOut).SetProperty(o => o.CarriedOutAtUtc, DateTime.UtcNow)),
            });
            if (order == "removed another record")
                Assert.Equal(1, await db.Database.ExecuteSqlAsync($"UPDATE \"CourtOrderScopeLines\" SET \"RecordId\" = {Guid.NewGuid()}"));
        }
        var there = (await TracesAsync(ids, MayNameIt)).Count;

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, 0), await CheckAsync());

        Assert.True((await TracesAsync(ids, MayNameIt)).Count >= there);
        await AssertHeldAsync(r.ArrestId, orderId);
    }

    /// <summary>
    /// The court was told that the order could not be matched, and a corrected one opened it again and was carried out: a backup from
    /// between the two contradicts nothing.
    /// </summary>
    [Fact]
    public async Task An_order_that_could_not_be_matched_yet_when_the_backup_was_made_is_removed_again()
    {
        var (_, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        await using (var db = CreateDb())
            await db.CourtOrders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, CourtOrders.CannotIdentify));

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        // The order is as the backup has it, and somebody is told to enter what became of it.
        Assert.Equal(CourtOrders.CannotIdentify, (await GetAsync(orderId)).Status);
        Assert.Contains("not in the register", Assert.Single(await RowsOfTheCheckAsync()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entry_hides_no_record_of_another_agency()
    {
        var (r, orderId, _) = await RemovedAsync();
        await RestoreAsync();
        ActAs(UserB, AgencyB);
        var others = await CreateIncidentAsync();
        ActAs(UserA, AgencyA);
        await RewriteAsync(json => json["rows"]!["Incidents"] = new JsonArray(others.ToString("D"), "of a later version"));

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, 0), await CheckAsync());

        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(others));
        await AssertHeldAsync(r.ArrestId, orderId);
        Assert.Contains(Executor.Said.Lines, l => l.Level == LogLevel.Error && l.Message.Contains("names 1 records of another agency", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_file_that_cannot_be_read_keeps_no_other_entry_from_being_looked_at()
    {
        var (_, _, ids) = await RemovedAsync();
        await RestoreAsync();
        // A file that is listed and does not open.
        File.CreateSymbolicLink(IntentPath(Guid.NewGuid()), Path.Combine(Executor.JournalFolder, "nowhere"));

        Assert.Equal(new CourtOrderRestoreReport(2, 1, 0, 0, Damaged: 1), await CheckAsync());

        Assert.Empty(await TracesAsync(ids, MayNameIt));
    }

    [Fact]
    public async Task Copies_that_differ_are_believed_neither_and_what_either_names_is_hidden()
    {
        var (r, orderId, _) = await RemovedAsync();
        await RewriteAsync(json => json["rows"]!.AsObject().Remove("Arrests"), file: false);
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, Damaged: 1), await CheckAsync());

        Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(RecordRestrictions.HeldForCourtOrder));
        Assert.Equal((Guid?)orderId, Assert.Single(await RowsOfTheCheckAsync()).AggregateId);
    }

    [Theory]
    [InlineData("accounts")]
    [InlineData("intent")]
    [InlineData("completion")]
    public async Task A_damaged_copy_is_reported_and_the_sound_one_is_enough(string damaged)
    {
        var (_, _, ids) = await RemovedAsync();
        var entry = await EntryAsync();
        if (damaged == "accounts")
            await using (var accounts = CreateAccountsDb())
                await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.Content, "{}"));
        else
            await File.WriteAllTextAsync(damaged == "intent" ? IntentPath(entry.Id) : CompletionPath(entry.Id), "{ \"id\"");
        // Reported before anything has come back: the second home is what the next restore needs.
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, Damaged: 1), await CheckAsync());
        Assert.Single(await AlertsAsync());
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, Damaged: 1), await CheckAsync());

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.True(Status.Last!.NeedsAttention);
        // One alert, seen twice: the copy, and then the records.
        Assert.Equal(2, Assert.Single(await AlertsAsync()).Count);
    }

    [Fact]
    public async Task What_stands_in_the_way_is_kept_hidden_until_it_is_gone()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        // Taken in on the arrest between the backup and the first start after it: the journal knows nothing of a chain of custody.
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId),
            ("PropertyItemId", await PlantAsync("PropertyItems", ("RecordNumber", 7001L), ("Status", RecordStatus.Open))),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-7001"));

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
        await AssertHeldAsync(r.ArrestId, orderId);
        await DrainRefusalChecksAsync(); // the refused look at it waits there for a moment

        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().Where(i => i.Id == item).ExecuteDeleteAsync();
        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task One_line_that_is_blocked_does_not_keep_the_others()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-RST");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId),
            ("PropertyItemId", await PlantAsync("PropertyItems", ("RecordNumber", 7002L), ("Status", RecordStatus.Open))),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-7002"));

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 1, Unresolved: 1, Held: 1, 0), await CheckAsync());

        await using var db = CreateDb();
        Assert.Empty(await db.Citations.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));
        Assert.Null(await Send(new GetCitationByIdQuery(citation)));
        // The order is not done while one of its lines is not, and nobody is told to enter one that is there.
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        var again = Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);
        Assert.DoesNotContain("not in the register", again.Message, StringComparison.Ordinal);
        // Until then the next check has nothing to do on the one that went, and tells nobody that it did.
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
        Assert.Single(await RowsOfTheCheckAsync(), r => r.ActionType == IntegrityActions.RestoredRecordsRemoved);

        // With the last of them, it is.
        await db.EvidenceItems.IgnoreQueryFilters().ExecuteDeleteAsync();
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>What a line said of its record, and which copies of it left, is read before that record goes, in whichever part it goes.</summary>
    [Fact]
    public async Task An_order_removed_again_in_two_parts_keeps_its_copies_its_counts_and_which_record_was_restricted()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-SENS");
        await PrintedAsync(RecordOutputs.CitationForm, AuditSubjects.Citation, citation, "Harris County DA", 9001);
        await PrintedAsync(RecordOutputs.ArrestReport, AuditSubjects.Arrest, r.ArrestId, "Pasadena PD", 9002);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, citation, RestrictionCategories.Sensitive, "Officer involved."));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        BackUp();
        await CarryOutAsync(orderId);
        var counts = await CountsAsync(orderId);
        await RestoreAsync();
        await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Arrest), ("OwnerId", r.ArrestId),
            ("PropertyItemId", await PlantAsync("PropertyItems", ("RecordNumber", 7003L), ("Status", RecordStatus.Open))),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-7003"));
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 1, Unresolved: 1, Held: 1, 0), await CheckAsync());

        // The citation is gone and the arrest is not: both lines are there, and each copy once.
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        await AssertCopiesAsync(orderId, "Harris County DA", "Pasadena PD");
        await PrintedAsync(RecordOutputs.ArrestReport, AuditSubjects.Arrest, r.ArrestId, "Meanwhile", 9003);
        await using (var db = CreateDb())
            await db.EvidenceItems.IgnoreQueryFilters().ExecuteDeleteAsync();
        await AssertCopiesAsync(orderId, "Harris County DA", "Meanwhile", "Pasadena PD");

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 2, 0, 0, 0), await CheckAsync());

        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await AssertCopiesAsync(orderId, "Harris County DA", "Meanwhile", "Pasadena PD");
        // Counted with the part it went in, as when the order was carried out.
        Assert.Equal(counts.Where(c => c.Line == citation), (await CountsAsync(orderId)).Where(c => c.Line == citation));
        Assert.Contains(await CountsAsync(orderId), c => c is { Table: "Arrests", Cleared: 1 });
        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        Assert.Equal(r.ArrestId, Assert.Single((await GetAsync(orderId)).ScopeLines, l => l.Readable).RecordId);
        await AssertCopiesAsync(orderId, "Meanwhile", "Pasadena PD");
    }

    /// <summary>
    /// An order of an arrest and a citation, each printed for somebody outside, of which the check removed the citation again: evidence
    /// that the journal knows nothing of stands in the way of the arrest.
    /// </summary>
    /// <param name="beforeTheBackup">What else the backup is to hold.</param>
    private async Task<(Record Record, Guid Citation, Guid OrderId)> PartlyRemovedAgainAsync(Func<Record, Task>? beforeTheBackup = null)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-PART");
        await PrintedAsync(RecordOutputs.CitationForm, AuditSubjects.Citation, citation, "Harris County DA", 9001);
        await PrintedAsync(RecordOutputs.ArrestReport, AuditSubjects.Arrest, r.ArrestId, "Pasadena PD", 9002);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        if (beforeTheBackup is not null)
            await beforeTheBackup(r);
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await TakeEvidenceAsync(r.ArrestId);
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 1, Unresolved: 1, Held: 1, 0), await CheckAsync());
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        return (r, citation, orderId);
    }

    private async Task PrintedAsync(string output, string type, Guid id, string recipient, long number)
    {
        await using var db = CreateDb();
        db.RecordOutputs.Add(RecordOutput.Print(
            JurisdictionId, AgencyA, 2026, number, output, RecordOutputs.Pdf, type, id, null, [], recipient, UserA, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private async Task AssertCopiesAsync(Guid orderId, params string[] recipients) =>
        Assert.Equal(recipients, (await CopiesAsync(orderId)).Copies.Select(c => c.Recipient).Order());

    /// <summary>
    /// Each of these was accepted, and each ended the order wrongly: without the copies that left, as withdrawn with its records
    /// destroyed, or never, once the check had removed the rest of an order that was on hold.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_a_record_cannot_be_removed_again_the_order_is_left_to_the_system_which_finishes_it_with_every_copy(bool partGone)
    {
        var (arrestId, orderId) = await WaitingAsync(partGone);
        string[] copies = partGone ? ["Harris County DA", "Pasadena PD"] : ["Pasadena PD"];
        var order = await GetAsync(orderId);

        IBaseRequest[] steps =
        [
            new CarryOutCourtOrderCommand(orderId, Guid.Parse(order.ScopeVersion), Guid.Parse(order.Version)),
            .. order.ScopeLines.Select(l => new RemoveCourtOrderScopeLineCommand(orderId, null, l.Id)),
            new ReopenCourtOrderScopeCommand(orderId, null),
            new HoldCourtOrderCommand(orderId, null, CourtOrders.AppealPending),
            new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Reversed on appeal."),
            new PrintCourtOrderReturnPackageCommand(orderId),
        ];
        foreach (var step in steps)
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => SendAny(step));
            Assert.Equal("court-order.status", refused.Code);
            Assert.Contains("finishes the order by itself", refused.Message, StringComparison.Ordinal);
        }

        // Nor does a later check that can do no more write anything on it.
        await CheckAsync();
        Assert.Equal((order.Version, CourtOrders.Confirmed), ((await GetAsync(orderId)).Version, (await GetAsync(orderId)).Status));
        await AssertCopiesAsync(orderId, copies);

        await ClearTheWayAsync();
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(arrestId));
        await AssertCopiesAsync(orderId, copies);
    }

    /// <summary>An order that waits for its arrest to be removed again: with a citation that went, or alone.</summary>
    private async Task<(Guid ArrestId, Guid OrderId)> WaitingAsync(bool partGone, Func<Record, Task>? beforeTheBackup = null)
    {
        if (partGone)
        {
            var part = await PartlyRemovedAgainAsync(beforeTheBackup);
            return (part.Record.ArrestId, part.OrderId);
        }
        var alone = await NotRemovedAgainAsync(beforeTheBackup);
        return (alone.Record.ArrestId, alone.OrderId);
    }

    /// <summary>An order of one arrest, printed for somebody outside, that the check could not remove again.</summary>
    private async Task<(Record Record, Guid OrderId)> NotRemovedAgainAsync(Func<Record, Task>? beforeTheBackup = null)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await PrintedAsync(RecordOutputs.ArrestReport, AuditSubjects.Arrest, r.ArrestId, "Pasadena PD", 9002);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        if (beforeTheBackup is not null)
            await beforeTheBackup(r);
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await TakeEvidenceAsync(r.ArrestId);
        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
        return (r, orderId);
    }

    /// <summary>The backup can be from while the order was on hold: it was released since, or the order would not have been carried out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_that_was_on_hold_in_the_backup_is_finished_with_its_copies(bool blocked)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        await PrintedAsync(RecordOutputs.ArrestReport, AuditSubjects.Arrest, r.ArrestId, "Pasadena PD", 9002);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await Send(new HoldCourtOrderCommand(orderId, null, CourtOrders.AppealPending));
        BackUp();
        await Send(new ReleaseCourtOrderHoldCommand(orderId, null));
        await CarryOutAsync(orderId);
        await RestoreAsync();
        if (blocked)
        {
            await TakeEvidenceAsync(r.ArrestId);
            Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 0, Unresolved: 1, Held: 1, 0), await CheckAsync());
            Assert.Null((await GetAsync(orderId)).HoldReason);
            await ClearTheWayAsync();
        }

        Assert.Equal(new CourtOrderRestoreReport(1, RemovedAgain: 1, 0, 0, 0), await CheckAsync());

        Assert.Equal((CourtOrders.CarriedOut, (string?)null), ((await GetAsync(orderId)).Status, (await GetAsync(orderId)).HoldReason));
        await AssertCopiesAsync(orderId, "Pasadena PD");
    }

    /// <summary>
    /// The lines were removed as one. A part removed on the word of the entry that can be read would leave an order that neither the
    /// check nor a person can finish; whole, a person still can.
    /// </summary>
    [Fact]
    public async Task One_entry_that_is_not_understood_keeps_the_whole_order_which_a_person_can_still_carry_out()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-ODD");
        await PrintedAsync(RecordOutputs.CitationForm, AuditSubjects.Citation, citation, "Harris County DA", 9001);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        var line = (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == r.ArrestId).Id;
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.LineId == line).ExecuteUpdateAsync(s => s.SetProperty(e => e.Format, 99));

        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 0, Unresolved: 2, Held: 2, Damaged: 1), await CheckAsync());

        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(citation));
        await CarryOutAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await AssertCopiesAsync(orderId, "Harris County DA");

        // What was written then says of both lines what the old entry cannot: after the next restore the system does it.
        await RestoreAsync();
        Assert.Equal(new CourtOrderRestoreReport(4, RemovedAgain: 2, 0, 0, Damaged: 1), await CheckAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await AssertCopiesAsync(orderId, "Harris County DA");
    }

    /// <summary>Two orders that were both carried out name the arrest. The first takes it, and something stands in the way of the rest of the second.</summary>
    [Fact]
    public async Task An_order_of_which_a_part_went_with_another_order_is_not_said_to_be_finished_while_the_rest_waits()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-ODD");
        var first = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var second = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        BackUp();
        await CarryOutAsync(first);
        await RestoreAsync();
        await CarryOutAsync(second);
        await RestoreAsync();
        await TakeEvidenceAsync(citation, InvolvementOwnerTypes.Citation);

        Assert.Equal(new CourtOrderRestoreReport(3, RemovedAgain: 1, Unresolved: 1, Held: 1, 0), await CheckAsync());

        Assert.Equal((CourtOrders.CarriedOut, CourtOrders.Confirmed), ((await GetAsync(first)).Status, (await GetAsync(second)).Status));
        Assert.Single(await RowsOfTheCheckAsync(), a => a.AggregateId == second && a.Message.Contains("The order is not finished", StringComparison.Ordinal));
        Assert.DoesNotContain(await RowsOfTheCheckAsync(), a => a.AggregateId == second && a.Message.Contains("the order is finished", StringComparison.Ordinal));

        await ClearTheWayAsync();
        Assert.Equal(new CourtOrderRestoreReport(3, RemovedAgain: 2, 0, 0, 0), await CheckAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(second)).Status);
    }

    /// <summary>A rebuild that only puts the removal off leaves the order to the system all the same.</summary>
    [Fact]
    public async Task While_a_rebuild_puts_it_off_the_order_cannot_be_put_on_hold()
    {
        var (_, orderId, _) = await RemovedAsync();
        await RestoreAsync();
        using (CourtOrderRepeat.TryHoldRebuilds(JurisdictionId))
            await CheckAsync();

        Assert.Equal("court-order.status",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new HoldCourtOrderCommand(orderId, null, CourtOrders.AppealPending)))).Code);
        await CheckAsync();
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// Two orders can name one record. When the other one takes what this one waits for, nothing is back any more, and this one is done.
    /// It cannot be asked any more whether everyone could open that record, here one that somebody restricted meanwhile.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_whose_last_record_went_with_another_order_is_finished_and_that_record_stays_closed(bool partGone)
    {
        var other = Guid.Empty;
        var (arrestId, orderId) = await WaitingAsync(partGone, async r => other = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrestId, RestrictionCategories.Sensitive, "Officer involved."));
        await ClearTheWayAsync();
        await CarryOutAsync(other);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(other)).Status);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        var said = (await RowsOfTheCheckAsync()).Count;
        var nothingBack = new CourtOrderRestoreReport(partGone ? 3 : 2, RemovedAgain: 0, Unresolved: 0, Held: 0, 0);

        // A check that is put off has nothing to say of an order of which nothing is back.
        using (CourtOrderRepeat.TryHoldRebuilds(JurisdictionId))
            Assert.Equal(nothingBack, await CheckAsync());
        Assert.Equal(nothingBack, await CheckAsync());

        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await AssertCopiesAsync(orderId, partGone ? ["Harris County DA", "Pasadena PD"] : ["Pasadena PD"]);
        // Once: after that nothing is left to do for either order.
        await CheckAsync();
        Assert.Equal(said + 1, (await RowsOfTheCheckAsync()).Count);

        ActWith(Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet());
        Assert.DoesNotContain((await GetAsync(orderId)).ScopeLines, l => l.Readable && l.RecordId == arrestId);
        await AssertCopiesAsync(orderId, partGone ? ["Harris County DA"] : []);
    }

    /// <summary>What the order says each of its lines cleared, by the record of the line.</summary>
    private async Task<List<(Guid Line, string Table, int Found, int Cleared)>> CountsAsync(Guid orderId)
    {
        await using var db = CreateDb();
        var lines = (await db.CourtOrders.AsNoTracking().SingleAsync(o => o.Id == orderId)).ScopeLines.ToDictionary(l => l.Id, l => l.RecordId);
        return (await db.CourtOrderStoreCounts.AsNoTracking().Where(c => c.OrderId == orderId).ToListAsync())
            .Select(c => (lines[c.LineId], c.Store, c.Found, c.Cleared)).OrderBy(c => c.Store, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public async Task What_needed_a_persons_answer_the_first_time_does_not_keep_the_record_back()
    {
        var (r, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        // In the backup the report on the incident still had its text, a bystander's proposed update still waited, and so did the state's answer.
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, "Quillfeather ran."));
        var bystanders = await PlantAsync("NameProposedUpdates", ("NameId", r.WitnessId), ("JurisdictionId", JurisdictionId),
            ("ProposedByAgencyId", AgencyA), ("Status", NameProposedUpdateStatuses.Pending));
        var own = await PlantAsync("NameProposedUpdates", ("NameId", r.NameId), ("JurisdictionId", JurisdictionId),
            ("ProposedByAgencyId", AgencyA), ("Status", NameProposedUpdateStatuses.Pending));

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        await using var after = CreateDb();
        Assert.Equal([bystanders], await after.NameProposedUpdates.Where(p => p.Id == bystanders || p.Id == own).Select(p => p.Id).ToListAsync());
        Assert.Contains("somebody has to read it", Assert.Single(await RowsOfTheCheckAsync()).Message, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    [Fact]
    public async Task A_bystanders_proposed_update_that_waits_is_left_and_somebody_is_told()
    {
        var (r, _, _) = await RemovedAsync();
        await RestoreAsync();
        await PlantAsync("NameProposedUpdates", ("NameId", r.WitnessId), ("JurisdictionId", JurisdictionId),
            ("ProposedByAgencyId", AgencyA), ("Status", NameProposedUpdateStatuses.Pending));

        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());

        Assert.Contains("a proposed update waiting", Assert.Single(await RowsOfTheCheckAsync()).Message, StringComparison.Ordinal);
    }

    /// <summary>A request that ran while the records were removed again can have written about them, as one can the first time.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_running_request_wrote_about_the_record_meanwhile_is_swept_later(bool theBackupHasTheOrder)
    {
        var r = await ArrestWithEverythingAsync();
        if (!theBackupHasTheOrder)
            BackUp();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        if (theBackupHasTheOrder)
            BackUp();
        await CarryOutAsync(orderId);
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, DateTime.UtcNow.AddDays(-3)));
        await RestoreAsync();
        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        await PlantAsync("NameAliases", ("NameId", r.OtherNameId), ("JurisdictionId", JurisdictionId), ("LastOrBusinessName", "Straggler"),
            ("SourceOwnerType", InvolvementOwnerTypes.Arrest), ("SourceOwnerId", r.ArrestId));

        // Too soon: such a request could be running still.
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.NotEmpty(await TracesAsync([r.ArrestId], MayNameIt));

        AfterCommit.RemovedAgain(orderId, [], [], [], DateTime.UtcNow - CourtOrderAfterCommit.SweepAgainAfter);
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Empty(await TracesAsync([r.ArrestId, "Straggler"], MayNameIt));
    }

    /// <summary>The process stopped after the commit, or a store failed: the files were never gone, so no backup brought them back.</summary>
    [Fact]
    public async Task Files_that_still_wait_to_be_deleted_are_not_said_to_be_back()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        RecordFiles.FailDelete = _ => new IOException("The disk is read-only.");
        await CarryOutAsync(orderId);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
        Assert.NotEmpty(RecordFiles.Files);

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.NotEmpty(RecordFiles.Files);

        // The check at the next start works them off as what they are.
        RecordFiles.FailDelete = null;
        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0), await CheckAsync());
        Assert.Empty(RecordFiles.Files);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Empty(await RowsOfTheCheckAsync());
        Assert.Empty(await AlertsAsync());
    }

    [Fact]
    public async Task A_file_that_cannot_be_deleted_keeps_everything_and_the_next_check_tries_again()
    {
        var (r, _, ids) = await RemovedAsync();
        await RestoreAsync();
        RecordFiles.FailDelete = key => new IOException($"Access to the path '/data/files/{key}' is denied.");

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 1, 1, 0), await CheckAsync());
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));
        // The log says that a store failed, and beside the order nothing of which file.
        Assert.Contains(Executor.Said.Lines, l => l.Message.Contains("The RecordFile file store failed (IOException", StringComparison.Ordinal));
        Assert.DoesNotContain(Executor.Said.Lines, l => RecordFiles.Files.Keys.Any(key => l.Message.Contains(key, StringComparison.Ordinal)));

        RecordFiles.FailDelete = null;
        Assert.Equal(new CourtOrderRestoreReport(1, 1, 0, 0, 0), await CheckAsync());
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Empty(RecordFiles.Files);
    }

    [Fact]
    public async Task A_file_alone_that_cannot_be_deleted_is_told_although_there_is_no_record_to_hide()
    {
        await RemovedAsync();
        await RestoreFilesAsync();
        RecordFiles.FailDelete = _ => new IOException("The disk is read-only.");

        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 0, 0), await CheckAsync());
        Assert.Equal(new CourtOrderRestoreReport(1, 0, Unresolved: 1, Held: 0, 0), await CheckAsync());

        var alert = Assert.Single(await AlertsAsync());
        Assert.Equal(1, alert.Count);
        Assert.Contains("there is no whole record to hide", alert.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_that_cannot_be_looked_for_keeps_no_other_order_back()
    {
        var (_, _, ids) = await RemovedAsync();
        var second = await ArrestAsync("AR-26-RS2", "Thistledown", "Perrin", new DateTime(1987, 3, 2));
        await WithoutTextAsync(second.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, second.ArrestId));
        await using (var db = CreateDb())
            Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == second.ArrestId));
        BackUpRecords();
        await CarryOutAsync(orderId);
        await RestoreAsync(files: false);
        RecordFiles.FailOpen = _ => new IOException("The disk does not answer.");

        // The first order's files cannot be looked for, and none of its rows came back: it is not known to be gone.
        Assert.Equal(new CourtOrderRestoreReport(2, RemovedAgain: 1, Unresolved: 1, Held: 0, 0), await CheckAsync());

        await using (var db = CreateDb())
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == second.ArrestId));
        Assert.Empty(await TracesAsync(ids, MayNameIt));

        RecordFiles.FailOpen = null;
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());
    }

    [Fact]
    public async Task A_record_merged_into_the_removed_one_in_the_backup_is_not_taken_with_it()
    {
        var name = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        var other = await CreateNameAsync("Quilfeather", "Marlow", new DateTime(1990, 4, 12));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, name));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await using (var db = CreateDb())
            await db.Names.IgnoreQueryFilters().Where(n => n.Id == other).ExecuteUpdateAsync(s => s.SetProperty(n => n.MergedIntoNameId, name));

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 1, 1, 0), await CheckAsync());

        await using var after = CreateDb();
        Assert.Equal(2, await after.Names.IgnoreQueryFilters().CountAsync(n => n.Id == name || n.Id == other));
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(name));
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(other));
    }

    [Fact]
    public async Task An_order_carried_out_a_second_time_by_hand_after_a_restore_is_still_checked()
    {
        var (_, orderId, ids) = await RemovedAsync();
        await RestoreAsync();
        await CarryOutAsync(orderId); // before any check ran
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, 1, 0, 0, 0), await CheckAsync());

        Assert.Empty(await TracesAsync(ids, MayNameIt));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    [Fact]
    public async Task A_running_rebuild_puts_it_off_with_the_record_hidden()
    {
        var (r, _, ids) = await RemovedAsync();
        await RestoreAsync();
        using (CourtOrderRepeat.TryHoldRebuilds(JurisdictionId))
        {
            Assert.Null(CourtOrderRepeat.TryHoldRebuilds(JurisdictionId));
            Assert.Equal(new CourtOrderRestoreReport(1, 0, 1, 1, 0), await CheckAsync());
        }
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));

        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
    }
}

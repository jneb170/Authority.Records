using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Carrying out a court order that takes whole records away (roadmap 1.20 PR 4b): what goes, what stays, and that the journal,
/// the counts and the files say so.
/// </summary>
public sealed class CourtOrderExecutorTests : CourtOrderExecutorHarness
{
    [Fact]
    public async Task A_removed_arrest_leaves_nothing_behind_anywhere_in_the_database_and_nothing_brings_it_back()
    {
        var r = await ArrestWithEverythingAsync();
        var ids = await IdsOfAsync(r.ArrestId);
        // What only the arrest said: its number, its text, what the indices learned from it.
        object[] said = [.. ids, "AR-26-ALL", "behind the shed", "Wexcombe", "Harbour", "Feather, left wrist"];
        var before = await TracesAsync(said, MayNameIt);
        Assert.True(before.Count > 20, "The arrest should be named in many places before it goes: " + string.Join(", ", before));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        Assert.Empty(await TracesAsync(said, MayNameIt));

        // A late delivery and a rebuild of the read models read only what is left.
        await DeliverOutboxAsync();
        await Send(new RebuildReadModelsCommand());
        Assert.Empty(await TracesAsync(said, MayNameIt));
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [Fact]
    public async Task What_the_arrest_touched_stays_and_no_longer_shows_it()
    {
        var r = await ArrestWithEverythingAsync();
        await using (var db = CreateDb())
        {
            Assert.Equal(1, (await db.IncidentReadModels.SingleAsync(i => i.Id == r.IncidentId)).ArrestCount);
            Assert.Equal(2, await db.Mugshots.CountAsync());
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(0, (await after.IncidentReadModels.SingleAsync(i => i.Id == r.IncidentId)).ArrestCount);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        // The two people, the witness and the vehicle are entries of the index: theirs is what no arrest told.
        Assert.Equal(3, await after.Names.CountAsync(n => n.Id == r.NameId || n.Id == r.OtherNameId || n.Id == r.WitnessId));
        Assert.Equal(["Harbin"], await after.Set<NameAlias>().Select(a => a.LastOrBusinessName).ToListAsync());
        var vehicle = await after.Vehicles.SingleAsync(v => v.Id == r.VehicleId);
        Assert.Equal((null, null), (vehicle.CreatedFromOwnerId, vehicle.CreatedFromOwnerType));
        // The photo the arrest did not bring is the person's still, in the index, on disk and as the one shown.
        Assert.Equal([r.KeptPhotoId], await after.Mugshots.Select(m => m.Id).ToListAsync());
        Assert.Single(StoredFiles.Files);
        Assert.Contains(r.KeptPhotoId.ToString("N"), Assert.Single(StoredFiles.Files.Keys), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(RecordFiles.Files);
    }

    /// <summary>
    /// The duplicate queue and the merges say on what two names were matched, and nothing says any more that it was a detail of the arrest
    /// (3.3 D18). A pair that only such a detail made goes with it, also one of the name that a merge had moved it to; the others stay, by what is left.
    /// </summary>
    [Fact]
    public async Task What_the_names_were_matched_on_goes_with_the_detail_the_order_removed()
    {
        var r = await ArrestWithEverythingAsync();
        var matched = await MatchedByTheArrestAsync(r);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId); // why the names were merged

        await CarryOutAsync(orderId);

        await AssertMatchedOnWhatIsLeftAsync(matched);
        // The next scan finds nothing else, and the merge can still be undone.
        await RunNameDuplicateScanAsync();
        await AssertMatchedOnWhatIsLeftAsync(matched);
        await Send(new UnmergeNameCommand(matched.Merge, "Two people after all."));
        await RunNameDuplicateScanAsync();
        await AssertMatchedOnWhatIsLeftAsync(matched);
    }

    [Fact]
    public async Task The_order_keeps_counts_and_the_copies_that_left_and_the_only_event_is_its_own()
    {
        var r = await ArrestWithEverythingAsync();
        await Send(new Modules.Records.Application.Printing.Reports.PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await using (var db = CreateDb())
        {
            // Roadmap 4.4: what the home page told the officer of the arrest and of its report, and what two users keep on their to-do lists.
            WorkNotice Told(string type, Guid id) => new(JurisdictionId, AgencyA, UserA, WorkNoticeKinds.Approved, type, id, id, UserB, DateTime.UtcNow);
            db.WorkNotices.AddRange(Told(PinnedRecordTypes.Arrest, r.ArrestId), Told(PinnedRecordTypes.Incident, r.IncidentId));
            db.OwnToDos.AddRange(
                new OwnToDo(JurisdictionId, AgencyA, UserA, "Call Quillfeather's sister back", DateTime.UtcNow),
                new OwnToDo(JurisdictionId, AgencyA, UserB, "Return the radio", DateTime.UtcNow),
                new OwnToDo(JurisdictionId, AgencyB, UserB, "Not this agency's", DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await DeliverOutboxAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        HashSet<Guid> already;
        await using (var db = CreateDb())
            already = [.. await db.OutboxMessages.Select(m => m.Id).ToListAsync()];

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        var events = await after.OutboxMessages.Where(m => !already.Contains(m.Id)).ToListAsync();
        Assert.Equal(["CourtOrderCarriedOutDomainEvent", "CourtOrderStatusChangedDomainEvent"],
            events.Select(e => e.Type.Split(',')[0].Split('.')[^1]).Order(StringComparer.Ordinal));
        Assert.All(events, e => Assert.Equal(orderId, e.AggregateId));
        var line = Assert.Single((await after.CourtOrders.SingleAsync(o => o.Id == orderId)).ScopeLines);
        Assert.NotNull(line.DoneAtUtc);

        var counts = (await after.CourtOrderStoreCounts.Where(c => c.OrderId == orderId).ToListAsync()).ToDictionary(c => c.Store);
        Assert.All(counts.Values, c => Assert.Equal(line.Id, c.LineId));
        Assert.Equal((1, 1), (counts["Arrests"].Found, counts["Arrests"].Cleared));
        Assert.Equal((2, 2), (counts["NameAliases"].Found, counts["NameAliases"].Cleared));
        Assert.Equal((1, 1), (counts["RecordOutputs"].Found, counts["RecordOutputs"].Cleared));
        // The notice goes with the arrest. The to-do lists are their writers' own: nobody reads them for the order, and it says how many there are.
        Assert.Equal((1, 1), (counts["WorkNotices"].Found, counts["WorkNotices"].Cleared));
        Assert.Equal([r.IncidentId], await after.WorkNotices.IgnoreQueryFilters().Select(n => n.RecordId).ToListAsync());
        Assert.Equal((2, 0), (counts["OwnToDos"].Found, counts["OwnToDos"].Cleared));
        Assert.Equal(3, await after.OwnToDos.IgnoreQueryFilters().CountAsync());
        // The trail's entries stay without what they said of the arrest.
        Assert.True(counts["AuditTrailEntries"].Found > 0);
        Assert.Equal(counts["AuditTrailEntries"].Found, counts["AuditTrailEntries"].Cleared);

        // The output's own row went with the arrest; the order says where the copy is.
        var copy = Assert.Single((await CopiesAsync(orderId)).Copies);
        Assert.Equal((CourtOrders.PrintedCopy, "Harris County DA"), (copy.Kind, copy.Recipient));
        Assert.Empty(await after.CourtOrderPendingFiles.ToListAsync());
    }

    [Fact]
    public async Task The_journal_holds_what_went_in_both_its_homes_before_the_commit_and_is_completed_after_it()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var files = RecordFiles.Files.Count + StoredFiles.Files.Count;
        var filesAtIntent = -1;
        Executor.AfterIntent = _ => filesAtIntent = RecordFiles.Files.Count + StoredFiles.Files.Count;

        await CarryOutAsync(orderId);

        // No file goes before the commit: a rollback could not bring it back.
        Assert.Equal(files, filesAtIntent);
        await using var accounts = CreateAccountsDb();
        var entry = await accounts.CourtOrderJournalEntries.SingleAsync();
        Assert.Equal((JurisdictionId, AgencyA, orderId, CourtOrders.Remove), (entry.JurisdictionId, entry.AgencyId, entry.OrderId, entry.Disposition));
        Assert.NotNull(entry.CompletedAtUtc);
        await using var db = CreateDb();
        Assert.Equal(Assert.Single((await db.CourtOrders.SingleAsync(o => o.Id == orderId)).ScopeLines).JournalEntryId, entry.Id);

        var content = JsonSerializer.Deserialize<CourtOrderJournalContent>(entry.Content, JsonSerializerOptions.Web)!;
        Assert.Equal((CourtOrders.ArrestRecord, r.ArrestId), (content.RecordType, content.RecordId));
        Assert.Equal([r.ArrestId.ToString("D")], content.Rows["Arrests"]);
        Assert.Equal([r.PhotoId.ToString("D")], content.Rows["Mugshots"]);
        Assert.Contains(content.Emptied, e => e.Table == "Vehicles" && e.Column == "CreatedFromOwnerId" && e.Ids.Contains(r.VehicleId.ToString("D")));
        Assert.Equal([CourtOrderPendingFile.MugshotStore, CourtOrderPendingFile.RecordFileStore], content.Files.Select(f => f.Store).Order(StringComparer.Ordinal));
        // Ids and file keys only: the journal outlives the records, and never says who or what they were (D29).
        Assert.All(Typed.Append("Marlowe").Append("AR-26-ALL").Append("shed"), t => Assert.DoesNotContain(t, entry.Content, StringComparison.OrdinalIgnoreCase));

        Assert.Equal([$"{entry.Id:D}.complete.json", $"{entry.Id:D}.intent.json"],
            Directory.GetFiles(Executor.JournalFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        // Record ids are criminal justice information: the files are the application's alone, whatever the folder allows.
        if (!OperatingSystem.IsWindows())
            Assert.All(Directory.GetFiles(Executor.JournalFolder), f => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f)));
        using var intent = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Executor.JournalFolder, $"{entry.Id:D}.intent.json")));
        Assert.Equal(entry.Content, intent.RootElement.GetProperty("content").GetString());
        Assert.Equal(entry.ContentSha256, intent.RootElement.GetProperty("contentSha256").GetString());
    }

    [Fact]
    public async Task Nothing_is_deleted_when_the_journal_cannot_be_written()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Executor.JournalFails = new IOException("No space left on device");

        Assert.Equal("court-order.journal", (await RefusedAsync(orderId)).Code);
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Equal(3, RecordFiles.Files.Count + StoredFiles.Files.Count);
        await using (var accounts = CreateAccountsDb())
            Assert.Empty(await accounts.CourtOrderJournalEntries.ToListAsync());
        await using (var db = CreateDb())
        {
            // The trail has the attempt, as one that changed nothing: the order's own change row was rolled back with the rest.
            var attempt = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.RequestName == nameof(CarryOutCourtOrderCommand));
            Assert.Equal((orderId, AuditOutcomes.Rejected), (attempt.AggregateId, attempt.Outcome));
            Assert.DoesNotContain(AuditMessages.ChangesCommitted, attempt.Message, StringComparison.Ordinal);
            Assert.False(await db.AuditLogReadModels.AnyAsync(a => a.AggregateId == orderId && a.ActionType == "CarriedOut"));
        }

        // With the disk back, the same order is carried out.
        Executor.JournalFails = null;
        await CarryOutAsync(orderId);
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        await using var trail = CreateDb();
        Assert.Equal(1, await trail.AuditLogReadModels.CountAsync(a => a.AggregateId == orderId && a.ActionType == "CarriedOut"));
    }

    [Fact]
    public async Task An_intent_whose_commit_never_came_is_reported_and_never_acted_on()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var lineId = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;
        // As a process that stopped between the journal and the commit leaves it: everything named, nothing deleted.
        await using (var accounts = CreateAccountsDb())
        {
            accounts.CourtOrderJournalEntries.Add(new CourtOrderJournalEntry(Guid.NewGuid(), JurisdictionId, AgencyA, orderId, lineId, CourtOrders.Remove, 1,
                new CourtOrderJournalContent(CourtOrders.ArrestRecord, r.ArrestId,
                    new Dictionary<string, IReadOnlyList<string>> { ["Arrests"] = [r.ArrestId.ToString("D")] }, [],
                    [new CourtOrderJournalFile(CourtOrderPendingFile.MugshotStore, StoredFiles.Files.Keys.First())]),
                DateTime.UtcNow.AddHours(-2)));
            await accounts.SaveChangesAsync();
        }
        var before = await ContentAsync();
        var files = StoredFiles.Files.Count;

        await AfterCommit.RunAsync(null, CancellationToken.None);
        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Equal(before, await ContentAsync());
        Assert.Equal(files, StoredFiles.Files.Count);
        Assert.Single(Executor.Said.Lines, l => l.Level == Microsoft.Extensions.Logging.LogLevel.Warning && l.Message.Contains(orderId.ToString("D"), StringComparison.Ordinal));
        await using var still = CreateAccountsDb();
        Assert.Null((await still.CourtOrderJournalEntries.SingleAsync()).CompletedAtUtc);

        // The order can still be carried out, and the stopped attempt stays what it is.
        await CarryOutAsync(orderId);
        await using var both = CreateAccountsDb();
        Assert.Equal(1, await both.CourtOrderJournalEntries.CountAsync(e => e.CompletedAtUtc != null));
        Assert.Equal(1, await both.CourtOrderJournalEntries.CountAsync(e => e.CompletedAtUtc == null));
    }
}

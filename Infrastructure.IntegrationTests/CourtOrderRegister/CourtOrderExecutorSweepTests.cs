using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What a request that was already running writes about a record while an order takes it (roadmap 1.20 PR 4b, D31): the pass after
/// the commit clears it, the files too, looks once more when no such request can be left, and never acts on what this database
/// does not say was carried out.
/// </summary>
public sealed class CourtOrderExecutorSweepTests : CourtOrderExecutorHarness
{
    /// <summary>As if the order had been carried out this long ago; null for one whose pass after the commit never ran.</summary>
    private async Task CompletedAsync(Guid orderId, TimeSpan? ago)
    {
        await using var accounts = CreateAccountsDb();
        await accounts.CourtOrderJournalEntries.Where(e => e.OrderId == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, ago is { } a ? DateTime.UtcNow - a : (DateTime?)null));
    }

    private static TimeSpan Due => CourtOrderAfterCommit.SweepAgainAfter + TimeSpan.FromMinutes(1);

    private async Task<string> StoreRecordFileAsync()
    {
        var key = $"{Guid.NewGuid():N}.jpg";
        await RecordFiles.PutAsync(key, new MemoryStream([1, 2, 3]), CancellationToken.None);
        return key;
    }

    [Fact]
    public async Task A_row_written_about_the_record_while_it_went_is_swept_and_nothing_else_is()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        // As a request already past its checks leaves them: no foreign key ties a source or an owner to the arrest.
        await PlantAsync("NameAliases", ("NameId", r.OtherNameId), ("JurisdictionId", JurisdictionId), ("LastOrBusinessName", "Straggler"),
            ("SourceOwnerType", InvolvementOwnerTypes.Arrest), ("SourceOwnerId", r.ArrestId));
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, (DateTime?)null));
        await AfterCommit.RunAsync(null, CancellationToken.None);

        await using var after = CreateDb();
        Assert.Equal(["Harbin"], await after.Set<NameAlias>().Select(a => a.LastOrBusinessName).ToListAsync());
        await using var done = CreateAccountsDb();
        Assert.NotNull((await done.CourtOrderJournalEntries.SingleAsync()).CompletedAtUtc);
    }

    [Fact]
    public async Task What_was_written_late_goes_with_its_text_its_photograph_and_its_files_on_the_second_look()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        const string arrest = InvolvementOwnerTypes.Arrest;
        var file = await StoreRecordFileAsync();
        await PlantAsync("Attachments", ("JurisdictionId", JurisdictionId), ("AgencyId", AgencyA), ("OwnerType", arrest), ("OwnerId", r.ArrestId), ("StorageKey", file));
        var narrative = await PlantAsync("Narratives", ("JurisdictionId", JurisdictionId), ("AgencyId", AgencyA), ("Content", "Straggler was seen."));
        await PlantAsync("NarrativeLinks", ("JurisdictionId", JurisdictionId), ("OwnerType", arrest), ("OwnerId", r.ArrestId), ("NarrativeId", narrative));
        var photo = await PlantAsync("Mugshots", ("JurisdictionId", JurisdictionId), ("AgencyId", AgencyA), ("StoragePath", "late/straggler.jpg"));
        await PlantAsync("MugshotLinks", ("JurisdictionId", JurisdictionId), ("OwnerType", MugshotOwnerTypes.Arrest), ("OwnerId", r.ArrestId), ("MugshotId", photo));
        StoredFiles.Files["late/straggler.jpg"] = [4, 5, 6];
        // A list row of the arrest, written again from what was read before it went: its id is the arrest's own.
        await PlantAsync("ArrestReadModels", ("Id", r.ArrestId));
        await using (var db = CreateDb())
            await db.Vehicles.Where(v => v.Id == r.VehicleId).ExecuteUpdateAsync(s => s
                .SetProperty(v => v.CreatedFromOwnerType, arrest).SetProperty(v => v.CreatedFromOwnerId, r.ArrestId));

        // Too soon for the second look: such a request could be running still.
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.NotEmpty(await TracesAsync([r.ArrestId], MayNameIt));

        await CompletedAsync(orderId, Due);
        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Empty(await TracesAsync([r.ArrestId, narrative, photo, "Straggler", file], MayNameIt));
        Assert.Empty(RecordFiles.Files);
        Assert.Contains(r.KeptPhotoId.ToString("N"), Assert.Single(StoredFiles.Files.Keys), StringComparison.OrdinalIgnoreCase);
        await using var after = CreateDb();
        Assert.Empty(await after.CourtOrderPendingFiles.ToListAsync());
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        Assert.Equal(1, await after.Vehicles.CountAsync(v => v.Id == r.VehicleId && v.CreatedFromOwnerId == null && v.CreatedFromOwnerType == null));
        Assert.DoesNotContain(Executor.Said.Lines, l => l.Level == LogLevel.Error);
    }

    [Fact]
    public async Task It_goes_on_looking_while_a_month_is_being_prepared_for_the_state()
    {
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        var month = await PlantAsync("NibrsSubmissions", ("Status", NibrsSubmissionStatus.Preparing), ("ReportingYear", 2026));
        await CompletedAsync(orderId, Due);
        await AfterCommit.RunAsync(null, CancellationToken.None); // the second look, which would have been the last

        await PlantAsync("ArrestReadModels", ("Id", r.ArrestId));
        await using (var db = CreateDb())
            await db.NibrsSubmissions.IgnoreQueryFilters().Where(s => s.Id == month)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, NibrsSubmissionStatus.Failed));
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.Empty(await TracesAsync([r.ArrestId], MayNameIt));

        // Nothing is being prepared any more: that was the last look.
        await PlantAsync("ArrestReadModels", ("Id", r.ArrestId));
        await AfterCommit.RunAsync(null, CancellationToken.None);
        Assert.NotEmpty(await TracesAsync([r.ArrestId], MayNameIt));
    }

    [Fact]
    public async Task What_no_rule_can_put_right_is_reported_and_left_for_a_person()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var other = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var theirs = await CitationAsync(other, "CT-26-OTHER");
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.NameId));
        await CarryOutAsync(orderId);
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("UPDATE \"CitationNameSnapshots\" SET \"SourceNameId\" = {0} WHERE \"CitationId\" = {1}", r.NameId, theirs);
        await CompletedAsync(orderId, Due);
        var before = await ContentAsync();

        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Equal(before, await ContentAsync());
        var said = Assert.Single(Executor.Said.Lines, l => l.Level == LogLevel.Error).Message;
        Assert.Contains(orderId.ToString("D"), said, StringComparison.Ordinal);
        Assert.All((Guid[])[r.NameId, r.ArrestId, theirs], id => Assert.DoesNotContain(id.ToString("D"), said, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_order_that_cannot_be_finished_does_not_hold_up_another()
    {
        var one = await ArrestWithEverythingAsync();
        var two = await ArrestAsync("AR-26-TWO", "Fennimore", "Fenn");
        await WithoutTextAsync(two.IncidentId);
        await AddFileAsync(AttachmentOwnerTypes.Arrest, two.ArrestId);
        var first = await ConfirmedAsync((CourtOrders.ArrestRecord, one.ArrestId));
        var second = await ConfirmedAsync((CourtOrders.ArrestRecord, two.ArrestId));
        RecordFiles.FailDelete = _ => new IOException("The disk is read-only.");
        await CarryOutAsync(first);
        await CarryOutAsync(second);
        RecordFiles.FailDelete = null;
        await CompletedAsync(first, null);
        await CompletedAsync(second, null);
        // What the first one's journal says cannot be read back.
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.OrderId == first).ExecuteUpdateAsync(s => s.SetProperty(e => e.Content, "not a journal"));
        await PlantAsync("NameAliases", ("NameId", two.NameId), ("JurisdictionId", JurisdictionId), ("LastOrBusinessName", "Straggler"),
            ("SourceOwnerType", InvolvementOwnerTypes.Arrest), ("SourceOwnerId", two.ArrestId));

        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Empty(await TracesAsync(["Straggler", two.ArrestId], [.. MayNameIt, "CourtOrderSetAsides"]));
        Assert.Contains(Executor.Said.Lines, l => l.Level == LogLevel.Error && l.Message.Contains(first.ToString("D"), StringComparison.Ordinal));
        // Both orders' files went, and both are carried out: only the look for late rows is still to do for the first.
        Assert.Empty(RecordFiles.Files);
        Assert.All([(await GetAsync(first)).Status, (await GetAsync(second)).Status], s => Assert.Equal(CourtOrders.CarriedOut, s));
    }

    [Fact]
    public async Task A_journal_this_database_knows_nothing_of_deletes_nothing()
    {
        // As a restore to before the order leaves it (A4): the accounts say it was carried out, the records are there again.
        var r = await ArrestWithEverythingAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var lineId = Assert.Single((await GetAsync(orderId)).ScopeLines).Id;
        await using (var accounts = CreateAccountsDb())
        {
            var entry = new CourtOrderJournalEntry(Guid.NewGuid(), JurisdictionId, AgencyA, orderId, lineId, CourtOrders.Remove, 1,
                new CourtOrderJournalContent(CourtOrders.ArrestRecord, r.ArrestId,
                    new Dictionary<string, IReadOnlyList<string>> { ["Arrests"] = [r.ArrestId.ToString("D")] }, [], []),
                DateTime.UtcNow.AddHours(-1));
            entry.Complete(DateTime.UtcNow - Due);
            accounts.CourtOrderJournalEntries.Add(entry);
            await accounts.SaveChangesAsync();
        }
        var before = await ContentAsync();

        await AfterCommit.RunAsync(null, CancellationToken.None);

        Assert.Equal(before, await ContentAsync());
        Assert.Equal(3, RecordFiles.Files.Count + StoredFiles.Files.Count);
    }
}

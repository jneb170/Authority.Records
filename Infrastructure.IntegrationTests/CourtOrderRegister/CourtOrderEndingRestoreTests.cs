using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The carried-out journal says that an order ended and the register forgot its person (roadmap 1.20 PR 10b; 3.3, D28, D29), and the check after a restore ends
/// it again: a backup has the order whole.
/// </summary>
public sealed class CourtOrderEndingRestoreTests : CourtOrderEndingHarness
{
    private async Task<List<CourtOrderJournalEntry>> NotesAsync() => (await JournalAsync()).Where(e => e.Disposition == CourtOrderJournalEntry.Reduced).ToList();

    private async Task<CourtOrderJournalEntry> NoteOfAsync(Guid orderId) => (await NotesAsync()).Single(e => e.OrderId == orderId);

    private static CourtOrderJournalReduction Said(CourtOrderJournalEntry note) =>
        JsonSerializer.Deserialize<CourtOrderJournalContent>(note.Content, CourtOrderJournalFileStore.Json)!.Reduction!;

    private async Task<bool?> WasCarriedOutAsync(Guid orderId)
    {
        await using var scope = Provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICourtOrderExecutor>().WasCarriedOutAsync(orderId, CancellationToken.None);
    }

    // ---- The journal's note ----

    [Fact]
    public async Task The_journal_says_that_a_verified_order_ended_and_nothing_of_whom_it_was_about()
    {
        AsCustodian();
        var orderId = await DestroyedAsync((await QuietArrestAsync("AR-26-EN1")).ArrestId);
        Assert.Empty(await NotesAsync());
        var whole = await OrderInDbAsync(orderId);
        await EndAsync(orderId);

        var note = await NoteOfAsync(orderId);
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((order.ReductionJournalEntryId, orderId, order.JurisdictionId, AgencyA, CourtOrderJournalEntry.FormatOfReduction),
            (note.Id, note.LineId, note.JurisdictionId, note.AgencyId, note.Format));
        Assert.NotNull(note.CompletedAtUtc);
        Assert.True(File.Exists(IntentPath(note.Id)) && File.Exists(CompletionPath(note.Id)));

        var said = Said(note);
        Assert.Equal((order.Year, order.Number, order.KindCode, CourtOrders.Verified, order.ClosedAtUtc!.Value, UserA, false, order.ReceivedOn),
            (said.Year, said.Number, said.KindCode, said.Status, said.EndedAtUtc, said.EndedByUserId, said.KeptCourtReference, said.ReceivedOn));
        Assert.Equal(order.Letters.Select(l => new CourtOrderJournalLetter(l.Kind, l.SentOn, l.Method, false)).OrderBy(l => l.Kind, StringComparer.Ordinal), said.Letters);
        Assert.NotEmpty(said.Letters);
        var file = await File.ReadAllTextAsync(IntentPath(note.Id));
        foreach (var gone in new[] { whole.SubjectName, whole.Court!, whole.CauseNumber! })
        {
            Assert.DoesNotContain(gone, note.Content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(gone, file, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Of_an_order_that_found_no_records_the_note_says_who_ended_it_and_it_does_not_count_as_carried_out()
    {
        AsCustodian();
        var sealing = await ClosedAsync(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.NoRecords);
        await SentAsync(sealing, CourtOrders.NoRecordsLetter);
        var expunction = await ClosedAsync(CourtOrderKinds.TexasExpunction, CourtOrders.NoRecords);
        await VerifyAsync(expunction);

        foreach (var orderId in new[] { sealing, expunction })
        {
            var note = await NoteOfAsync(orderId);
            // The register has who confirmed that nothing was found; who ended the order is somebody else here.
            Assert.Equal(Supervisor, (await OrderInDbAsync(orderId)).ClosedByUserId);
            Assert.Equal((CourtOrders.NoRecords, UserA), (Said(note).Status, Said(note).EndedByUserId));
            Assert.NotNull(note.CompletedAtUtc);
            Assert.False(await WasCarriedOutAsync(orderId));
        }
        Assert.Equal([CourtOrders.NoRecordsLetter], Said(await NoteOfAsync(sealing)).Letters.Select(l => l.Kind));

        // One that forgets nobody has none, and one that is not reduced when it is verified has none yet.
        await ClosedAsync(CourtOrderKinds.TexasNondisclosure, CourtOrders.NoRecords);
        var stays = await SealedAsync((CourtOrders.ArrestRecord, (await QuietArrestAsync("AR-26-EN2")).ArrestId));
        await EndAsync(stays);
        Assert.False((await OrderInDbAsync(stays)).IsReduced);
        Assert.Equal(2, (await NotesAsync()).Count);
    }

    [Fact]
    public async Task An_order_does_not_end_while_the_journal_cannot_say_so()
    {
        AsCustodian();
        var destroying = await DestroyedAsync((await QuietArrestAsync("AR-26-EN3")).ArrestId);
        foreach (var kind in (await GetAsync(destroying)).LettersOwed)
            await SentAsync(destroying, kind);
        var sealing = await ClosedAsync(CourtOrderKinds.TexasJuvenileSealing, CourtOrders.NoRecords);
        Executor.JournalFails = new IOException("The disk is full.");

        Assert.Equal("court-order.journal", (await Assert.ThrowsAsync<DomainException>(() => VerifyAsync(destroying))).Code);
        Assert.Equal("court-order.journal", (await Assert.ThrowsAsync<DomainException>(() => SentAsync(sealing, CourtOrders.NoRecordsLetter))).Code);

        foreach (var (orderId, status) in new[] { (destroying, CourtOrders.CarriedOut), (sealing, CourtOrders.NoRecords) })
        {
            var order = await OrderInDbAsync(orderId);
            Assert.Equal((status, false, SubjectName, (Guid?)null), (order.Status, order.IsReduced, order.SubjectName, order.ReductionJournalEntryId));
        }
        Assert.Empty((await OrderInDbAsync(sealing)).Letters);

        Executor.JournalFails = null;
        await VerifyAsync(destroying);
        await SentAsync(sealing, CourtOrders.NoRecordsLetter);
        Assert.Equal(2, (await NotesAsync()).Count(n => n.CompletedAtUtc is not null));
    }

    [Fact]
    public async Task A_removal_says_of_every_order_it_leaves_without_a_record_that_it_ended_in_its_own_write()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-EN4");
        var restricting = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(restricting);
        await EndAsync(restricting);
        var verified = await OrderInDbAsync(restricting);
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Empty(await NotesAsync());

        // Undone with the removal.
        var destroying = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var writes = 0;
        Executor.AfterIntent = entry =>
        {
            writes++;
            if (entry.Disposition == CourtOrderJournalEntry.Reduced)
                throw new IOException("The disk is full.");
        };
        await Assert.ThrowsAsync<DomainException>(() => CarryOutAsync(destroying));
        Assert.Equal(2, writes);
        var order = await OrderInDbAsync(restricting);
        Assert.Equal((false, SubjectName, (Guid?)null), (order.IsReduced, order.SubjectName, order.ReductionJournalEntryId));

        Executor.AfterIntent = null;
        await CarryOutAsync(destroying);

        // Not of the one that is still owed a letter: somebody verifies it first.
        var note = Assert.Single(await NotesAsync(), n => n.CompletedAtUtc is not null);
        Assert.Equal((restricting, (await OrderInDbAsync(restricting)).ReductionJournalEntryId), (note.OrderId, note.Id));
        Assert.Equal((CourtOrders.Verified, verified.ClosedAtUtc, verified.ClosedByUserId), (Said(note).Status, Said(note).EndedAtUtc, Said(note).EndedByUserId));
        await EndAsync(sealing);
        Assert.Equal((await OrderInDbAsync(sealing)).ReductionJournalEntryId, (await NotesAsync()).Single(n => n.OrderId == sealing).Id);
    }
}

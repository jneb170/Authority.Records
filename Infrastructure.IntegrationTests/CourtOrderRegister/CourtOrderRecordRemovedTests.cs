using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A record that an earlier order sealed, restricted, kept closed or let somebody see is removed by a later one (roadmap 1.20 PR 10b; 3.3, B11 (4)): the earlier
/// order's line ends and forgets it in the same transaction, with what stands beside it.
/// </summary>
public sealed class CourtOrderRecordRemovedTests : CourtOrderRetainedLineHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<ICourtOrderHostFacts>(new CourtOrderHostFacts(Options.Create(new CourtOrderOptions())));
    }

    /// <summary>An arrest whose report says nothing for anybody to read.</summary>
    private async Task<Record> QuietArrestAsync(string number, string last = "Quillfeather", string first = "Marlowe")
    {
        var arrest = await ArrestAsync(number, last, first);
        await WithoutTextAsync(arrest.IncidentId);
        return arrest;
    }

    /// <summary>A later order to destroy the arrests, carried out by the custodian who is signed in.</summary>
    private async Task<Guid> DestroyedAsync(params Guid[] arrests)
    {
        var orderId = await ConfirmedAsync([.. arrests.Select(a => (CourtOrders.ArrestRecord, a))]);
        await CarryOutAsync(orderId);
        return orderId;
    }

    private async Task<Guid> VersionAsync(Guid orderId) => Guid.Parse((await GetAsync(orderId)).Version);

    private async Task SendLetterAsync(Guid orderId, string kind) =>
        await Send(new RecordCourtOrderLetterCommand(orderId, await VersionAsync(orderId), kind, Today, CourtOrders.CertifiedMail));

    private async Task VerifyAsync(Guid orderId) => await Send(new VerifyCourtOrderCommand(orderId, await VersionAsync(orderId)));

    private static void AssertEnded(CourtOrderScopeLine line)
    {
        Assert.True(line.IsEndedAsRemoved);
        Assert.NotNull(line.EndedAtUtc);
        Assert.Equal((null, null, null, null, null), (line.EndedByUserId, line.RecordNumber, line.PersonNameId, line.Note, line.Instruction));
        Assert.Empty(line.NameFields);
    }

    private async Task<(int Copies, int Texts)> BesideAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return (await db.CourtOrderCopiesLeft.IgnoreQueryFilters().CountAsync(c => c.OrderId == orderId),
            await db.CourtOrderTextReviews.IgnoreQueryFilters().CountAsync(r => r.OrderId == orderId));
    }

    [Fact]
    public async Task A_sealed_arrest_that_a_later_order_destroys_ends_the_seals_line_and_the_order_ends_when_it_is_verified()
    {
        AsCustodian();
        var r = await ArrestAsync("AR-26-RR1");
        await SetNameFieldsAsync(r.NameId, Fbi);
        var sealing = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(sealing);
        await CarryOutAsync(sealing);
        var before = Assert.Single((await OrderInDbAsync(sealing)).ScopeLines);
        Assert.Equal(Fbi, Assert.Single(before.NameFields).Kept);
        Assert.True((await BesideAsync(sealing)).Texts > 0);
        await WithoutTextAsync(r.IncidentId);

        await DestroyedAsync(r.ArrestId);

        var order = await OrderInDbAsync(sealing);
        var line = Assert.Single(order.ScopeLines);
        AssertEnded(line);
        Assert.Equal((before.Id, before.RecordId, before.JournalEntryId, before.Disposition), (line.Id, line.RecordId, line.JournalEntryId, line.Disposition));
        Assert.True(order.HasNoRecordLeft);
        // It still owes the court its letter, which needs the name and the court.
        Assert.Equal((CourtOrders.CarriedOut, false, SubjectName), (order.Status, order.IsReduced, order.SubjectName));
        Assert.Equal((0, 0), await BesideAsync(sealing));
        // The number goes with the record: nothing of the person is sealed any more, and it is not put back on the name.
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);

        var page = await GetAsync(sealing);
        var shown = Assert.Single(page.ScopeLines);
        Assert.Equal((true, true, (Guid?)null, (long?)null, CourtOrders.Seal), (shown.Readable, shown.RecordRemoved, shown.RecordId, shown.RecordNumber, shown.Disposition));
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => Send(new LiftCourtOrderCommand(sealing, null, VacatedSeal)))).Code);
        var certificate = Text(await Send(new PrintCourtOrderCertificateCommand(sealing)));
        Assert.Contains("Removed since, under another order", certificate);
        Assert.DoesNotContain(r.ArrestRecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), certificate);

        await SendLetterAsync(sealing, CourtOrders.SealingVerifiedLetter);
        await VerifyAsync(sealing);
        order = await OrderInDbAsync(sealing);
        Assert.Equal((CourtOrders.Verified, true, string.Empty), (order.Status, order.IsReduced, order.SubjectName));
    }

    [Fact]
    public async Task An_order_that_was_verified_forgets_its_person_with_its_last_record_and_not_before()
    {
        AsCustodian();
        var first = await QuietArrestAsync("AR-26-RR2");
        var second = await QuietArrestAsync("AR-26-RR3");
        var restricting = await NondisclosureAsync(first.NameId, (CourtOrders.ArrestRecord, first.ArrestId), (CourtOrders.ArrestRecord, second.ArrestId));
        await CarryOutAsync(restricting);
        foreach (var kind in (await GetAsync(restricting)).LettersOwed)
            await SendLetterAsync(restricting, kind);
        await VerifyAsync(restricting);
        Assert.False((await OrderInDbAsync(restricting)).IsReduced);

        await DestroyedAsync(first.ArrestId);

        var order = await OrderInDbAsync(restricting);
        AssertEnded(order.ScopeLines.Single(l => l.RecordId == first.ArrestId));
        Assert.Equal((false, SubjectName), (order.IsReduced, order.SubjectName));
        Assert.False(order.ScopeLines.Single(l => l.RecordId == second.ArrestId).IsEndedAsRemoved);

        await DestroyedAsync(second.ArrestId);

        order = await OrderInDbAsync(restricting);
        Assert.All(order.ScopeLines, AssertEnded);
        Assert.Equal((CourtOrders.Verified, true, string.Empty, (string?)null), (order.Status, order.IsReduced, order.SubjectName, order.Court));
    }

    [Fact]
    public async Task What_is_left_of_an_order_is_still_lifted_and_a_copy_of_the_removed_record_alone_is_forgotten()
    {
        AsCustodian();
        var gone = await QuietArrestAsync("AR-26-RR4");
        var stays = await QuietArrestAsync("AR-26-RR5");
        await IssueBlotterAsync(gone.ArrestId);
        await IssueBlotterAsync(stays.ArrestId);
        var restricting = await NondisclosureAsync(gone.NameId, (CourtOrders.ArrestRecord, gone.ArrestId), (CourtOrders.ArrestRecord, stays.ArrestId));
        await CarryOutAsync(restricting);
        var copies = (await CopiesAsync(restricting)).Copies.Count;
        Assert.True(copies > 1, $"{copies} copies");

        await DestroyedAsync(gone.ArrestId);

        var order = await OrderInDbAsync(restricting);
        var live = order.ScopeLines.Single(l => l.RecordId == stays.ArrestId).Id;
        var left = await CopiesAsync(restricting);
        Assert.InRange(left.Copies.Count, 1, copies - 1);
        Assert.All(left.Copies, c => Assert.Contains(live, c.LineIds));
        Assert.Equal(RecordRestrictions.Nondisclosed, await MarksOfAsync(stays.ArrestId));

        await LiftAsync(restricting);
        Assert.Equal(None, await MarksOfAsync(stays.ArrestId));
        Assert.True((await OrderInDbAsync(restricting)).IsLifted);
    }

    [Fact]
    public async Task What_the_ended_line_kept_of_a_name_goes_to_the_order_that_still_seals_a_record_of_the_person()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-RR6");
        await SetNameFieldsAsync(r.NameId, Fbi);
        var contact = await ContactAsync(r.NameId);
        var ofArrest = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(ofArrest);
        await CarryOutAsync(ofArrest);
        var ofContact = await SealedAsync((CourtOrders.FieldContactRecord, contact));

        var destroying = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(destroying, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        // A field contact is never on the scope of an order to destroy: the search lists it among the person's other records, each to be set aside.
        await Send(new SetAsideCourtOrderCandidatesCommand(destroying, null, [new(CourtOrders.FieldContactRecord, contact)], CourtOrders.NotCoveredByOrder, "Sealed by itself."));
        await ConfirmAsync(destroying);
        await CarryOutAsync(destroying);

        AssertEnded(Assert.Single((await OrderInDbAsync(ofArrest)).ScopeLines));
        var kept = Assert.Single(Assert.Single((await OrderInDbAsync(ofContact)).ScopeLines).NameFields);
        Assert.Equal((r.NameId, CourtOrders.NameFbiNumber, Fbi), (kept.NameId, kept.Field, kept.Kept));
        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(contact), (await NameAsync(r.NameId)).FbiNumber));
    }

    [Fact]
    public async Task A_record_kept_closed_that_a_later_order_destroys_ends_its_line_and_leaves_the_custodians_queue()
    {
        var order = await RetainedAsync();
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));

        await DestroyedAsync(order.Kept.ArrestId);

        var after = await OrderInDbAsync(order.OrderId);
        AssertEnded(after.ScopeLines.Single(l => l.Id == order.LineId));
        // The line of the record this order removed is its own to empty, when somebody verifies it.
        Assert.False(after.ScopeLines.Single(l => l.Id != order.LineId).IsEndedAsRemoved);
        Assert.False(after.HasNoRecordLeft);
        Assert.DoesNotContain(await Send(new GetCourtOrderRetainedLinesQuery()), i => i.OrderId == order.OrderId);
        var shown = (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.Equal((true, (Guid?)null, CourtOrders.EndedAsRemoved), (shown.RecordRemoved, shown.RecordId, shown.Retained!.EndedAs));
        Assert.Null(shown.Retained.Ended);
    }

    [Fact]
    public async Task An_inspection_order_closes_with_the_last_sealed_record_it_lists()
    {
        AsCustodian();
        var gone = await QuietArrestAsync("AR-26-RR7");
        var stays = await QuietArrestAsync("AR-26-RR8", "Harrowgate", "Linus");
        await SealedAsync((CourtOrders.ArrestRecord, gone.ArrestId));
        var second = await SealedAsync((CourtOrders.ArrestRecord, stays.ArrestId));
        var ofOne = await InspectionAsync(gone.ArrestId);
        var ofBoth = await InspectionAsync(gone.ArrestId, stays.ArrestId);

        await DestroyedAsync(gone.ArrestId);

        var closed = await OrderInDbAsync(ofOne);
        Assert.Equal((CourtOrders.Verified, true, (string?)null), (closed.Status, closed.IsReduced, closed.InspectorName));
        var open = await OrderInDbAsync(ofBoth);
        Assert.Equal((CourtOrders.CarriedOut, false), (open.Status, open.IsReduced));
        AssertEnded(open.ScopeLines.Single(l => l.RecordId == gone.ArrestId));

        // The seal on the other one comes off: nothing sealed is left to show.
        await LiftSealAsync(second);
        Assert.Equal(CourtOrders.Verified, (await OrderInDbAsync(ofBoth)).Status);
    }

    [Fact]
    public async Task What_other_orders_set_aside_of_a_removed_record_goes_and_an_open_order_keeps_its_line()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-RR9");
        var other = await QuietArrestAsync("AR-26-RRA");
        var restricting = await NondisclosureAsync(other.NameId, (CourtOrders.ArrestRecord, other.ArrestId));
        Assert.Contains((await OrderInDbAsync(restricting)).SetAsides, a => a.RecordId == r.ArrestId);
        await CarryOutAsync(restricting);
        var open = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId));

        await DestroyedAsync(r.ArrestId);

        var order = await OrderInDbAsync(restricting);
        Assert.DoesNotContain(order.SetAsides, a => a.RecordId == r.ArrestId);
        Assert.False(Assert.Single(order.ScopeLines).IsEndedAsRemoved);
        // A person takes it off: the order was not carried out, and whoever works it is told that the record is gone.
        Assert.Equal(r.ArrestRecordNumber, Assert.Single((await OrderInDbAsync(open)).ScopeLines).RecordNumber);
    }

    [Fact]
    public async Task An_order_that_cannot_be_committed_leaves_the_earlier_ones_as_they_were()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-RRB");
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var destroying = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Executor.JournalFails = new IOException("The disk is full.");

        Assert.Equal("court-order.journal", (await RefusedAsync(destroying)).Code);

        Assert.False(Assert.Single((await OrderInDbAsync(sealing)).ScopeLines).IsEndedAsRemoved);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
    }

    private async Task<Guid> InspectionAsync(params Guid[] arrests)
    {
        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, new DateOnly(1990, 4, 12),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Inspection: new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, "Idris Vantongeren", "Review before the hearing", Today.AddDays(30), null)))).Id;
        foreach (var arrest in arrests)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Inspect));
        await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));
        return orderId;
    }

    private static string Text(RecordReport report) => JsonSerializer.Serialize(report.Sections.Select(s => new { s.Title, Blocks = s.Blocks.Cast<object>() }));
}

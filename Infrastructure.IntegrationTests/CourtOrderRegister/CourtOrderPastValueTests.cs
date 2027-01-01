using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The four fields of a name that a custodian keeps or clears before a seal, and what each held before (roadmap 1.29, D16): one answer for both, closed with the record,
/// open again with the lift, taken over by another order that still seals a record of the person, and gone with the record. What becomes of the value a field holds
/// now is in <see cref="CourtOrderSealTests"/> and <see cref="CourtOrderSealLiftTests"/>.
/// </summary>
public sealed class CourtOrderPastValueTests : CourtOrderEndingHarness
{
    private const string WasFbi = "551209HC3", WasLocal = "L-4471", FbiField = CourtOrders.NameFbiNumber, LocalField = CourtOrders.NameLocalNumber;

    /// <summary>An arrest of somebody who had another FBI number before, and a local number that was taken off.</summary>
    private async Task<Record> ArrestedAsync(string number = "AR-26-PV1")
    {
        AsCustodian();
        var r = await QuietArrestAsync(number);
        await TypeAsync(r.NameId, FbiField, WasFbi, Fbi);
        await TypeAsync(r.NameId, LocalField, WasLocal, null);
        return r;
    }

    /// <summary>Somebody whose every record is sealed is a custodian's alone: on a report that stays open, others read what is left of them.</summary>
    private async Task OnOpenReportAsync(Guid nameId) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));

    private async Task<List<IndexFact>> FactsAsync(Guid? nameId = null)
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().Where(f => nameId == null || f.SubjectId == nameId).OrderBy(f => f.RecordedAtUtc).ToListAsync();
    }

    /// <summary>The past values that are open, and those that are closed.</summary>
    private async Task<(string Open, string Closed)> PastAsync(Guid nameId)
    {
        var facts = (await FactsAsync(nameId)).Where(f => (f.Value ?? f.Text) is not null).ToList();
        string Of(bool isClosed) => string.Join(' ', facts.Where(f => f.ClosedByOrderLineId is not null == isClosed).Select(f => f.Value ?? f.Text).Distinct().Order(StringComparer.Ordinal));
        return (Of(isClosed: false), Of(isClosed: true));
    }

    private static string All(params string[] values) => string.Join(' ', values.Order(StringComparer.Ordinal));

    /// <summary>Everything a screen could make of the name's history, for whoever is signed in.</summary>
    private async Task<string> HistoryAsync(Guid nameId)
    {
        using var scope = Provider.CreateScope();
        var history = await NameHistoryReader.ReadAsync(scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICurrentUserContext>(), nameId, tellsErrors: true, CancellationToken.None);
        return history is null ? string.Empty : JsonSerializer.Serialize(history.Fields.Select(f => new { f.Field.Key, f.HasHistory, f.Entries }));
    }

    private async Task<(Guid OrderId, Guid LineId)> OrderAsync(string type, Guid recordId)
    {
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Seal, Instruction: "Adviser: seal it."));
        return (orderId, Assert.Single((await GetAsync(orderId)).ScopeLines).Id);
    }

    private async Task<CourtOrderNameFieldsDto> FieldsAsync((Guid OrderId, Guid LineId) line) => (await Send(new GetCourtOrderNameFieldsQuery(line.OrderId, line.LineId)))!;

    /// <summary>An order to seal the record, whose custodian clears every field, carried out.</summary>
    private async Task<(Guid OrderId, Guid LineId)> ClearedAsync(string type, Guid recordId)
    {
        var line = await OrderAsync(type, recordId);
        await DecideEveryNameFieldAsync(line.OrderId, clear: true);
        await ConfirmAsync(line.OrderId);
        await CarryOutAsync(line.OrderId);
        return line;
    }

    /// <summary>What the order's line says of the name: each field, and what it held.</summary>
    private async Task<List<(string Field, string? Kept)>> KeptAsync(Guid orderId, Guid? lineId = null) =>
        (await OrderInDbAsync(orderId)).ScopeLines.Where(l => lineId is null || l.Id == lineId).SelectMany(l => l.NameFields).Select(f => (f.Field, f.Kept))
        .OrderBy(f => f.Field, StringComparer.Ordinal).ToList();

    // ---- What the custodian is shown, and decides ----

    [Fact]
    public async Task A_custodian_is_shown_what_a_field_held_before_also_where_it_is_empty_now_and_decides_it_with_one_answer()
    {
        var r = await ArrestedAsync();
        var line = await OrderAsync(CourtOrders.ArrestRecord, r.ArrestId);

        var undecided = await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(line.OrderId));
        Assert.Equal(CourtOrders.NameFieldsCode, undecided.Code);
        var read = await FieldsAsync(line);
        Assert.Equal([(FbiField, Fbi, WasFbi), (LocalField, null, WasLocal)], read.Fields.Select(f => (f.Field, f.Value, Assert.Single(f.Past).Value)));
        Assert.All(read.Fields, f => Assert.Equal((0, (bool?)null), (f.PastNotShown, f.Clear)));
        await Send(new DecideCourtOrderNameFieldsCommand(line.OrderId, Guid.Parse(read.Version), line.LineId,
            read.Fields.Select(f => new CourtOrderNameFieldInput(f.NameId, f.Field, f.Digest, Clear: f.Field == FbiField)).ToList()));
        Assert.Equal([true, false], (await FieldsAsync(line)).Fields.Select(f => f.Clear));
        await ConfirmAsync(line.OrderId);

        // Another number that it held for a while: nobody has decided about that one, and the order waits.
        await TypeAsync(r.NameId, FbiField, "660012DD8", Fbi);
        await RefusedWithAsync(CourtOrders.NameFieldsCode, line.OrderId);
        Assert.Equal((All(Fbi, WasFbi, "660012DD8", WasLocal), string.Empty), await PastAsync(r.NameId));
        read = await FieldsAsync(line);
        Assert.Equal([null, false], read.Fields.Select(f => f.Clear));
        Assert.Equal(["660012DD8", WasFbi], read.Fields[0].Past.Select(p => p.Value));
        await Send(new ReopenCourtOrderScopeCommand(line.OrderId, null));
        await Send(new DecideCourtOrderNameFieldsCommand(line.OrderId, Guid.Parse((await FieldsAsync(line)).Version), line.LineId, [new CourtOrderNameFieldInput(r.NameId, FbiField, read.Fields[0].Digest, Clear: true)]));
        await ConfirmAsync(line.OrderId);
        await CarryOutAsync(line.OrderId);

        // What was kept is as it was, now and past.
        Assert.Equal((WasLocal, All(Fbi, WasFbi, "660012DD8")), await PastAsync(r.NameId));
        Assert.Equal([(FbiField, Fbi)], await KeptAsync(line.OrderId));
    }

    /// <summary>
    /// Whoever reads the list gets each field's digest, and a number that is only counted could be found from it by trying each one. So the digest names the
    /// entries read and never what they say: with another value in the same entry it is the same.
    /// </summary>
    [Fact]
    public async Task The_digest_of_a_field_does_not_hold_what_it_held_before()
    {
        var r = await ArrestedAsync();
        var line = await OrderAsync(CourtOrders.ArrestRecord, r.ArrestId);
        var read = (await FieldsAsync(line)).Fields;

        await using (var db = CreateDb())
            await db.IndexFacts.Where(f => f.Value == WasFbi).ExecuteUpdateAsync(s => s.SetProperty(f => f.Value, "770023EE9"));
        var other = (await FieldsAsync(line)).Fields;

        Assert.Equal("770023EE9", Assert.Single(other[0].Past).Value);
        Assert.Equal(read.Select(f => f.Digest), other.Select(f => f.Digest));
    }

    [Fact]
    public async Task What_is_cleared_is_closed_to_everybody_but_a_custodian_and_open_again_with_the_lift()
    {
        var r = await ArrestedAsync();
        await TypeAsync(r.NameId, CourtOrders.NameModusOperandi, "Enters by the back window.", null);
        await OnOpenReportAsync(r.NameId);
        AsClerk();
        var told = await HistoryAsync(r.NameId);
        Assert.Contains(WasFbi, told, StringComparison.Ordinal);
        AsCustodian();

        var line = await ClearedAsync(CourtOrders.ArrestRecord, r.ArrestId);

        Assert.Equal((string.Empty, All(Fbi, WasFbi, WasLocal, "Enters by the back window.")), await PastAsync(r.NameId));
        // The line names each field that the lift has to open, also one that held nothing; the journal says which, and never what they held.
        Assert.Equal([(FbiField, Fbi), (LocalField, null), (CourtOrders.NameModusOperandi, null)], await KeptAsync(line.OrderId));
        var entry = Assert.Single(await JournalAsync());
        Assert.Contains("\"LocalNumber\"", entry.Content, StringComparison.Ordinal);
        IdentifierLeakAssert.NotInText(entry.Content, Fbi, WasFbi, WasLocal, "back window");
        Assert.Contains(WasFbi, await HistoryAsync(r.NameId), StringComparison.Ordinal);
        AsClerk();
        // Nothing of it, and no word that there was anything: as of a name that never had one.
        var left = await HistoryAsync(r.NameId);
        IdentifierLeakAssert.NotInText(left, Fbi, WasFbi, WasLocal, "back window");
        var other = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        Assert.NotEmpty(left);
        Assert.Equal(
            JsonDocument.Parse(await HistoryAsync(other)).RootElement.EnumerateArray().Select(f => f.GetProperty("Key").GetString() + f.GetProperty("HasHistory").GetBoolean()),
            JsonDocument.Parse(left).RootElement.EnumerateArray().Select(f => f.GetProperty("Key").GetString() + f.GetProperty("HasHistory").GetBoolean()));

        AsCustodian();
        await LiftSealAsync(line.OrderId);

        Assert.Equal((All(Fbi, WasFbi, WasLocal, "Enters by the back window."), string.Empty), await PastAsync(r.NameId));
        Assert.Equal((Fbi, null), ((await NameAsync(r.NameId)).FbiNumber, (await NameAsync(r.NameId)).LocalNumber));
        Assert.Empty(await KeptAsync(line.OrderId));
        AsClerk();
        Assert.Equal(told, await HistoryAsync(r.NameId));
    }

    /// <summary>Where the field is empty now, nobody's form shows what was closed: the name keeps its version and its lock.</summary>
    [Fact]
    public async Task A_name_of_which_only_past_values_are_closed_is_as_it_was()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-PV2");
        await TypeAsync(r.NameId, LocalField, WasLocal, null);
        var row = await RowAsync("Names", r.NameId);

        var line = await ClearedAsync(CourtOrders.ArrestRecord, r.ArrestId);

        Assert.Equal(row, await RowAsync("Names", r.NameId));
        Assert.Equal((string.Empty, WasLocal), await PastAsync(r.NameId));
        Assert.Equal([(LocalField, null)], await KeptAsync(line.OrderId));
        await LiftSealAsync(line.OrderId);
        Assert.Equal((WasLocal, string.Empty), await PastAsync(r.NameId));
    }

    /// <summary>What a report says of the person is closed with that report alone, and nobody is asked. But a number that was cleared is not told by another entry of it.</summary>
    [Fact]
    public async Task A_past_value_from_a_report_is_not_asked_about_and_goes_with_the_same_value_that_was_decided()
    {
        AsCustodian();
        var r = await QuietArrestAsync("AR-26-PV3");
        await TypeAsync(r.NameId, FbiField, WasFbi, "660012DD8", WasFbi, Fbi);
        var facts = await FactsAsync(r.NameId);
        Assert.Equal([WasFbi, "660012DD8", WasFbi, Fbi], facts.Select(f => f.Value));
        var from = facts.Skip(1).Take(2).Select(f => f.Id).ToList();
        await using (var db = CreateDb()) // as an edit that names its report will save it (1.29 PR 2b)
            await db.IndexFacts.Where(f => from.Contains(f.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(f => f.SourceOwnerType, InvolvementOwnerTypes.Incident).SetProperty(f => f.SourceOwnerId, r.IncidentId));

        var line = await OrderAsync(CourtOrders.ArrestRecord, r.ArrestId);
        Assert.Equal([WasFbi], Assert.Single((await FieldsAsync(line)).Fields).Past.Select(p => p.Value));
        await DecideEveryNameFieldAsync(line.OrderId, clear: true);
        await ConfirmAsync(line.OrderId);
        await CarryOutAsync(line.OrderId);

        Assert.Equal([true, false, true, true], (await FactsAsync(r.NameId)).Select(f => f.ClosedByOrderLineId == line.LineId));
    }

    // ---- Merges that were undone ----

    [Fact]
    public async Task What_an_undone_merge_had_brought_to_another_record_is_closed_with_the_field_it_came_from_and_asked_about_there_alone()
    {
        var r = await ArrestedAsync();
        var other = await QuietArrestAsync("AR-26-PV4", "Harrowgate", "Linus");
        var merge = (await Send(new MergeNamesCommand(other.NameId, r.NameId, [NameMergeFields.FbiNumber], "Same person: fingerprints match"))).MergeId;
        await Send(new UnmergeNameCommand(merge, "Different people after all"));
        Assert.Contains(await FactsAsync(other.NameId), f => f.Value == Fbi && f.UndoneAtUtc is not null);

        // It was never the other one's.
        Assert.DoesNotContain((await FieldsAsync(await OrderAsync(CourtOrders.ArrestRecord, other.ArrestId))).Fields, f => f.Field == FbiField);
        var line = await ClearedAsync(CourtOrders.ArrestRecord, r.ArrestId);

        Assert.DoesNotContain(Fbi, (await PastAsync(other.NameId)).Open, StringComparison.Ordinal);
        AsClerk();
        var left = await HistoryAsync(other.NameId);
        Assert.NotEmpty(left);
        IdentifierLeakAssert.NotInText(left, Fbi);
        AsCustodian();
        await LiftSealAsync(line.OrderId);
        Assert.Contains(Fbi, (await PastAsync(other.NameId)).Open, StringComparison.Ordinal);
    }

    /// <summary>An update proposed for somebody else, taken on this page while the two were merged, can say what the other one's number was: it is counted, and decided with the rest.</summary>
    [Fact]
    public async Task A_past_value_proposed_for_a_name_that_the_custodian_may_not_open_is_counted_and_not_shown()
    {
        var r = await ArrestedAsync();
        var hidden = await CreateNameAsync("Harbour", "Odette", new DateTime(1971, 2, 3));
        await using (var db = CreateDb())
        {
            var proposal = NameProposedUpdate.FromAutoLink(JurisdictionId, hidden, AgencyA, UserA, [LocalField], new NameProposedValues { LocalNumber = WasLocal }, DateTime.UtcNow);
            db.NameProposedUpdates.Add(proposal);
            db.AddRange(
                RestrictedRecord.NameStillClosed(hidden, JurisdictionId, AgencyA, RecordRestrictions.Juvenile, DateTime.UtcNow),
                new JuvenileOnlyNameRecord(hidden, hidden, CourtOrders.NameRecord, JurisdictionId, AgencyA, recordDeleted: true, DateTime.UtcNow));
            await db.SaveChangesAsync();
            await db.IndexFacts.Where(f => f.Value == WasLocal).ExecuteUpdateAsync(s => s.SetProperty(f => f.ProposalId, proposal.Id));
        }
        var line = await OrderAsync(CourtOrders.ArrestRecord, r.ArrestId);
        Assert.Equal([WasLocal], (await FieldsAsync(line)).Fields.Single(f => f.Field == LocalField).Past.Select(p => p.Value));

        ActWith(Clerk.Except([Permissions.RestrictedJuvenile]).ToHashSet());
        var untold = (await FieldsAsync(line)).Fields.Single(f => f.Field == LocalField);

        Assert.Equal((0, 1, null), (untold.Past.Count, untold.PastNotShown, untold.Value));
        await DecideEveryNameFieldAsync(line.OrderId, clear: true);
        await ConfirmAsync(line.OrderId);
        await CarryOutAsync(line.OrderId);
        Assert.Equal(string.Empty, (await PastAsync(r.NameId)).Open);
    }

    // ---- Where the order is lifted beside another, or its record goes ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Past_values_stay_closed_until_the_last_order_that_seals_a_record_of_the_person_is_lifted(bool closingFirst)
    {
        var r = await ArrestedAsync();
        var contact = await ContactAsync(r.NameId);
        var closing = await ClearedAsync(CourtOrders.ArrestRecord, r.ArrestId);
        // What was closed is nobody's to decide again.
        var ofContact = await OrderAsync(CourtOrders.FieldContactRecord, contact);
        Assert.Empty((await FieldsAsync(ofContact)).Fields);
        await ConfirmAsync(ofContact.OrderId);
        await CarryOutAsync(ofContact.OrderId);

        await LiftSealAsync((closingFirst ? closing : ofContact).OrderId);

        var left = closingFirst ? ofContact : closing;
        Assert.Equal((string.Empty, All(Fbi, WasFbi, WasLocal)), await PastAsync(r.NameId));
        Assert.All((await FactsAsync(r.NameId)).Where(f => f.Value is not null), f => Assert.Equal(left.LineId, f.ClosedByOrderLineId));
        Assert.Equal([(FbiField, Fbi), (LocalField, null)], await KeptAsync(left.OrderId));
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);

        await LiftSealAsync(left.OrderId);

        Assert.Equal((All(Fbi, WasFbi, WasLocal), string.Empty), await PastAsync(r.NameId));
        Assert.Empty(await KeptAsync(left.OrderId));
        Assert.Equal(Fbi, (await NameAsync(r.NameId)).FbiNumber);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Past_values_that_a_removed_record_had_closed_go_with_it_or_to_the_order_that_still_seals_one(bool sealedElsewhere)
    {
        var r = await ArrestedAsync();
        var sealing = await ClearedAsync(CourtOrders.ArrestRecord, r.ArrestId);
        var ofContact = sealedElsewhere ? await SealedAsync((CourtOrders.FieldContactRecord, await ContactAsync(r.NameId))) : (Guid?)null;
        var destroying = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(destroying, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        if (ofContact is { } other)
            await Send(new SetAsideCourtOrderCandidatesCommand(destroying, null,
                [new(CourtOrders.FieldContactRecord, (await OrderInDbAsync(other)).ScopeLines[0].RecordId)], CourtOrders.NotCoveredByOrder, "Sealed by itself."));
        await ConfirmAsync(destroying);

        await CarryOutAsync(destroying);

        Assert.Empty(await KeptAsync(sealing.OrderId));
        Assert.Equal((string.Empty, sealedElsewhere ? All(Fbi, WasFbi, WasLocal) : string.Empty), await PastAsync(r.NameId));
        if (ofContact is { } takes)
        {
            Assert.Equal([(FbiField, Fbi), (LocalField, null)], await KeptAsync(takes));
            await LiftSealAsync(takes);
            Assert.Equal((All(Fbi, WasFbi, WasLocal), string.Empty), await PastAsync(r.NameId));
        }
        else
            Assert.Empty(await TracesAsync([Fbi, WasFbi, WasLocal]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_record_that_an_order_to_destroy_keeps_closed_closes_them_until_its_line_ends(bool samePerson)
    {
        AsCustodian();
        var (removed, kept) = await TwoArrestsAsync();
        if (samePerson)
            await using (var db = CreateDb())
            {
                await db.Arrests.Where(a => a.Id == removed.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NameId, (Guid?)kept.NameId));
                // What the agency proposed for the person goes with the arrest that is removed, and a past value that one gave with it: the custodian decided about that one too.
                var proposal = NameProposedUpdate.FromAutoLink(JurisdictionId, kept.NameId, AgencyA, UserA, [LocalField], new NameProposedValues { LocalNumber = "L-0900" }, DateTime.UtcNow);
                proposal.MarkApplied(UserA, DateTime.UtcNow);
                db.NameProposedUpdates.Add(proposal);
                await db.SaveChangesAsync();
                await TypeAsync(kept.NameId, LocalField, "L-0900", null);
                Assert.Equal(1, await db.IndexFacts.Where(f => f.Value == "L-0900").ExecuteUpdateAsync(s => s.SetProperty(f => f.ProposalId, proposal.Id)));
            }
        await TypeAsync(kept.NameId, FbiField, WasFbi, Fbi);
        await TypeAsync(kept.NameId, LocalField, WasLocal, null);
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);

        await CarryOutAsync(order.OrderId);

        Assert.Equal((string.Empty, All(Fbi, WasFbi, WasLocal)), await PastAsync(kept.NameId));
        Assert.Equal([(FbiField, Fbi), (LocalField, null)], await KeptAsync(order.OrderId, order.LineId));
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal((All(Fbi, WasFbi, WasLocal), string.Empty), await PastAsync(kept.NameId));
        Assert.Equal(Fbi, (await NameAsync(kept.NameId)).FbiNumber);
    }

    // ---- After a restored backup ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the backup does not have the order at all
    public async Task After_a_backup_from_before_the_seal_they_are_closed_again_and_the_lift_opens_them(bool isInBackup)
    {
        var r = await ArrestedAsync();
        if (!isInBackup)
            BackUp();
        var line = await OrderAsync(CourtOrders.ArrestRecord, r.ArrestId);
        await DecideEveryNameFieldAsync(line.OrderId, clear: true);
        await ConfirmAsync(line.OrderId);
        if (isInBackup)
            BackUp();
        await CarryOutAsync(line.OrderId);
        await RestoreAsync();
        Assert.Equal((All(Fbi, WasFbi, WasLocal), string.Empty), await PastAsync(r.NameId));

        var report = await CheckAsync();

        Assert.Equal((0, 1), (report.Unresolved, report.MarksSet));
        Assert.Equal((string.Empty, All(Fbi, WasFbi, WasLocal)), await PastAsync(r.NameId));
        Assert.Equal([(FbiField, Fbi), (LocalField, null)], await KeptAsync(line.OrderId));
        Assert.All(await RowsOfTheCheckAsync(), a => IdentifierLeakAssert.NotInText(a.Message + a.Payload, Fbi, WasFbi, WasLocal));
        Assert.Equal((0, 0), ((await CheckAsync()).MarksSet, (await CheckAsync()).Unresolved));
        await LiftSealAsync(line.OrderId);
        Assert.Equal((All(Fbi, WasFbi, WasLocal), string.Empty), await PastAsync(r.NameId));
    }

    /// <summary>The same where a later order removed the record: what the seal had closed is there again with the backup, and goes as it did then.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_a_backup_from_before_the_seal_and_the_removal_they_go_again(bool isInBackup)
    {
        var r = await ArrestedAsync();
        if (!isInBackup)
            BackUp();
        var line = await OrderAsync(CourtOrders.ArrestRecord, r.ArrestId);
        await DecideEveryNameFieldAsync(line.OrderId, clear: true);
        await ConfirmAsync(line.OrderId);
        if (isInBackup)
            BackUp();
        await CarryOutAsync(line.OrderId);
        await DestroyedAsync(r.ArrestId);
        Assert.Equal((string.Empty, string.Empty), await PastAsync(r.NameId));
        await RestoreAsync();
        Assert.Equal((All(Fbi, WasFbi, WasLocal), string.Empty), await PastAsync(r.NameId));

        await CheckAsync();
        await CheckAsync();

        Assert.Equal((string.Empty, string.Empty), await PastAsync(r.NameId));
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
    }
}

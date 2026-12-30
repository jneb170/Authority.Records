using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A report with a victim shown by a pseudonym, and its case, once somebody else decided what an order does with it (1.27): whoever may not see the name is told
/// neither by the candidates nor by the order's page that the report is on an order about its subject, since the report's own page would then say by elimination
/// whom the pseudonym stands for. Naming a person on such a report is in <see cref="CourtOrderObliterateTests"/>.
/// </summary>
public sealed class CourtOrderHiddenReportTests : CourtOrderSharedReportHarness
{
    private const string VictimName = "Odalys Harbinger";
    private const string Note = "The adviser spoke with the victim.";

    /// <summary>Works on orders and reads reports, and may not see the names behind pseudonyms.</summary>
    private void AsReader(params string[] alsoWithout) => ActWith(Clerk.Except([Permissions.RecordsPseudonym, .. alsoWithout]).ToHashSet());

    private void AsHolder() => ActWith(Clerk);

    private async Task<Guid> AboutAsync(string subject, string kind = CourtOrderKinds.TexasExpunction) =>
        (await Send(new LogCourtOrderCommand(
            kind, Court, CauseNumber, "Example", Today.AddDays(-40), Today.AddDays(-5), subject, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property", new DateOnly(2025, 3, 9), null, null, null, null)]))).Id;

    private async Task<CourtOrderCandidatesDto> CandidatesAsync(Guid orderId) => (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;

    private Task SetAsideAsync(Guid orderId, params (string Type, Guid Id)[] records) => Send(new SetAsideCourtOrderCandidatesCommand(
        orderId, null, [.. records.Select(r => new CourtOrderCandidateRef(r.Type, r.Id))], CourtOrders.NotCoveredByOrder, Note));

    /// <summary>Puts the record on the order with nobody named.</summary>
    private Task<Guid> PutOnAsync(Guid orderId, string type, Guid record, string disposition) => Send(new AddCourtOrderScopeLineCommand(
        orderId, null, type, record, disposition, Note: Note, RetainClosed: disposition == CourtOrders.Retain ? false : null, Instruction: "Adviser: do."));

    private static void TellsNothingOf(Guid record, object answer)
    {
        var json = JsonSerializer.Serialize(answer);
        Assert.DoesNotContain(record.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Note, json, StringComparison.Ordinal);
    }

    private static async Task RefusedAsync(string code, Func<Task> send) => Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(send)).Code);

    private static async Task NotFoundAsync(Func<Task> send) =>
        Assert.Equal("Record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(send)).Message);

    /// <summary>The victim's report, or its case, as the order's candidates show it to a holder of the names.</summary>
    private async Task<(SharedReport Report, Guid Record)> ReportAsync(string type)
    {
        var r = await SharedReportAsync();
        return (r, type == CourtOrders.CaseRecord ? await OpenCaseAsync(r.IncidentId) : r.IncidentId);
    }

    [Theory]
    [InlineData(CourtOrders.IncidentRecord, VictimName)]
    [InlineData(CourtOrders.CaseRecord, VictimName)]
    // Whom the report shows by name: an answer that told them apart from the victim would confirm a guess.
    [InlineData(CourtOrders.IncidentRecord, SubjectName)]
    public async Task A_report_somebody_set_aside_is_counted_and_not_shown_to_whoever_may_not_know_its_victim(string type, string subject)
    {
        var (r, record) = await ReportAsync(type);
        var orderId = await AboutAsync(subject);
        var before = await CandidatesAsync(orderId);
        await SetAsideAsync(orderId, (type, record));
        var shown = Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == record);
        Assert.Equal((GetCourtOrderCandidatesHandler.SetAside, Note), (shown.Decision, shown.SetAsideNote));
        Assert.Equal([subject == VictimName ? r.VictimId : r.PersonId], shown.PersonNameIds!);
        var aside = Assert.Single((await GetAsync(orderId)).SetAsides);
        Assert.Equal((true, record), (aside.Readable, aside.RecordId));

        AsReader();
        var found = await CandidatesAsync(orderId);
        TellsNothingOf(record, found);
        Assert.Equal(before.UndecidedCount - 1, found.UndecidedCount);
        Assert.Equal(found.HiddenCount - 1, found.HiddenUndecidedCount);
        var page = await GetAsync(orderId);
        TellsNothingOf(record, page);
        Assert.Equal(new CourtOrderSetAsideDto(aside.Id, false, null, null, null, null, null, null, null), Assert.Single(page.SetAsides));
        await NotFoundAsync(() => Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id)));

        AsHolder();
        await Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id));
    }

    [Theory]
    [InlineData(CourtOrders.IncidentRecord, CourtOrderKinds.TexasExpunction, CourtOrders.Retain)]
    [InlineData(CourtOrders.IncidentRecord, CourtOrderKinds.TexasExpunction, CourtOrders.Remove)]
    [InlineData(CourtOrders.CaseRecord, CourtOrderKinds.TexasExpunction, CourtOrders.Retain)]
    [InlineData(CourtOrders.IncidentRecord, CourtOrderKinds.TexasJuvenileSealing, CourtOrders.Exempt)]
    public async Task A_report_put_on_the_order_with_nobody_named_is_counted_and_not_shown_to_whoever_may_not_know_its_victim(
        string type, string kind, string disposition)
    {
        var (r, record) = await ReportAsync(type);
        var orderId = await AboutAsync(VictimName, kind);
        var lineId = await PutOnAsync(orderId, type, record, disposition);
        var shown = Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == record);
        Assert.Equal((GetCourtOrderCandidatesHandler.InScope, (Guid?)lineId), (shown.Decision, shown.ScopeLineId));
        Assert.Equal([r.VictimId], shown.PersonNameIds!);
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.Equal((true, (Guid?)record, disposition, (Guid?)null), (line.Readable, line.RecordId, line.Disposition, line.PersonNameId));

        AsReader();
        var found = await CandidatesAsync(orderId);
        TellsNothingOf(record, found);
        Assert.Equal(found.HiddenCount - 1, found.HiddenUndecidedCount);
        var page = await GetAsync(orderId);
        TellsNothingOf(record, page);
        var hidden = Assert.Single(page.ScopeLines);
        Assert.Equal((lineId, false, null, null, null, 0), (hidden.Id, hidden.Readable, hidden.RecordType, hidden.RecordNumber, hidden.Disposition, hidden.AllowedDispositions.Count));
        await NotFoundAsync(() => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, disposition, Note: "Mine.", RetainClosed: false, Instruction: "Mine.")));
        await NotFoundAsync(() => Send(new RemoveCourtOrderScopeLineCommand(orderId, null, lineId)));
        // To put it on again says what it says of a report the order has no line on.
        await RefusedAsync(CourtOrders.PseudonymCode, () => PutOnAsync(orderId, type, record, disposition));

        AsHolder();
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, lineId));
    }

    [Fact]
    public async Task A_scope_with_such_a_report_is_confirmed_only_by_who_may_know_its_victim()
    {
        var (r, _) = await ReportAsync(CourtOrders.IncidentRecord);
        // One order has the report set aside and an arrest on it, the other the report itself.
        var (set, put) = (await AboutAsync(VictimName), await AboutAsync(VictimName));
        await SetAsideAsync(set, (CourtOrders.IncidentRecord, r.IncidentId));
        await PutOnAsync(set, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Retain);
        await PutOnAsync(put, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Retain);

        // To declare it tells the caller nothing of what is hidden.
        AsReader();
        foreach (var orderId in new[] { set, put })
            await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        ActAs(Supervisor, AgencyA);
        foreach (var orderId in new[] { set, put })
        {
            AsReader();
            var page = await GetAsync(orderId);
            Assert.False(page.CanBeConfirmedByCaller);
            await RefusedAsync("court-order.scope.unreadable", () => Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(page.ScopeVersion))));
            AsHolder();
            Assert.True((await GetAsync(orderId)).CanBeConfirmedByCaller);
            await Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse(page.ScopeVersion)));
        }
    }

    [Fact]
    public async Task An_order_whose_only_record_is_such_a_report_set_aside_is_closed_only_by_who_may_know_its_victim()
    {
        var (r, _) = await ReportAsync(CourtOrders.IncidentRecord);
        var orderId = await AboutAsync(VictimName);
        await SetAsideAsync(orderId, (CourtOrders.IncidentRecord, r.IncidentId));
        var close = new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.NoRecords, "Somebody else.");
        AsReader();
        await RefusedAsync("court-order.scope.unreadable", () => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)));
        await RefusedAsync("court-order.scope.unreadable", () => Send(close));
        AsHolder();
        await Send(close);

        ActAs(Supervisor, AgencyA);
        AsReader();
        var page = await GetAsync(orderId);
        Assert.False(page.CloseCanBeConfirmedByCaller);
        var confirm = new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.NoRecords, Guid.Parse(page.Version));
        await RefusedAsync("court-order.scope.unreadable", () => Send(confirm));
        AsHolder();
        await Send(confirm);
    }

    /// <summary>The report is gone, so whether it kept a name from the caller can't be asked any more.</summary>
    [Fact]
    public async Task What_was_done_with_a_report_is_still_kept_from_them_once_the_report_is_removed()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await Send(new RecordVictimPseudonymCommand(await PutOnReportAsync(r.IncidentId, victim, "Victim"), "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        async Task<List<(string?, bool)>> LinesAsync() =>
            [.. (await GetAsync(orderId)).ScopeLines.Where(l => l.Readable).Select(l => (l.RecordType, l.Readable)).Order()];
        AsReader();
        Assert.Equal([(CourtOrders.ArrestRecord, true)], await LinesAsync());

        AsHolder();
        await CarryOutAsync(orderId);
        Assert.Equal([(CourtOrders.ArrestRecord, true), (CourtOrders.IncidentRecord, true)], await LinesAsync());
        AsReader();
        Assert.Equal([(CourtOrders.ArrestRecord, true)], await LinesAsync());
        TellsNothingOf(r.IncidentId, await GetAsync(orderId));
        // A right to the names on some reports can't be asked of one that is gone either.
        ActWith(Clerk, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        Assert.Equal([(CourtOrders.ArrestRecord, true)], await LinesAsync());
    }

    /// <summary>The report stays, and their pseudonym went with them, so it keeps nothing from the reader any more.</summary>
    [Fact]
    public async Task The_line_that_took_a_victim_out_of_a_report_is_still_kept_from_them_once_it_is_done()
    {
        var r = await SharedReportAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.VictimId, r.VictimEntry);
        await ConfirmAsync(orderId);
        async Task HiddenAsync()
        {
            AsReader();
            var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
            Assert.False(line.Readable);
            TellsNothingOf(r.VictimId, line);
            TellsNothingOf(r.IncidentId, line);
            // The search still finds the report by an arrest linked to it.
            TellsNothingOf(r.IncidentId, await CandidatesAsync(orderId));
            AsHolder();
            Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == r.IncidentId && c.ScopeLineId == line.Id);
        }
        await HiddenAsync();

        await CarryOutAsync(orderId);

        await using (var db = CreateDb())
            Assert.False(await db.VictimPseudonyms.AnyAsync());
        await HiddenAsync();
        Assert.Equal(r.VictimId, Assert.Single((await GetAsync(orderId)).ScopeLines).PersonNameId);
    }

    /// <summary>An order finds a case by its report, and a change can only be tried on a record: either would say which report the hidden line is on.</summary>
    [Fact]
    public async Task Once_a_victim_was_taken_out_of_a_report_neither_its_case_nor_a_refusal_says_which_report_it_was()
    {
        var r = await SharedReportAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        var lineId = await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.VictimId, r.VictimEntry);
        await SetAsideAsync(orderId, (CourtOrders.CaseRecord, caseId));
        await ConfirmAsync(orderId);
        var aside = Assert.Single((await GetAsync(orderId)).SetAsides, a => a.RecordId == caseId);
        async Task HiddenAsync()
        {
            AsReader();
            var page = await GetAsync(orderId);
            TellsNothingOf(caseId, page);
            Assert.Equal(new CourtOrderSetAsideDto(aside.Id, false, null, null, null, null, null, null, null), Assert.Single(page.SetAsides, a => a.Id == aside.Id));
            TellsNothingOf(caseId, await CandidatesAsync(orderId));
            await NotFoundAsync(() => RowsAsync(orderId, lineId));
            AsHolder();
        }
        await HiddenAsync();

        await CarryOutAsync(orderId);

        await HiddenAsync();
        Assert.Equal(caseId, Assert.Single((await GetAsync(orderId)).SetAsides, a => a.Id == aside.Id).RecordId);
        Assert.Empty((await RowsAsync(orderId, lineId)).Rows);

        // Whoever is named and whatever is tried, the answer is that the order can no longer be changed.
        var stranger = await CreateNameAsync("Pemberly", "Ansel", new DateTime(1969, 5, 5));
        AsReader();
        foreach (var change in new Func<Task>[]
                 {
                     () => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.Obliterate, r.OtherId, "Mine.", Instruction: "Mine.")),
                     () => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.Obliterate, stranger, "Mine.", Instruction: "Mine.")),
                     () => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.Exempt, Note: "Mine.")),
                     () => Send(new RemoveCourtOrderScopeLineCommand(orderId, null, lineId)),
                     () => Send(new RemoveCourtOrderSetAsideCommand(orderId, null, aside.Id)),
                     () => PutOnAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Retain),
                     () => PutOnAsync(orderId, CourtOrders.CaseRecord, caseId, CourtOrders.Remove),
                 })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(change);
            Assert.Equal(("court-order.status", "The order can no longer be changed."), (refused.Code, refused.Message));
        }

        // What was found since can be set aside (B15 (f)): the report, its case and a report that has nothing to do with the order get one answer.
        var unrelated = await CreateIncidentAsync();
        foreach (var (type, id) in new[] { (CourtOrders.CaseRecord, caseId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.IncidentRecord, unrelated) })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => SetAsideAsync(orderId, (type, id)));
            Assert.Equal(("court-order.record", "A record named is not among the records the search lists for you on this order."), (refused.Code, refused.Message));
        }
        await NotFoundAsync(() => SetAsideAsync(orderId, (CourtOrders.IncidentRecord, Guid.NewGuid())));
    }

    /// <summary>
    /// A person who was named by mistake can be on the report as a victim too, and nobody may know who it was in truth: their pseudonym then goes with their entry. Under
    /// such an order an arrest was hidden with its report (D17), and to show it afterwards would say that the pseudonym went.
    /// </summary>
    [Fact]
    public async Task Once_a_wrongly_named_victim_was_taken_off_a_report_the_order_still_says_nothing_of_the_report_or_its_arrest()
    {
        var r = await SharedReportAsync();
        await using (var db = CreateDb())
            await Send(new WithdrawVictimPseudonymCommand(await db.VictimPseudonyms.Select(p => p.Id).SingleAsync(), null, "Entered by mistake"));
        var asVictim = await PutOnReportAsync(r.IncidentId, r.PersonId, "Victim");
        await Send(new RecordVictimPseudonymCommand(asVictim, "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.PersonId);
        var reportLine = await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.ReIdentify, r.PersonId,
            InvolvementIds: [r.Suspect, r.Witness, asVictim], IdentityBasis: CourtOrders.GivenFalsely));
        foreach (var line in (await GetAsync(orderId)).ScopeLines)
            if ((await RowsAsync(orderId, line.Id)).Rows is { Count: > 0 } rows)
                await DecideAsync(orderId, line.Id, [.. rows.Select(x => (x.RowId, CourtOrders.KeepRow))]);
        await ConfirmAsync(orderId);
        async Task HiddenAsync()
        {
            AsReader();
            var page = await GetAsync(orderId);
            Assert.All(page.ScopeLines, l => Assert.False(l.Readable));
            foreach (var record in new[] { r.IncidentId, r.ArrestId })
            {
                TellsNothingOf(record, page);
                TellsNothingOf(record, await CandidatesAsync(orderId));
            }
            AsHolder();
            Assert.All((await GetAsync(orderId)).ScopeLines, l => Assert.True(l.Readable));
        }
        await HiddenAsync();

        await ReadTextsAsync(orderId);
        await CarryOutAsync(orderId);

        await using (var db = CreateDb())
            Assert.False(await db.VictimPseudonyms.AnyAsync(p => p.WithdrawnAtUtc == null));
        await HiddenAsync();
        Assert.Contains((await GetAsync(orderId)).ScopeLines, l => l.Id == reportLine && l.PersonNameId == r.PersonId);
    }

    /// <summary>
    /// A copy of the report is listed for an arrest on it. Were it gone once the order is carried out, the difference would say that the report is on the order, whether
    /// it stays or was removed.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.Retain)]
    [InlineData(CourtOrders.Remove)]
    public async Task A_copy_of_the_report_is_listed_for_an_arrest_as_it_was_before_the_order_was_carried_out(string disposition)
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "A bicycle was taken.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        await WithoutTextAsync(r.IncidentId); // so that no text waits to be reviewed
        // Something for the order to remove where it retains all of the report.
        var another = await ArrestAsync("AR-26-CO9", "Quillfeather", "Marlowe");
        await WithoutTextAsync(another.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await PutOnAsync(orderId, CourtOrders.ArrestRecord, another.ArrestId, CourtOrders.Remove);
        var arrestLine = await PutOnAsync(orderId, CourtOrders.ArrestRecord, r.ArrestId, disposition);
        await PutOnAsync(orderId, CourtOrders.ArrestRecord, r.OtherArrestId, disposition);
        await PutOnAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, disposition);
        await PutOnAsync(orderId, CourtOrders.CaseRecord, caseId, disposition);
        await ConfirmAsync(orderId);
        async Task<CourtOrderCopiesThatLeftDto> ReadAsync()
        {
            AsReader();
            var copies = await CopiesAsync(orderId);
            AsHolder();
            return copies;
        }
        var before = await ReadAsync();
        var copy = Assert.Single(before.Copies, c => c.Kind == CourtOrders.ProsecutorFilingCopy);
        Assert.Contains(arrestLine, copy.LineIds);

        await CarryOutAsync(orderId);

        var after = await ReadAsync();
        var kept = Assert.Single(after.Copies, c => c.Kind == CourtOrders.ProsecutorFilingCopy);
        Assert.Equal(copy.Reference, kept.Reference);
        Assert.Equal(copy.LineIds.Order(), kept.LineIds.Order());
        Assert.Equal((2, before.HiddenCopyCount), (after.HiddenLineCount, after.HiddenCopyCount));
        Assert.Equal(2, before.HiddenLineCount);
    }

    /// <summary>Outside Texas an agency's screens may show true names: nothing was kept from anybody, so nothing is once the line is carried out.</summary>
    [Fact]
    public async Task With_true_names_on_its_screens_an_agency_shows_the_line_to_whoever_can_open_the_report()
    {
        var r = await SharedReportAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.VictimId, r.VictimEntry);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.Off));

        AsReader();
        var line = Assert.Single((await GetAsync(orderId)).ScopeLines);
        Assert.Equal((true, (Guid?)r.IncidentId, (Guid?)r.VictimId), (line.Readable, line.RecordId, line.PersonNameId));
        Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == r.IncidentId && c.ScopeLineId == line.Id);
    }

    [Fact]
    public async Task A_report_whose_victims_name_the_reader_sees_is_shown_with_what_was_decided()
    {
        var (r, _) = await ReportAsync(CourtOrders.IncidentRecord);
        var orderId = await AboutAsync(VictimName);
        await SetAsideAsync(orderId, (CourtOrders.IncidentRecord, r.IncidentId));
        async Task ShownAsync()
        {
            Assert.Equal([r.VictimId], Assert.Single((await CandidatesAsync(orderId)).Candidates, c => c.RecordId == r.IncidentId).PersonNameIds!);
            Assert.True(Assert.Single((await GetAsync(orderId)).SetAsides).Readable);
        }

        // Whoever wrote the report, with the right to the names on their own.
        ActWith(Clerk, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        await ShownAsync();
        ActAs(Supervisor, AgencyA);
        TellsNothingOf(r.IncidentId, await CandidatesAsync(orderId));

        AsHolder();
        Guid pseudonym;
        await using (var db = CreateDb())
            pseudonym = await db.VictimPseudonyms.Where(p => p.InvolvementId == r.VictimEntry).Select(p => p.Id).SingleAsync();
        await Send(new WithdrawVictimPseudonymCommand(pseudonym, null, "Entered by mistake"));
        AsReader();
        await ShownAsync();
    }

    /// <summary>D17: only an order for mistaken identity says who is on an arrest, so only there is what was decided on one kept back, and nothing says why.</summary>
    [Fact]
    public async Task An_arrest_set_aside_under_mistaken_identity_is_hidden_and_its_refusal_says_nothing_of_a_victim()
    {
        var r = await SharedReportAsync();
        var mistaken = await AboutAsync(SubjectName, CourtOrderKinds.TexasExpunctionIdentity);
        var removes = await AboutAsync(SubjectName);
        foreach (var orderId in new[] { mistaken, removes })
            await SetAsideAsync(orderId, (CourtOrders.ArrestRecord, r.ArrestId));
        var aside = Assert.Single((await GetAsync(mistaken)).SetAsides);
        Assert.True(aside.Readable);

        AsReader();
        Assert.Single((await CandidatesAsync(removes)).Candidates, c => c.RecordId == r.ArrestId);
        Assert.True(Assert.Single((await GetAsync(removes)).SetAsides).Readable);
        TellsNothingOf(r.ArrestId, await CandidatesAsync(mistaken));
        TellsNothingOf(r.ArrestId, await GetAsync(mistaken));
        await NotFoundAsync(() => Send(new RemoveCourtOrderSetAsideCommand(mistaken, null, aside.Id)));

        // Somebody who reads arrests, and not the report that protects the victim.
        AsReader(Permissions.IncidentRead);
        var another = await AboutAsync(SubjectName, CourtOrderKinds.TexasExpunctionIdentity);
        foreach (var decide in new Func<Task>[]
                 {
                     () => SetAsideAsync(another, (CourtOrders.ArrestRecord, r.ArrestId)),
                     () => LineAsync(another, r.ArrestId, r.PersonId),
                 })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(decide);
            Assert.Equal(CourtOrders.PseudonymCode, refused.Code);
            Assert.StartsWith("Something about this arrest is kept from you.", refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("victim", refused.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pseudonym", refused.Message, StringComparison.OrdinalIgnoreCase);
        }
        // Of the report itself the refusal speaks as it did, also with the arrest beside it: whoever is told can open it.
        AsReader();
        Assert.StartsWith("A victim on this record's report", (await Assert.ThrowsAsync<DomainException>(() => SetAsideAsync(
            another, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)))).Message, StringComparison.Ordinal);
    }
}

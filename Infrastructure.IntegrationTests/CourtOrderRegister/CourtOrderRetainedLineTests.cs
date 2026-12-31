using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A record that an order to destroy lets the agency keep, closed to ordinary use (roadmap 1.20 PR 7b-3; decisions D16, D21 and D31 and amendments B3, B7, B8,
/// B11 and B15 of <c>Documents/specs/3.3-sealing-and-expunction.md</c>): its line says what lifts the retention and when it is looked at again; a custodian
/// of records confirms and carries out the whole order; one transaction removes the other records and seals this one; and the line holds the seal like a
/// line of an order that seals.
/// </summary>
public sealed class CourtOrderRetainedLineTests : CourtOrderRetainedLineHarness
{
    public CourtOrderRetainedLineTests() => AsCustodian();

    [Fact]
    public async Task A_scope_is_not_declared_until_the_closed_line_says_what_lifts_the_retention_and_when_it_is_looked_at_again()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await RetainingAsync(removed, kept);

        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(order.OrderId))).Code);
        // A day, or that the order gives none: one of the two, and never both.
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, LiftCondition, null)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, LiftCondition, ReviewOn, true)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, order.LineId, " ", ReviewOn)));
        // Only a record retained and closed has such terms.
        var other = (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id != order.LineId).Id;
        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SetCourtOrderRetainedLineTermsCommand(order.OrderId, null, other, LiftCondition, ReviewOn)))).Code);

        await SayTermsAsync(order);
        await ConfirmAsync(order.OrderId);
        var line = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.Equal((LiftCondition, ReviewOn, false), (line.LiftCondition, line.ReviewOn!.Value, line.NoReviewDate));

        // Said again, the terms open the confirmed scope: a custodian confirmed those that stood.
        await SayTermsAsync(order, noReviewDate: true);
        Assert.Equal(CourtOrders.Received, (await GetAsync(order.OrderId)).Status);
    }

    [Fact]
    public async Task Only_a_custodian_of_records_confirms_and_carries_out_an_order_that_keeps_a_record_closed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var order = await RetainingAsync(removed, kept);
        await SayTermsAsync(order);

        // Whoever works the register writes the scope and declares it; they do not confirm it, whatever the agency holds (B3).
        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(order.OrderId))).Code);
        var read = await GetAsync(order.OrderId);
        Assert.Equal((true, true, false), (read.NeedsCustodian, read.ConfirmedByCustodian, read.CanBeConfirmedByCaller));
        AsCustodian();
        await Send(new ReopenCourtOrderScopeCommand(order.OrderId, null));
        await ConfirmAsync(order.OrderId);
        await ReadTextsAsync(order.OrderId);

        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, (await RefusedAsync(order.OrderId)).Code);
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        AsCustodian();
        await CarryOutAsync(order.OrderId);
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
    }

    [Fact]
    public async Task Carrying_it_out_removes_one_record_and_seals_the_other_in_one_transaction_and_the_journal_says_both()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);

        await CarryOutAsync(order.OrderId);

        await using (var db = CreateDb())
        {
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == removed.ArrestId));
            Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == kept.ArrestId));
        }
        Assert.Equal(Sealed, await MarksOfAsync(kept.ArrestId));
        var stored = await OrderInDbAsync(order.OrderId);
        Assert.Equal(CourtOrders.CarriedOut, stored.Status);
        var line = stored.ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { WasSealed: true, KeepsClosed: true, JournalEntryId: not null });
        Assert.True(stored.HoldsSeal(line));
        // What the custodian decided the name does not keep is emptied, and kept on the line for the day the retention ends (B7).
        Assert.Null((await NameAsync(kept.NameId)).FbiNumber);
        Assert.Equal(Fbi, Assert.Single(line.NameFields).Kept);

        // One write of the journal, before the commit: the removal in its own form, the closed record in the seal's, under the order that removes.
        var journal = (await JournalAsync()).Where(e => e.OrderId == order.OrderId).ToList();
        Assert.Equal(2, journal.Count);
        var seal = Assert.Single(journal, e => e.LineId == order.LineId);
        Assert.Equal((CourtOrders.Seal, CourtOrderJournalEntry.FormatOfSeal), (seal.Disposition, seal.Format));
        Assert.Equal(line.JournalEntryId, seal.Id);
        Assert.Equal(CourtOrders.Remove, Assert.Single(journal, e => e.LineId != order.LineId).Disposition);
        Assert.Single(journal.Select(e => e.WrittenAtUtc).Distinct());

        // To everybody else the order is still there, and its closed line says nothing: not its record, its clause or its terms (D16, D21).
        AsClerk();
        var shown = (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(shown is { Readable: false, RecordId: null, Note: null, RetainClosed: null });
        AsCustodian();
        Assert.True((await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId) is { Readable: true, Note: Clause });
    }

    [Fact]
    public async Task What_stands_in_the_way_of_the_closed_line_stops_the_whole_order_and_nothing_is_removed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept);

        // The name got a number since the custodian decided: nobody decided that one, so nothing goes and nothing is sealed.
        await SetNameFieldsAsync(kept.NameId, Fbi, local: "L-4471");
        Assert.Equal(CourtOrders.NameFieldsCode, (await RefusedAsync(order.OrderId)).Code);
        await using var db = CreateDb();
        Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == removed.ArrestId));
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        Assert.Empty((await JournalAsync()).Where(e => e.OrderId == order.OrderId));
    }

    [Fact]
    public async Task A_closed_line_whose_record_is_gone_refuses_the_whole_order_and_is_named_by_its_place()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var citation = await CitationAsync(kept.NameId, "CT-26-KEEP");
        var order = await RetainingAsync(removed, kept);
        var citationLine = await Send(new AddCourtOrderScopeLineCommand(order.OrderId, null, CourtOrders.CitationRecord, citation, CourtOrders.Retain,
            Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says."));
        await SayTermsAsync(order);
        await SayTermsAsync(order with { LineId = citationLine }, noReviewDate: true);
        await ConfirmAsync(order.OrderId);
        await ReadTextsAsync(order.OrderId);
        await using (var db = CreateDb())
            await db.Citations.IgnoreQueryFilters().Where(c => c.Id == citation).ExecuteDeleteAsync();

        var refused = await RefusedAsync(order.OrderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        // What stands in the way of a line whose record cannot be opened is told to nobody (D25): only that something does, and at which line.
        Assert.Contains("Line 3: Something stands in its way.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Line 1", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Line 2", refused.Message, StringComparison.Ordinal);
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
    }

    [Fact]
    public async Task A_closed_line_holds_the_seal_when_an_order_that_sealed_the_same_record_is_lifted()
    {
        var order = await RetainedAsync();
        // The court sealed the same arrest by an order of its own, carried out after this one.
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, order.Kept.ArrestId));
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));

        await LiftSealAsync(sealing);

        // The retained line has not ended: the record stays closed (B11 (1)).
        Assert.True((await OrderInDbAsync(sealing)).IsLifted);
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));
    }

    /// <summary>Whether the arrest is ordered away, and whether it is sealed, as what is sent for a booking is decided on.</summary>
    private async Task<(bool OrderedAway, bool Sealed)> ForBookingAsync(Guid arrestId)
    {
        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        using var system = SystemAccess.Begin();
        var settings = await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None);
        var facts = (await ArrestForBookingReader.StatesAsync(db, settings, AgencyA, [arrestId], CancellationToken.None)).Single().Facts;
        return (facts.OrderedAway, facts.Sealed);
    }

    private async Task<CourtOrderRetainedDto> RetainedOfAsync(Retaining order) =>
        (await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId).Retained!;

    [Fact]
    public async Task The_end_of_a_retained_line_is_asked_by_a_custodian_confirmed_by_a_second_and_gives_the_record_back()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);
        await CarryOutAsync(order.OrderId);
        Assert.True(await RetainedOfAsync(order) is { LiftCondition: LiftCondition, EndAskedAs: null, EndedAs: null, CanConfirmEnd: false, EndToRepeat: false });
        Assert.Equal((true, true), await ForBookingAsync(kept.ArrestId));

        // Nobody but a custodian of records asks for it, takes it back or confirms it.
        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, (await Assert.ThrowsAsync<DomainException>(() => AskEndAsync(order))).Code);
        AsCustodian();
        // A retained record is not removed from here: that takes an order of its own (PR 7b-4).
        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(() => AskEndAsync(order, CourtOrders.EndedAsRemoved))).Code);
        await AskEndAsync(order);
        var version = Guid.Parse((await GetAsync(order.OrderId)).Version);
        Assert.True(await RetainedOfAsync(order) is { EndAskedAs: CourtOrders.EndedAsLifted, EndAuthority: NewCharge, EndAsked: not null, CanConfirmEnd: false });
        AsClerk();
        Assert.Equal(CourtOrders.NoCustodianCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmCourtOrderRetainedLineEndCommand(order.OrderId, version, order.LineId)))).Code);
        Assert.Equal(CourtOrders.NoCustodianCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new CancelCourtOrderRetainedLineEndCommand(order.OrderId, null, order.LineId)))).Code);

        // Whoever asked does not confirm, unless the agency allows it (D32).
        AsCustodian();
        Assert.Equal("court-order.second-person", (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmCourtOrderRetainedLineEndCommand(order.OrderId, version, order.LineId)))).Code);
        await Send(new CancelCourtOrderRetainedLineEndCommand(order.OrderId, null, order.LineId));
        Assert.Null((await RetainedOfAsync(order)).EndAskedAs);
        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));

        await AskEndAsync(order);
        ActAs(Supervisor, AgencyA);
        Assert.True((await RetainedOfAsync(order)).CanConfirmEnd);
        AsCustodian();
        await ConfirmEndAsync(order);

        // The seal is off, the name has back what the line kept of it, and the journal says that the line ended (B7, B11).
        Assert.Equal((None, Fbi), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        var stored = await OrderInDbAsync(order.OrderId);
        var line = stored.ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { EndedAs: CourtOrders.EndedAsLifted, EndedAtUtc: not null, KeepsClosed: false, EndAskedAs: null, ReviewOn: null });
        Assert.Equal((Clause, LiftCondition, NewCharge), (line.Note, line.LiftCondition, line.EndAuthority));
        Assert.Empty(line.NameFields);
        Assert.False(stored.HoldsSeal(line));
        Assert.Equal(CourtOrders.CarriedOut, stored.Status);
        var lifted = Assert.Single(await JournalAsync(), e => e.Disposition == CourtOrderJournalEntry.Lifted);
        Assert.Equal((order.OrderId, order.LineId, line.EndJournalEntryId), (lifted.OrderId, lifted.LineId, lifted.Id));
        Assert.True(await RetainedOfAsync(order) is { EndedAs: CourtOrders.EndedAsLifted, Ended: not null, CanConfirmEnd: false });

        // The arrest is in ordinary use again: nothing orders it away from what is sent for a booking.
        Assert.Equal((false, false), await ForBookingAsync(kept.ArrestId));

        // It ended once: nothing more is asked of it. What it said stays a custodian's to read.
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => AskEndAsync(order))).Code);
        AsClerk();
        Assert.False((await GetAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId).Readable);
    }

    [Fact]
    public async Task The_candidates_never_say_which_record_was_the_retained_one_to_anybody_but_a_custodian()
    {
        // The order's own person, so that its search finds the retained arrest.
        var kept = await ArrestAsync("AR-26-RT1");
        var removed = await ArrestAsync("AR-26-RT2", "Harrowgate", "Linus", new DateTime(1988, 7, 3));
        await WithoutTextAsync(kept.IncidentId);
        await WithoutTextAsync(removed.IncidentId);
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        async Task<(bool Shown, int Hidden)> SeenAsync()
        {
            var read = (await Send(new GetCourtOrderCandidatesQuery(order.OrderId)))!;
            return (read.Candidates.Any(c => c.RecordId == kept.ArrestId), read.HiddenCount);
        }
        AsClerk();
        var inForce = await SeenAsync();
        Assert.False(inForce.Shown);
        AsCustodian();
        Assert.True((await SeenAsync()).Shown);

        await AskEndAsync(order);
        await ConfirmEndAsync(order);

        // The arrest is in ordinary use, and a clerk opens it like any other. That it was the one the order let the agency keep is still not theirs to read.
        Assert.Equal(None, await MarksOfAsync(kept.ArrestId));
        Assert.True((await SeenAsync()).Shown);
        AsClerk();
        Assert.NotNull(await Send(new GetArrestByIdQuery(kept.ArrestId)));
        Assert.Equal(inForce, await SeenAsync());
    }

    /// <summary>A case has no mark of its own: it is closed by its report's, so its line cannot be the last one left (default 13).</summary>
    [Fact]
    public async Task A_reports_line_does_not_end_while_the_line_of_its_case_keeps_the_case_closed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var caseId = await OpenCaseAsync(kept.IncidentId);
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        async Task<Retaining> RetainAsync(string type, Guid recordId)
        {
            var line = new Retaining(orderId, removed, kept, await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Retain,
                Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says.")));
            await SayTermsAsync(line);
            return line;
        }
        var report = await RetainAsync(CourtOrders.IncidentRecord, kept.IncidentId);
        var ofCase = await RetainAsync(CourtOrders.CaseRecord, caseId);
        await DecideKeptNameFieldsAsync(report, clear: true);
        await DecideKeptNameFieldsAsync(ofCase, clear: true);
        // What closes with the report is shown before the scope is confirmed (B15 (g)): the arrest on it stays, and no longer shows it.
        var closes = (await Send(new GetCourtOrderClosesWithQuery(orderId)))!;
        var closing = Assert.Single(closes.Reports);
        Assert.Equal((kept.IncidentId, caseId, kept.ArrestId), (closing.IncidentId, closing.Case?.CaseId, Assert.Single(closing.LoseTheirReport).RecordId));
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await LeaveEveryTextAsync(orderId);
        await CarryOutAsync(orderId);
        async Task<bool> ClerkOpensTheCaseAsync()
        {
            AsClerk();
            var opened = await Send(new GetCaseByIdQuery(caseId));
            AsCustodian();
            return opened is not null;
        }
        Assert.Equal(Sealed, await MarksOfAsync(kept.IncidentId));
        Assert.False(await ClerkOpensTheCaseAsync());
        var inspections = (Report: await InspectionOfAsync(CourtOrders.IncidentRecord, kept.IncidentId), Case: await InspectionOfAsync(CourtOrders.CaseRecord, caseId));
        async Task<(string, string)> InspectionsAsync() => ((await GetAsync(inspections.Report)).Status, (await GetAsync(inspections.Case)).Status);

        // Ended first, the report's line would open a case that the register says is closed.
        var refused = await Assert.ThrowsAsync<DomainException>(() => AskEndAsync(report));
        Assert.Equal(CourtOrders.CaseAloneCode, refused.Code);
        Assert.Contains("End the case's line first", refused.Message, StringComparison.Ordinal);

        // The case's line ends, and its case stays closed with its report.
        await AskEndAsync(ofCase);
        await ConfirmEndAsync(ofCase);
        Assert.Equal(Sealed, await MarksOfAsync(kept.IncidentId));
        Assert.False(await ClerkOpensTheCaseAsync());
        // It is sealed by its report still, so an order that lets somebody see it stays open (B12 (3)).
        Assert.Equal((CourtOrders.CarriedOut, CourtOrders.CarriedOut), await InspectionsAsync());

        // Then the report's, and both are in ordinary use, with what the seal had emptied of the name.
        await AskEndAsync(report);
        await ConfirmEndAsync(report);
        Assert.Equal((None, Fbi), (await MarksOfAsync(kept.IncidentId), (await NameAsync(kept.NameId)).FbiNumber));
        Assert.True(await ClerkOpensTheCaseAsync());
        Assert.Equal((CourtOrders.Verified, CourtOrders.Verified), await InspectionsAsync());
    }

    /// <summary>
    /// What the custodian is shown before they confirm says of no record the order removes that it stays, or that it only closes: an arrest on the report that is
    /// kept closed, and the filings against the person, wherever the carry-out takes them.
    /// </summary>
    /// <param name="how">What the order does with the person's other report, whose case has a filing that names no arrest.</param>
    [Theory]
    [InlineData("whole")]
    [InlineData("arrest alone")]
    [InlineData("person taken out")]
    public async Task What_closes_with_a_report_kept_closed_leaves_out_what_the_order_removes(string how)
    {
        AsCustodian();
        var (removed, kept) = await TwoArrestsAsync();
        // The person has a second arrest, on the report that is kept closed.
        var number = await Send(new CreateArrestCommand(removed.NameId, DateTime.UtcNow.Date.AddDays(-20).AddHours(10), [kept.IncidentNumber], "AR-26-RT3"));
        Guid second;
        await using (var db = CreateDb())
            second = await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
        var keptCase = await OpenCaseAsync(kept.IncidentId);
        var closes = await DraftFilingAsync(keptCase, kept.NameId, kept.ArrestId);
        var goesWithTheArrest = await DraftFilingAsync(keptCase, removed.NameId, second);
        var removedCase = await OpenCaseAsync(removed.IncidentId);
        var goes = await DraftFilingAsync(removedCase, removed.NameId, null);
        // And is on a third report as a suspect, which the order takes them out of, and whose case it says to keep.
        var third = await CreateIncidentAsync();
        await WithoutTextAsync(third);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, third, removed.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var thirdCase = await OpenCaseAsync(third);
        var stays = await DraftFilingAsync(thirdCase, removed.NameId, null);

        var orderId = await LogAsync(Today.AddDays(-5));
        Task<Guid> AddAsync(string type, Guid recordId, string disposition, Guid? person = null, bool? closed = null) => Send(new AddCourtOrderScopeLineCommand(
            orderId, null, type, recordId, disposition, person, disposition == CourtOrders.Remove ? null : Clause, closed, "Adviser: as the order says."));
        await AddAsync(CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove);
        await AddAsync(CourtOrders.ArrestRecord, second, CourtOrders.Remove);
        foreach (var (type, recordId) in new[] { (CourtOrders.IncidentRecord, kept.IncidentId), (CourtOrders.CaseRecord, keptCase) })
        {
            var line = new Retaining(orderId, removed, kept, await AddAsync(type, recordId, CourtOrders.Retain, closed: true));
            await SayTermsAsync(line);
            await DecideKeptNameFieldsAsync(line, clear: false);
        }
        if (how != "arrest alone")
            foreach (var (type, recordId) in new[] { (CourtOrders.IncidentRecord, removed.IncidentId), (CourtOrders.CaseRecord, removedCase) })
                await (how == "whole" ? AddAsync(type, recordId, CourtOrders.Remove) : AddAsync(type, recordId, CourtOrders.Obliterate, removed.NameId));
        await AddAsync(CourtOrders.IncidentRecord, third, CourtOrders.Obliterate, removed.NameId);
        await AddAsync(CourtOrders.CaseRecord, thirdCase, CourtOrders.Retain, closed: false);

        var shown = (await Send(new GetCourtOrderClosesWithQuery(orderId)))!;
        var report = Assert.Single(shown.Reports);
        Assert.Equal(kept.ArrestId, Assert.Single(report.LoseTheirReport).RecordId);
        Assert.Equal(closes, Assert.Single(report.Case!.Filings).FilingId);
        Assert.Equal((stays, 0), (Assert.Single(shown.FilingsThatStay).FilingId, shown.FilingsThatStayNotShown));

        // And so it is once the order is carried out.
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);
        await LeaveEveryTextAsync(orderId);
        await CarryOutAsync(orderId);
        await using var read = CreateDb();
        var left = await read.CaseFilings.IgnoreQueryFilters().Select(f => f.Id).ToListAsync();
        Assert.Equal(new[] { closes, stays }.Order(), left.Order());
        Assert.DoesNotContain(left, id => id == goes || id == goesWithTheArrest);
        Assert.Equal(Sealed, await MarksOfAsync(kept.IncidentId));
    }

    /// <summary>An order that lets a prosecutor see one record that is closed, opened.</summary>
    private async Task<Guid> InspectionOfAsync(string type, Guid recordId)
    {
        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, new DateOnly(1990, 4, 12),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Inspection: new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, "Example County District Attorney", "Review before a hearing", Today.AddDays(30), null)))).Id;
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Inspect));
        await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));
        return orderId;
    }

    /// <summary>A case has no mark but its report's, so a line that says it stays in ordinary use beside a report that is closed says what is not so.</summary>
    [Fact]
    public async Task A_case_is_not_kept_in_ordinary_use_while_the_order_keeps_its_report_closed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var caseId = await OpenCaseAsync(kept.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        Task<Guid> RetainAsync(string type, Guid recordId, bool closed) => Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Retain,
            Note: Clause, RetainClosed: closed, Instruction: "Adviser: as the order says."));
        Task ChangeAsync(Guid lineId, bool closed) => Send(new ChangeCourtOrderScopeLineCommand(orderId, null, lineId, CourtOrders.Retain, null, Clause,
            RetainClosed: closed, Instruction: "Adviser: as the order says."));

        // Its report first: refused when it is put on the order, and when a line that keeps it closed is changed.
        var report = await RetainAsync(CourtOrders.IncidentRecord, kept.IncidentId, closed: true);
        await SayTermsAsync(new Retaining(orderId, removed, kept, report));
        var refused = await Assert.ThrowsAsync<DomainException>(() => RetainAsync(CourtOrders.CaseRecord, caseId, closed: false));
        Assert.Equal(CourtOrders.CaseAloneCode, refused.Code);
        Assert.Contains("which this order keeps closed", refused.Message, StringComparison.Ordinal);
        var ofCase = await RetainAsync(CourtOrders.CaseRecord, caseId, closed: true);
        Assert.Equal(CourtOrders.CaseAloneCode, (await Assert.ThrowsAsync<DomainException>(() => ChangeAsync(ofCase, closed: false))).Code);

        // Both in ordinary use says no more than is so. The report closed afterwards makes the case's line untrue, and the scope is not declared.
        await ChangeAsync(report, closed: false);
        await ChangeAsync(ofCase, closed: false);
        await ChangeAsync(report, closed: true);
        await SayTermsAsync(new Retaining(orderId, removed, kept, report));
        await DecideKeptNameFieldsAsync(new Retaining(orderId, removed, kept, report), clear: false);
        Assert.Equal(CourtOrders.CaseAloneCode, (await Assert.ThrowsAsync<DomainException>(() => ConfirmAsync(orderId))).Code);
        await ChangeAsync(ofCase, closed: true);
        await SayTermsAsync(new Retaining(orderId, removed, kept, ofCase));
        await DecideKeptNameFieldsAsync(new Retaining(orderId, removed, kept, ofCase), clear: false);
        await ConfirmAsync(orderId);
    }

    /// <summary>A print of a record kept closed says so on every page, with the law of the order that keeps it.</summary>
    [Fact]
    public async Task A_print_of_a_record_kept_closed_is_marked_with_the_orders_law_until_its_line_ends()
    {
        var order = await RetainedAsync();
        var law = CourtOrderKinds.FindAny(CourtOrderKinds.TexasExpunction)!.Authority!;

        Assert.EndsWith($"Sealed by court order ({law}). For the custodian of records only. Not for release.",
            (await Send(new PrintArrestReportCommand(order.Kept.ArrestId))).Header.Marking);

        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.DoesNotContain("Sealed", (await Send(new PrintArrestReportCommand(order.Kept.ArrestId))).Header.Marking);
    }

    /// <summary>
    /// What was emptied of a name is not put back while another record of the same person is sealed (B7): the line that ends hands it to the order that seals
    /// the other record, and an order that is lifted hands it to the line that keeps its record closed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_kept_of_a_name_goes_to_whichever_still_seals_a_record_of_the_same_person(bool lineFirst)
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var contact = await ContactAsync(kept.NameId);
        Guid sealing;
        Retaining order;
        if (lineFirst)
        {
            order = await ConfirmedRetainingAsync(removed, kept, clear: true);
            await CarryOutAsync(order.OrderId);
            sealing = await SealedAsync((CourtOrders.FieldContactRecord, contact));
        }
        else
        {
            sealing = await SealingAsync((CourtOrders.FieldContactRecord, contact));
            await ClearEveryNameFieldAsync(sealing);
            await CarryOutAsync(sealing);
            order = await ConfirmedRetainingAsync(removed, kept);
            await CarryOutAsync(order.OrderId);
        }
        async Task EndAsync()
        {
            await AskEndAsync(order);
            await ConfirmEndAsync(order);
        }
        async Task<string?> KeptByAsync(Guid orderId, Guid recordId) =>
            (await OrderInDbAsync(orderId)).ScopeLines.Single(l => l.RecordId == recordId).NameFields.SingleOrDefault(f => f.Kept is not null)?.Kept;

        await (lineFirst ? EndAsync() : LiftSealAsync(sealing));

        Assert.Equal((lineFirst ? None : Sealed, lineFirst ? Sealed : None), (await MarksOfAsync(kept.ArrestId), await MarksOfAsync(contact)));
        Assert.Null((await NameAsync(kept.NameId)).FbiNumber);
        Assert.Equal(lineFirst ? (null, Fbi) : (Fbi, null), (await KeptByAsync(order.OrderId, kept.ArrestId), await KeptByAsync(sealing, contact)));

        await (lineFirst ? LiftSealAsync(sealing) : EndAsync());
        Assert.Equal(Fbi, (await NameAsync(kept.NameId)).FbiNumber);
    }

    [Fact]
    public async Task A_text_left_as_it_is_beside_two_closed_records_is_counted_until_the_last_of_them_is_in_ordinary_use()
    {
        var (removed, kept) = await TwoArrestsAsync();
        var citation = await CitationAsync(kept.NameId, "CT-26-SAME", kept.IncidentNumber);
        AsCustodian();
        var order = await RetainingAsync(removed, kept);
        var other = order with
        {
            LineId = await Send(new AddCourtOrderScopeLineCommand(order.OrderId, null, CourtOrders.CitationRecord, citation, CourtOrders.Retain,
                Note: Clause, RetainClosed: true, Instruction: "Adviser: as the order says.")),
        };
        await SayTermsAsync(order);
        await SayTermsAsync(other);
        await DecideKeptNameFieldsAsync(order, clear: false);
        await DecideKeptNameFieldsAsync(other, clear: false);
        await SayAsync(kept.IncidentId, "Linus Harrowgate was cited and arrested at the gate.");
        await ConfirmAsync(order.OrderId);
        Assert.Equal(1, await LeaveEveryTextAsync(order.OrderId));
        await CarryOutAsync(order.OrderId);
        Assert.Equal(1, (await GetAsync(order.OrderId)).TextsLeftAsTheyAre);
        await using var db = CreateDb();
        var under = (await db.CourtOrderTextReviews.AsNoTracking().SingleAsync(r => r.OrderId == order.OrderId)).LineId;
        var (first, last) = under == order.LineId ? (order, other) : (other, order);

        // The report's one text stands beside both: with the line it is stored under ended, it still speaks of the other record's person.
        await AskEndAsync(first);
        await ConfirmEndAsync(first);
        Assert.Equal(1, (await GetAsync(order.OrderId)).TextsLeftAsTheyAre);

        await AskEndAsync(last);
        await ConfirmEndAsync(last);
        Assert.Null((await GetAsync(order.OrderId)).TextsLeftAsTheyAre);
        Assert.False(await db.CourtOrderTextReviews.AsNoTracking().AnyAsync(r => r.OrderId == order.OrderId));
    }

    [Fact]
    public async Task The_end_of_a_line_leaves_the_seal_where_an_order_that_seals_the_same_record_holds_it()
    {
        var order = await RetainedAsync();
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, order.Kept.ArrestId));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderConfirmation, CourtOrders.SameUserMayConfirm));

        await AskEndAsync(order);
        await Send(new ConfirmCourtOrderRetainedLineEndCommand(order.OrderId, Guid.Parse((await GetAsync(order.OrderId)).Version), order.LineId));

        // The line ended, and the court's own seal stays (B11 (1)); when that is lifted the record is in ordinary use.
        Assert.False((await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId).KeepsClosed);
        Assert.Equal(Sealed, await MarksOfAsync(order.Kept.ArrestId));
        await LiftSealAsync(sealing);
        Assert.Equal(None, await MarksOfAsync(order.Kept.ArrestId));
    }

    [Fact]
    public async Task Nothing_ends_while_the_read_models_are_rebuilt_or_when_the_journal_cannot_be_written()
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);
        await CarryOutAsync(order.OrderId);
        await AskEndAsync(order);
        var version = Guid.Parse((await GetAsync(order.OrderId)).Version);
        ActAs(Supervisor, AgencyA);
        var confirm = new ConfirmCourtOrderRetainedLineEndCommand(order.OrderId, version, order.LineId);

        using (RebuildReadModelsHandler.Begin(JurisdictionId))
            Assert.Equal("court-order.busy", (await Assert.ThrowsAsync<DomainException>(() => Send(confirm))).Code);
        Executor.JournalFails = new IOException("No space left on device");
        await Assert.ThrowsAnyAsync<Exception>(() => Send(confirm));
        Executor.JournalFails = null;

        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        var line = (await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(line is { KeepsClosed: true, EndJournalEntryId: null });
        Assert.Equal(Fbi, Assert.Single(line.NameFields).Kept);

        await Send(confirm);
        Assert.Equal((None, Fbi), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
    }

    [Fact]
    public async Task The_custodians_queue_lists_a_line_whose_day_has_come_whose_end_waits_or_whose_person_is_arrested_again()
    {
        var order = await RetainedAsync();
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));

        // The day to look again comes.
        await Send(new SetCourtOrderRetainedLineReviewCommand(order.OrderId, null, order.LineId, Today.AddDays(-1)));
        var due = Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal((order.OrderId, order.LineId, 2), (due.OrderId, due.LineId, due.Line));
        Assert.True(due is { ReviewDue: true, EndWaits: false, EndToRepeat: false, NewMatches: 0 });
        // The custodian looked, and the order gives no other day: nothing waits.
        await Send(new SetCourtOrderRetainedLineReviewCommand(order.OrderId, null, order.LineId, null, NoReviewDate: true));
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal(CourtOrders.RetainedLineCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new SetCourtOrderRetainedLineReviewCommand(order.OrderId, null, order.LineId, null)))).Code);

        // The order's person is arrested again: its search finds what nobody decided on (D8).
        await ArrestAsync("AR-26-RT3");
        Assert.True(Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery())) is { ReviewDue: false, NewMatches: 1 });

        // An end that waits for its second person is listed too, and no longer once it is confirmed.
        await AskEndAsync(order);
        Assert.True(Assert.Single(await Send(new GetCourtOrderRetainedLinesQuery())).EndWaits);
        // Nobody else is shown the queue, or may change the day.
        AsClerk();
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new GetCourtOrderRetainedLinesQuery()));
        Assert.Equal(CourtOrders.NoCustodianCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new SetCourtOrderRetainedLineReviewCommand(order.OrderId, null, order.LineId, Today.AddDays(30))))).Code);
        AsCustodian();
        await ConfirmEndAsync(order);
        Assert.Empty(await Send(new GetCourtOrderRetainedLinesQuery()));
    }
}

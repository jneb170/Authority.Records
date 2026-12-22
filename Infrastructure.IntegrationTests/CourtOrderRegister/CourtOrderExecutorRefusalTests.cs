using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The orders the executor refuses (roadmap 1.20 PR 4b, D31): whatever it cannot finish, or cannot be sure of, refuses the whole
/// order, says which line, and changes nothing at all.
/// </summary>
public sealed class CourtOrderExecutorRefusalTests : CourtOrderExecutorHarness
{
    /// <summary>Refused for its lines; what is said names a line by its place and nothing of the record or the person (D25).</summary>
    private async Task<string> LineRefusedAsync(Guid orderId)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.StartsWith("The order was not carried out, and nothing was deleted. Line ", refused.Message, StringComparison.Ordinal);
        Assert.All((string[])["Quillfeather", "Marlowe", "AR-26", "CT-26", "26-H"], s => Assert.DoesNotContain(s, refused.Message, StringComparison.OrdinalIgnoreCase));
        await using var accounts = CreateAccountsDb();
        Assert.Empty(await accounts.CourtOrderJournalEntries.ToListAsync());
        return refused.Message;
    }

    private async Task<Record> WithoutTextArrestAsync(string number = "AR-26-CO1", string last = "Quillfeather", string first = "Marlowe")
    {
        var r = await ArrestAsync(number, last, first);
        await WithoutTextAsync(r.IncidentId);
        return r;
    }

    [Fact]
    public async Task Text_on_a_report_that_stays_refuses_the_order_until_somebody_can_read_it()
    {
        var described = await ArrestAsync(); // the incident's own description
        Assert.Contains("Line 1: A record that stays has text", await LineRefusedAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, described.ArrestId))),
            StringComparison.Ordinal);

        var told = await WithoutTextArrestAsync("AR-26-CO2", "Fennimore", "Fenn");
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, told.IncidentId, "Report", "Fennimore ran."));
        Assert.Contains("Line 1: A record that stays has text", await LineRefusedAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, told.ArrestId))),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_line_that_asks_for_something_not_built_refuses_the_whole_order_and_is_named_by_its_place()
    {
        var r = await WithoutTextArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-KEEP");
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.CitationRecord, citation, CourtOrders.Retain,
            Note: "Paragraph 6 of the order.", RetainClosed: true));
        await ConfirmAsync(orderId);

        var said = await LineRefusedAsync(orderId);
        Assert.Contains("Line 2: What it asks for cannot be carried out yet.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("Line 1", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_a_confirmed_final_order_off_hold_at_the_scope_shown_is_carried_out()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await LogAsync(finalOn: null);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        Assert.Equal("court-order.status", (await RefusedAsync(orderId)).Code);
        await ConfirmAsync(orderId);
        Assert.Equal("court-order.date", (await RefusedAsync(orderId)).Code);

        var final = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var stale = await Assert.ThrowsAsync<DomainException>(() => Send(new CarryOutCourtOrderCommand(final, Guid.NewGuid())));
        Assert.Equal("court-order.scope.stale", stale.Code);
        await Send(new HoldCourtOrderCommand(final, null, CourtOrders.AppealPending));
        Assert.Equal("court-order.hold", (await RefusedAsync(final)).Code);
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [Fact]
    public async Task Another_agencys_order_is_not_found()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var version = Guid.Parse((await GetAsync(orderId)).ScopeVersion);
        var before = await ContentAsync();

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Send(new CarryOutCourtOrderCommand(orderId, version)));
        ActAs(UserA, AgencyA);

        Assert.Equal(CourtOrderRules.NotFound, refused.Message);
        Assert.Equal(before, await ContentAsync());
    }

    [Fact]
    public async Task A_visitor_of_the_demo_deletes_nothing_from_it()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        ActAsDemoVisitor();
        Assert.Equal("court-order.demo", (await RefusedAsync(orderId)).Code);
    }

    [Fact]
    public async Task A_record_found_since_the_scope_was_confirmed_is_decided_first()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CitationAsync(r.NameId, "CT-26-LATE");

        Assert.Equal("court-order.candidates-undecided", (await RefusedAsync(orderId)).Code);
    }

    [Fact]
    public async Task Nothing_is_carried_out_while_the_read_models_are_being_rebuilt()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        using (RebuildReadModelsHandler.Begin(JurisdictionId))
            Assert.Equal("court-order.busy", (await RefusedAsync(orderId)).Code);

        await CarryOutAsync(orderId);
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [Fact]
    public async Task A_name_record_that_anything_still_refers_to_is_not_removed()
    {
        var r = await WithoutTextArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, r.NameId));
        Assert.Contains("Line 1: Something that stays still refers to it.", await LineRefusedAsync(orderId), StringComparison.Ordinal);

        // With the arrest on the order too, nothing refers to it any more.
        var both = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.NameId));
        await CarryOutAsync(both);
        Assert.Empty(await TracesAsync([r.ArrestId, r.NameId], [.. MayNameIt, "CourtOrderSetAsides", "RestrictedRefusalChecks"]));
    }

    [Fact]
    public async Task A_name_record_merged_into_one_that_stays_is_not_removed()
    {
        var kept = await CreateNameAsync("Quillfeather", "Marlow", new DateTime(1990, 4, 12));
        var retired = await CreateNameAsync("Quillfeather", "Marlowe", new DateTime(1990, 4, 12));
        await Send(new MergeNamesCommand(kept, retired, [], "The same person."));
        var orderId = await ConfirmedAsync((CourtOrders.NameRecord, retired));

        Assert.Contains("Line 1: It was merged into another record, which stays.", await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_record_that_would_go_with_the_line_but_was_set_aside_stops_it()
    {
        var r = await WithoutTextArrestAsync();
        await OpenCaseAsync(r.IncidentId); // an incident's case goes with it; the search offers it, and the clerk set it aside
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("Removing it would also remove a record that this order keeps or that was set aside from it.",
            await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_defendants_filed_packet_on_a_report_that_stays_stops_the_line()
    {
        var r = await WithoutTextArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Two were seen.")); // nothing is filed without one
        var codefendant = await CreateNameAsync("Partner", "Pat", new DateTime(1988, 8, 8));
        await Send(new Modules.Records.Application.Arrests.Commands.CreateArrest.CreateArrestCommand(
            codefendant, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO9"));
        await using (var db = CreateDb())
            await FileAsync(caseId, codefendant, await db.Arrests.Where(a => a.NameId == codefendant).Select(a => a.Id).SingleAsync());
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("Another filing on a report that stays keeps the packet as it was sent", await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proposed_update_that_may_be_from_a_removed_report_is_decided_first_when_it_is_somebody_elses()
    {
        var r = await WithoutTextArrestAsync();
        var witness = await CreateNameAsync("Bystander", "Benedek", new DateTime(1982, 6, 7));
        await Send(new Modules.Records.Application.Involvements.Commands.LinkNameInvolvement.LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, r.IncidentId, witness, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await ProposeAsync(witness);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));

        Assert.Contains("A person on the report has a proposed update waiting", await LineRefusedAsync(orderId), StringComparison.Ordinal);
    }

    private async Task ProposeAsync(Guid nameId)
    {
        await using var db = CreateDb();
        db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, nameId, AgencyA, UserA, ["Height"],
            new NameProposedValues { HeightInches = 70 }, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Every_proposed_update_of_the_persons_own_records_goes_with_the_arrest()
    {
        var r = await WithoutTextArrestAsync();
        await ProposeAsync(r.NameId);
        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        await using var db = CreateDb();
        Assert.Empty(await db.NameProposedUpdates.ToListAsync());
    }

    [Fact]
    public async Task What_the_state_holds_or_has_not_answered_refuses_the_order()
    {
        var r = await WithoutTextArrestAsync();
        var citation = await CitationAsync(r.NameId, "CT-26-ST");
        await AcceptByHandAsync(citation);
        Assert.Contains("Line 1: The state holds its crime report.",
            await LineRefusedAsync(await ConfirmedAsync((CourtOrders.CitationRecord, citation))), StringComparison.Ordinal);

        // A file made with the arrest in it, not sent, would still carry it to the state.
        var held = await WithoutTextArrestAsync("AR-26-HELD", "Holder", "Hal");
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Contains("Line 1: It is in a monthly report to the state that was made and not sent.", await LineRefusedAsync(orderId), StringComparison.Ordinal);

        // Sent as part of an incident's report, it is that incident's: the arrest can go.
        await SendStateReportAsync();
        await CarryOutAsync(orderId);
        await using var db = CreateDb();
        Assert.All((await db.NibrsSubmissions.SingleAsync()).Items, i => Assert.DoesNotContain(r.ArrestId.ToString("D"), i.ContributingRecords ?? "", StringComparison.OrdinalIgnoreCase));
    }
}

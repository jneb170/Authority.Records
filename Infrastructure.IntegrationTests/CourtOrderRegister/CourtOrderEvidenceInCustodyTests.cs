using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order that takes one person out of a record does not wait for the evidence that is in custody on it (the owner, 29 December 2026): the record stays, with
/// its evidence, the chain and the holds. It waits for an item that the order itself says what becomes of, and for a filing that goes with the person and is all that holds an item. A
/// record that goes whole waits as before (<see cref="CourtOrderEvidenceRemovalTests"/>, <see cref="CourtOrderExecutorRefusalTests"/>).
/// </summary>
public sealed class CourtOrderEvidenceInCustodyTests : CourtOrderEvidenceHarness
{
    [Fact]
    public Task An_order_on_one_person_goes_ahead_while_the_reports_evidence_is_in_custody() => AnOrderOnOnePersonGoesAheadWhileEvidenceIsInCustodyAsync();

    [Theory]
    [InlineData(HeldBesides.Nothing)]
    [InlineData(HeldBesides.NothingAndDisposed)]
    [InlineData(HeldBesides.AnotherFiling)]
    [InlineData(HeldBesides.AnotherFilingConcluded)]
    public Task A_filing_that_goes_with_the_person_does_not_quietly_end_the_hold_on_evidence(HeldBesides besides) => AFilingThatGoesDoesNotQuietlyEndAHoldAsync(besides);

    /// <summary>Whatever the record and the effect, somebody says that the order leaves the evidence alone, and then it stays exactly as it was.</summary>
    [Theory]
    [InlineData(CourtOrders.Obliterate, CourtOrders.IncidentRecord, "Line 1.")]
    [InlineData(CourtOrders.Obliterate, CourtOrders.CaseRecord, "Lines 1, 2.")] // a case has the evidence of its incident
    [InlineData(CourtOrders.ReIdentify, CourtOrders.ArrestRecord, "Line 1.")]
    [InlineData(CourtOrders.ReIdentify, CourtOrders.CitationRecord, "Line 1.")]
    [InlineData(CourtOrders.ReIdentify, CourtOrders.IncidentRecord, "Line 2.")]
    public async Task Evidence_in_custody_stays_with_every_record_a_person_is_taken_out_of(string disposition, string type, string asked)
    {
        Chain chain;
        Guid orderId;
        Guid person;
        if (disposition == CourtOrders.Obliterate)
        {
            (var incidentId, person, _) = await SuspectedAsync();
            chain = await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
            if (type == CourtOrders.CaseRecord)
                orderId = await OutOfReportAndCaseAsync(incidentId, await OpenCaseAsync(incidentId), person);
            else
            {
                orderId = await LogAsync(Today.AddDays(-5));
                await TakeOutAsync(orderId, type, incidentId, person);
                await ConfirmAsync(orderId);
            }
        }
        else
        {
            var r = await WithoutTextArrestAsync();
            person = r.NameId;
            orderId = await MistakenAsync();
            if (type == CourtOrders.CitationRecord)
            {
                var citation = await CitationAsync(person, "CT-26-7");
                chain = await ListedAsync(InvolvementOwnerTypes.Citation, citation);
                await LineAsync(orderId, citation, person, type: type);
            }
            else if (type == CourtOrders.ArrestRecord)
            {
                chain = await ListedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
                await LineAsync(orderId, r.ArrestId, person);
            }
            else
            {
                var real = await RealAsync();
                chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
                await LineAsync(orderId, r.ArrestId, person, real);
                await LineAsync(orderId, r.IncidentId, person, real, type);
            }
            await ConfirmAsync(orderId);
        }
        await ReadTextsAsync(orderId, "Quillfeather");

        var unanswered = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceUnansweredCode, unanswered.Code);
        Assert.EndsWith($" {asked}", unanswered.Message, StringComparison.Ordinal);

        var before = await CustodyAsync(chain);
        await CarryOutAsync(orderId, false);

        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        var after = await CustodyAsync(chain);
        Assert.Equal((before.Item, before.Chain), (after.Item, after.Chain));
        Assert.Equal(before.Holds, after.Holds);
        Assert.NotEmpty(after.Holds);
        await using var db = CreateDb();
        Assert.False(await db.NameInvolvements.AnyAsync(x => x.NameId == person));
        Assert.False(await db.Arrests.AnyAsync(a => a.NameId == person && type != CourtOrders.CitationRecord));
        Assert.False(await db.Citations.AnyAsync(c => c.DefendantNameId == person));
    }

    /// <summary>A request to dispose of the item is a matter of its own, unless it says that this very order directs it, wherever the item is.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Only_a_request_that_says_this_order_directs_it_is_waited_for(bool directs, bool namesThisOrder)
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var named = namesThisOrder ? orderId : await LogAsync(Today.AddDays(-5));
        // On a report that is not on the order at all.
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), named, directs);

        if (directs && namesThisOrder)
        {
            Assert.Contains("Line 1: A request to dispose of evidence says that this order directs it, and is still open.", (await RefusedAsync(orderId, false)).Message, StringComparison.Ordinal);
            // Taken off the request, it is no longer said of it.
            await using var db = CreateDb();
            await db.EvidenceDispositionItems.IgnoreQueryFilters().Where(i => i.EvidenceItemId == chain.Item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.State, EvidenceDispositionItemState.Removed));
        }
        await CarryOutAsync(orderId); // nothing is in custody on the report, so there is nothing to ask

        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// The item was taken in on a report that is closed to whoever carries the order out, and is on the open report's list of property. Neither the question nor the refusal says that there is
    /// such an item (3.3, B9 and D25), until another is there that they may know of.
    /// </summary>
    [Fact]
    public async Task Evidence_of_a_report_that_is_closed_to_the_caller_is_not_told_of()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var closed = await CreateIncidentAsync();
        var hidden = await ListedAsync(InvolvementOwnerTypes.Incident, closed, orderId, true, (InvolvementOwnerTypes.Incident, incidentId));
        await ClosedToTheCallerAsync(closed);

        await SaysNothingAsync(null);
        await SaysNothingAsync(true);
        await SaysNothingAsync(false); // the request says that the order directs it

        await SetStatusAsync(hidden.Item, EvidenceStatus.Disposed);
        await ListedAsync(InvolvementOwnerTypes.Incident, closed, null, false, (InvolvementOwnerTypes.Incident, incidentId));
        await SaysNothingAsync(null);
        await SaysNothingAsync(true);

        await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceUnansweredCode, (await RefusedAsync(orderId)).Code);
        await CarryOutAsync(orderId, false);

        async Task SaysNothingAsync(bool? directsEvidence)
        {
            var refused = await RefusedAsync(orderId, directsEvidence);
            Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
            Assert.EndsWith("Line 1: Something stands in its way. Somebody who can open every record it concerns can see what it is.", refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("evidence", refused.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("custody", refused.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The same of an item that a filing holds: that the filing goes is known to who can open the case, and that evidence hangs on it is not.</summary>
    [Fact]
    public async Task A_filing_that_holds_evidence_of_a_report_closed_to_the_caller_does_not_say_so()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var caseId = await OpenCaseAsync(incidentId);
        await FileAsync(caseId, person, arrestId: null);
        await DeliverOutboxAsync();
        var closed = await CreateIncidentAsync();
        var hidden = await ListedAsync(InvolvementOwnerTypes.Incident, closed, null, false, (InvolvementOwnerTypes.Incident, incidentId));
        var orderId = await OutOfReportAndCaseAsync(incidentId, caseId, person);
        await ClosedToTheCallerAsync(closed);

        var refused = await RefusedAsync(orderId, false);

        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.EndsWith("Line 2: Something stands in its way. Somebody who can open every record it concerns can see what it is.", refused.Message, StringComparison.Ordinal);
        await SetStatusAsync(hidden.Item, EvidenceStatus.Disposed);
        await CarryOutAsync(orderId);
    }

    /// <summary>The report is restricted, and from here on the caller is somebody who may not open it.</summary>
    private async Task ClosedToTheCallerAsync(Guid incidentId)
    {
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Officer involved."));
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Except([Permissions.RestrictedSensitive]).ToHashSet());
    }
}

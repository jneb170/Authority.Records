using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order that takes one person out of a record does not wait for the evidence that is in custody on it (the owner, 29 December 2026): the record stays, with
/// its evidence, the chain and the holds. It waits for an item that the order itself says what becomes of, and for a filing that goes and is all that holds an item for a prosecution. A
/// record that goes whole waits as before (<see cref="CourtOrderEvidenceRemovalTests"/>, <see cref="CourtOrderExecutorRefusalTests"/>).
/// </summary>
public sealed class CourtOrderEvidenceInCustodyTests : CourtOrderEvidenceHarness
{
    private static readonly IReadOnlyList<string?> EveryAnswer = [null, .. CourtOrders.EvidenceAnswers];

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
    public async Task Evidence_in_custody_stays_with_every_record_a_person_is_taken_out_of(string disposition, string type, string at)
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
        Assert.Equal((CarryOutCourtOrderHandler.EvidenceUnansweredCode, NobodyAnswered), (unanswered.Code, unanswered.Message));
        Assert.EndsWith($"{NotDoneYet} {at}", (await RefusedAsync(orderId, CourtOrders.EvidenceToDo)).Message, StringComparison.Ordinal);

        var before = await CustodyAsync(chain);
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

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
            Assert.Contains("Line 1: A request to dispose of evidence says that this order directs it, and is still open.", (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Message, StringComparison.Ordinal);
            // Taken off the request, it is no longer said of it.
            await using var db = CreateDb();
            await db.EvidenceDispositionItems.IgnoreQueryFilters().Where(i => i.EvidenceItemId == chain.Item)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.State, EvidenceDispositionItemState.Removed));
        }
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>The terms of a request can change, and those in force are the ones that count: a request that no longer says that the order directs it is not waited for.</summary>
    [Fact]
    public async Task A_request_is_waited_for_by_the_terms_it_has_now()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), orderId, orderDirects: false);
        await NowSaysAsync(2, orderDirects: true);
        Assert.Contains("Line 1: A request to dispose of evidence says that this order directs it", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await NowSaysAsync(3, orderDirects: false);
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        async Task NowSaysAsync(int version, bool orderDirects)
        {
            await PlantAsync("EvidenceDispositionTerms", ("EvidenceDispositionRequestId", chain.Request), ("Version", version),
                ("CourtOrderId", orderId), ("OrderDirectsDisposition", orderDirects));
            await using var db = CreateDb();
            await db.EvidenceDispositionRequests.IgnoreQueryFilters().Where(r => r.Id == chain.Request).ExecuteUpdateAsync(s => s.SetProperty(r => r.TermsVersion, version));
        }
    }

    /// <summary>
    /// The item is on the report that the order removes, on line 1, and not on the one it takes a person out of. The request is said of line 1, so that somebody who is not told of
    /// that line, because of a victim on it, is not told either that evidence is to be disposed of by this order, which the request's own page keeps from them.
    /// </summary>
    [Fact]
    public async Task A_request_is_said_of_the_record_that_its_item_is_on()
    {
        var removed = await CreateIncidentAsync();
        await WithoutTextAsync(removed);
        var victim = await PutOnReportAsync(removed, await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)), "Victim");
        await Send(new RecordVictimPseudonymCommand(victim, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var (incidentId, person, _) = await SuspectedAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, removed, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await ListedAsync(InvolvementOwnerTypes.Incident, removed, orderId, orderDirects: true);

        var told = (await RefusedAsync(orderId)).Message;
        Assert.Contains("Line 1: A request to dispose of evidence says that this order directs it, and is still open.", told, StringComparison.Ordinal);
        Assert.DoesNotContain("Line 2:", told, StringComparison.Ordinal);

        ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());
        IsHidden(1, await RefusedAsync(orderId));
    }

    [Theory]
    [InlineData(LeftOn.LinkedReport)]
    [InlineData(LeftOn.KeptReport)]
    [InlineData(LeftOn.ReportOfAMistakenArrest)]
    public Task Evidence_that_an_order_holds_nothing_on_is_shown_before_it_goes_ahead(LeftOn on) => EvidenceTheOrderHoldsNothingOnIsShownBeforeItGoesAheadAsync(on);

    /// <summary>
    /// The order says what becomes of evidence and nobody has said that it is done. It waits whatever the app has: that evidence may be on a report that the order does not name, and nobody else knows.
    /// It says at which of its lines there is some, where there is, and nothing at all of where else.
    /// </summary>
    [Theory]
    [InlineData(null, "")]
    [InlineData(EvidenceStatus.Disposed, "")]
    [InlineData(EvidenceStatus.InStorage, " Line 2.")]
    public async Task An_order_whose_evidence_is_not_dealt_with_waits_wherever_that_is(EvidenceStatus? onItsReport, string at)
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var orderId = await MistakenAsync();
        var real = await RealAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await LineAsync(orderId, r.IncidentId, r.NameId, real, CourtOrders.IncidentRecord);
        await ListedAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync()); // on a report that has nothing to do with the order
        if (onItsReport is { } status)
            await SetStatusAsync((await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId)).Item, status);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        var waits = await RefusedAsync(orderId, CourtOrders.EvidenceToDo);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, waits.Code);
        Assert.EndsWith(NotDoneYet + at, waits.Message, StringComparison.Ordinal);

        if (onItsReport != EvidenceStatus.InStorage)
        {
            Assert.Empty((await GetAsync(orderId)).EvidenceAnswer!.StillHeld!);
            await CarryOutAsync(orderId, CourtOrders.EvidenceDone); // nothing to show
            Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        }
    }

    /// <summary>
    /// Two items on the arrest, of which the order directs one. Once that one is dealt with, nobody has to say that the order speaks of no evidence to get past the other, which stays with its
    /// record: the answer is that what it directs is done, and the other was seen.
    /// </summary>
    [Fact]
    public async Task An_item_the_order_does_not_speak_of_is_no_reason_to_deny_what_it_says()
    {
        var r = await WithoutTextArrestAsync();
        var directed = await ListedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var other = await ListedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync());
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        Assert.EndsWith(NotDoneYet + " Line 1.", (await RefusedAsync(orderId, CourtOrders.EvidenceToDo)).Message, StringComparison.Ordinal);
        Assert.Equal(new[] { directed.Item, other.Item }.Order(), (await GetAsync(orderId)).EvidenceAnswer!.StillHeld!.Select(i => i.ItemId).Order());

        await SetStatusAsync(directed.Item, EvidenceStatus.Disposed);
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);
        await Send(await CarryOutCommandAsync(orderId, [other.Item]));

        var order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, CourtOrders.EvidenceDone), (order.Status, order.EvidenceAnswer!.Answer));
        await using var db = CreateDb();
        Assert.Equal(EvidenceStatus.InStorage, (await db.EvidenceItems.IgnoreQueryFilters().SingleAsync(i => i.Id == other.Item)).Status);
    }

    /// <summary>The page shows each item once, at the line whose own record lists it where there is one, by the order's lines; and the order goes ahead only on every one of them.</summary>
    [Fact]
    public async Task Each_item_still_in_custody_is_shown_once_and_every_one_has_to_have_been_seen()
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var citation = await CitationAsync(await CreateNameAsync("Penhallow", "Dorian", new DateTime(1984, 6, 2)), "CT-26-7");
        await using (var db = CreateDb())
        {
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, r.IncidentId, citation, UserA));
            await db.SaveChangesAsync();
        }
        var onCitation = await ListedAsync(InvolvementOwnerTypes.Citation, citation); // through the report, on a citation that the order does not name
        var onBoth = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId, null, false, (InvolvementOwnerTypes.Incident, r.IncidentId), (InvolvementOwnerTypes.Arrest, r.ArrestId));
        var onReport = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        await ListedAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync()); // on none of them
        await SetStatusAsync((await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId)).Item, EvidenceStatus.Disposed);
        var orderId = await MistakenAsync();
        var real = await RealAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await LineAsync(orderId, r.IncidentId, r.NameId, real, CourtOrders.IncidentRecord);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        var order = await GetAsync(orderId);
        Assert.Equal(
            new[] { (onBoth.Item, order.ScopeLines[0].Id), (onCitation.Item, order.ScopeLines[1].Id), (onReport.Item, order.ScopeLines[1].Id) },
            order.EvidenceAnswer!.StillHeld!.Select(i => (i.ItemId, i.LineId)));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);
        Assert.EndsWith(" Lines 1, 2.", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
        var some = await CarryOutCommandAsync(orderId, [onBoth.Item, onReport.Item]);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(some));
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceStillHeldCode, refused.Code);
        Assert.EndsWith(" Line 2.", refused.Message, StringComparison.Ordinal);

        // One that was dealt with since it was shown is in nobody's way.
        await SetStatusAsync(onReport.Item, EvidenceStatus.Disposed);
        await Send(await CarryOutCommandAsync(orderId, [onBoth.Item, onCitation.Item, onReport.Item]));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>It is asked again of what is there when the order is carried out: an item taken in since the page was read was seen by nobody.</summary>
    [Fact]
    public async Task Evidence_taken_in_since_the_rest_was_shown_stops_an_order_that_is_said_to_be_done()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var shown = await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);
        var carryOut = await CarryOutCommandAsync(orderId, [shown.Item]);
        Executor.BeforePlan = async _ => await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);

        Assert.Equal(CarryOutCourtOrderHandler.EvidenceStillHeldCode, (await Assert.ThrowsAsync<DomainException>(() => Send(carryOut))).Code);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// Said to be done, by whoever: the arrest's report is closed to the one who carries the order out. They cannot look whether anything is left there, so somebody does it who can. They read the same
    /// whether or not there is evidence, and the page tells them of none.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whoever_cannot_open_a_linked_report_is_told_the_same_with_evidence_on_it_and_without(bool hasEvidence)
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var held = hasEvidence ? await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId) : null;
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);
        await ClosedToTheCallerAsync(r.IncidentId);

        Assert.Empty((await GetAsync(orderId)).EvidenceAnswer!.StillHeld!);
        IsHidden(1, await RefusedAsync(orderId));
        if (held is not null)
        {
            // Nor does it help to name it.
            var named = await CarryOutCommandAsync(orderId, [held.Item]);
            IsHidden(1, await Assert.ThrowsAsync<DomainException>(() => Send(named)));
        }

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await ReadTextsAsync(orderId, "Quillfeather"); // why the report was restricted is a text beside the arrest
        await Send(await CarryOutCommandAsync(orderId, held is null ? null : [held.Item]));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// The same of whoever may open the report and does not see every item in the property room. Where the agency has the module off nobody does, and whoever may open the report is shown them, or the
    /// order would wait for ever.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whoever_does_not_see_every_item_is_told_the_same_with_evidence_there_and_without(bool hasEvidence)
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var held = hasEvidence ? await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId) : null;
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await AnswerEvidenceAsync(orderId, CourtOrders.EvidenceDone);

        ActWith(Clerk.Except([Permissions.EvidenceRead]).ToHashSet());
        Assert.Empty((await GetAsync(orderId)).EvidenceAnswer!.StillHeld!);
        IsHidden(1, await RefusedAsync(orderId));
        ActWith(Clerk, new Dictionary<string, PermissionScope> { [Permissions.EvidenceRead] = PermissionScope.Own });
        Assert.Empty((await GetAsync(orderId)).EvidenceAnswer!.StillHeld!);
        IsHidden(1, await RefusedAsync(orderId));

        ActWith(Clerk);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Evidence, Enabled: false, ExpectedVersion: 0));
        ActWith(Clerk.Except([Permissions.EvidenceRead]).ToHashSet());
        Assert.Equal(held is null ? [] : [held.Item], (await GetAsync(orderId)).EvidenceAnswer!.StillHeld!.Select(i => i.ItemId));
        await Send(await CarryOutCommandAsync(orderId, held is null ? null : [held.Item]));
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// An order that removes the case of a report holds the report's evidence (1.11, D11), so a request can name it, and with the case gone it could not any more. It is waited for as under a
    /// line that takes a person out, and whatever was answered.
    /// </summary>
    [Fact]
    public async Task A_request_that_says_this_order_directs_it_is_waited_for_when_only_records_go()
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await using (var db = CreateDb())
            await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed));
        var orderId = await ConfirmedAsync((CourtOrders.CaseRecord, caseId));
        await ReadTextsAsync(orderId, "Quillfeather");
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId, orderId, orderDirects: true);
        Assert.Contains((await Send(new GetEvidenceHoldsQuery(chain.Item)))!.Holds, h => h.CourtOrderId == orderId);

        foreach (var answer in new[] { null, CourtOrders.EvidenceNotDirected, CourtOrders.EvidenceDone })
            Assert.Contains("Line 1: A request to dispose of evidence says that this order directs it, and is still open.", (await RefusedAsync(orderId, answer)).Message, StringComparison.Ordinal);

        await SetStatusAsync(chain.Item, EvidenceStatus.Disposed);
        await CarryOutAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// Every order that takes something away waits until somebody has read what it says of evidence, and is told the same: with none anywhere, with some on the arrest that goes, and with some only on
    /// the report the arrest is linked to, on which the order holds nothing and which it would leave there in silence.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(InvolvementOwnerTypes.Arrest)]
    [InlineData(InvolvementOwnerTypes.Incident)]
    public async Task An_order_nobody_has_answered_waits_and_is_told_the_same_wherever_evidence_is(string? heldOn)
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var orderId = heldOn == InvolvementOwnerTypes.Arrest ? await MistakenAsync() : await LogAsync(Today.AddDays(-5));
        if (heldOn == InvolvementOwnerTypes.Arrest)
            await LineAsync(orderId, r.ArrestId, r.NameId, await RealAsync()); // one that goes would wait for its evidence, whatever was answered
        else
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        if (heldOn is not null)
            await ListedAsync(heldOn, heldOn == InvolvementOwnerTypes.Arrest ? r.ArrestId : r.IncidentId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        var waits = await RefusedAsync(orderId);

        Assert.Equal((CarryOutCourtOrderHandler.EvidenceUnansweredCode, NobodyAnswered), (waits.Code, waits.Message));
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
    }

    /// <summary>
    /// The order says to keep the item, and that is an answer of its own: there is nothing to do first, so the order goes ahead. The item stays as it was, held by the order as long as it is open.
    /// </summary>
    [Fact]
    public async Task An_order_that_says_to_keep_an_item_goes_ahead_and_holds_it_while_it_is_open()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var before = await CustodyAsync(chain);

        await CarryOutAsync(orderId, CourtOrders.EvidenceToKeep);

        var order = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, CourtOrders.EvidenceToKeep), (order.Status, order.EvidenceAnswer!.Answer));
        var after = await CustodyAsync(chain);
        Assert.Equal((before.Item, before.Chain), (after.Item, after.Chain));
        Assert.Equal(before.Holds, after.Holds);
        Assert.Contains((await Send(new GetEvidenceHoldsQuery(chain.Item)))!.Holds, h => h.CourtOrderId == orderId);
    }

    /// <summary>
    /// The item was taken in on a report that is closed to whoever carries the order out, and is on the open report's list of property. Neither the question nor the refusal says that there is
    /// such an item (3.3, B9 and D25), whatever they answer, and it is not theirs to answer for: somebody who may know of it carries the order out.
    /// </summary>
    [Fact]
    public async Task Evidence_of_a_report_that_is_closed_to_the_caller_is_not_told_of_and_not_theirs_to_answer_for()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var closed = await CreateIncidentAsync();
        var hidden = await ListedAsync(InvolvementOwnerTypes.Incident, closed, orderId, true, (InvolvementOwnerTypes.Incident, incidentId));
        await ClosedToTheCallerAsync(closed);
        await SaysNothingAsync(); // that a request says that the order directs it

        await SetStatusAsync(hidden.Item, EvidenceStatus.Disposed);
        await ListedAsync(InvolvementOwnerTypes.Incident, closed, null, false, (InvolvementOwnerTypes.Incident, incidentId));
        await SaysNothingAsync(); // that it is there

        await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        await SaysNothingAsync(); // that it is there beside one they may know of

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await UnansweredAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceUnansweredCode, (await RefusedAsync(orderId)).Code);
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        async Task SaysNothingAsync()
        {
            await UnansweredAsync(orderId);
            foreach (var answer in EveryAnswer)
                IsHidden(1, await RefusedAsync(orderId, answer));
        }
    }

    /// <summary>
    /// The caller may open the report and not the property room's pages: they hold no <c>evidence.read</c>, or only for what they submitted. They are told of no item, whatever
    /// they answer. Where the agency has the module off nobody holds it, and then whoever may open the report is asked, or the order would wait for ever.
    /// </summary>
    [Fact]
    public async Task Whoever_does_not_see_the_property_rooms_items_is_not_told_that_there_is_one()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var without = Clerk.Except([Permissions.EvidenceRead]).ToHashSet();

        foreach (var answer in EveryAnswer)
        {
            // Answered by somebody else or by them: they are told no more.
            ActWith(without);
            IsHidden(1, await RefusedAsync(orderId, answer));
            ActWith(Clerk, new Dictionary<string, PermissionScope> { [Permissions.EvidenceRead] = PermissionScope.Own });
            IsHidden(1, await RefusedAsync(orderId, answer));
        }

        ActWith(Clerk);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Evidence, Enabled: false, ExpectedVersion: 0));
        ActWith(without);
        await UnansweredAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceUnansweredCode, (await RefusedAsync(orderId)).Code);
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
    }

    /// <summary>
    /// The caller may open the report and see its item in the property room, and is not told of the order's line on the report, which would say who a victim there is. The question names lines, so
    /// they are not asked it, whatever they answer: somebody carries the order out who is told of the line.
    /// </summary>
    [Fact]
    public async Task Nobody_is_asked_about_evidence_at_a_line_they_are_not_told_of()
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var victim = await PutOnReportAsync(incidentId, await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)), "Victim");
        await Send(new RecordVictimPseudonymCommand(victim, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, person);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, incidentId);

        ActWith(Clerk.Except([Permissions.RecordsPseudonym]).ToHashSet());
        await using (var db = CreateDb())
            Assert.True(await db.EvidenceItems.WhereVisibleTo(db.Access).AnyAsync(i => i.Id == chain.Item));
        foreach (var answer in EveryAnswer)
            IsHidden(1, await RefusedAsync(orderId, answer));

        ActWith(Clerk);
        await UnansweredAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.EvidenceUnansweredCode, (await RefusedAsync(orderId)).Code);
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
    }

    /// <summary>
    /// The same of an item that a filing holds: that the filing goes is known to who can open the case, and that evidence hangs on it is not. The report that is closed to them is the one the item
    /// was taken in on, or an arrest, on the same report, that lists it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_filing_that_holds_evidence_of_a_report_closed_to_the_caller_does_not_say_so(bool isListedThere)
    {
        var (incidentId, person, _) = await SuspectedAsync();
        var caseId = await OpenCaseAsync(incidentId);
        await FileAsync(caseId, person, arrestId: null);
        await DeliverOutboxAsync();
        Chain hidden;
        var closed = (Type: RestrictableRecordTypes.Incident, Id: await CreateIncidentAsync());
        if (isListedThere)
        {
            var other = await ArrestAsync("AR-26-CO2", "Penhallow", "Dorian");
            await LinkAsync(incidentId, other.ArrestId);
            await ConcludedAsync(InvolvementOwnerTypes.Arrest, other.ArrestId); // only the filing holds it
            hidden = await ListedAsync(InvolvementOwnerTypes.Incident, closed.Id, null, false, (InvolvementOwnerTypes.Arrest, other.ArrestId));
            closed = (RestrictableRecordTypes.Arrest, other.ArrestId);
        }
        else
            hidden = await ListedAsync(InvolvementOwnerTypes.Incident, closed.Id, null, false, (InvolvementOwnerTypes.Incident, incidentId));
        var orderId = await OutOfReportAndCaseAsync(incidentId, caseId, person);
        Assert.Contains("Line 2: " + FilingHolds, (await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected)).Message, StringComparison.Ordinal);
        await ClosedToTheCallerAsync(closed.Id, closed.Type);

        var refused = await RefusedAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Contains("Line 2: Something stands in its way.", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("evidence", refused.Message, StringComparison.OrdinalIgnoreCase);
        await SetStatusAsync(hidden.Item, EvidenceStatus.Disposed);
        if (isListedThere)
        {
            // Why the arrest was restricted is a text beside the report, which somebody reads who may open the arrest.
            ActAs(UserA, AgencyA);
            ActWith(Clerk);
            await ReadTextsAsync(orderId, "Quillfeather");
        }
        await CarryOutAsync(orderId);
    }

    /// <summary>The filing against a wrongly named person is on a case that is closed to the caller with its report. They can open the arrest, and the report that the item came from, and are not told of the filing.</summary>
    [Fact]
    public async Task A_filing_on_a_case_that_is_closed_to_the_caller_is_not_told_of()
    {
        var r = await WithoutTextArrestAsync();
        await TellAsync(r.IncidentId, "Report", "The door was open.");
        await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, arrestId: null);
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId); // the filing alone holds it for a prosecution
        await ListedAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), null, false, (InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId);
        await ConfirmAsync(orderId);
        Assert.Contains("Line 1: " + FilingHolds + " Record on the report of its case that the prosecution has ended", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await ClosedToTheCallerAsync(r.IncidentId);

        IsHidden(1, await RefusedAsync(orderId));
    }

    /// <summary>
    /// The person's own prosecution is over but for a filing that goes, and somebody else's, by a filing or by an arrest that stays, holds the same evidence. Nothing ends, so nobody is told to record
    /// that a prosecution has ended which has not: the arrest goes, the person goes out of the report and its case, and the evidence is held as before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Somebody_elses_prosecution_holds_the_evidence_when_an_arrest_goes(bool isArrested)
    {
        var r = await WithoutTextArrestAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, arrestId: null);
        if (isArrested)
            await LinkAsync(r.IncidentId, (await ArrestAsync("AR-26-CO2", "Penhallow", "Dorian")).ArrestId);
        else
        {
            var other = await RealAsync();
            await PutOnReportAsync(r.IncidentId, other, "Suspect");
            await FileAsync(caseId, other, arrestId: null);
        }
        // The packets that name both are not what this is about.
        await using (var db = CreateDb())
            await db.CaseFilingPackets.IgnoreQueryFilters().ExecuteDeleteAsync();
        await DeliverOutboxAsync();
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.NameId);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Contains(nameof(EvidenceHoldReason.ProsecutionPending), (await CustodyAsync(chain)).Holds);
        await using var after = CreateDb();
        Assert.False(await after.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
        Assert.Equal(isArrested ? 0 : 1, await after.CaseFilings.IgnoreQueryFilters().CountAsync());
    }

    /// <summary>
    /// The filing names the arrest of the wrongly named person, which stays and is a prosecution nobody recorded as ended: it holds the evidence without the filing. Nobody is told to
    /// record that it has ended, which would end the very hold.
    /// </summary>
    [Fact]
    public async Task An_arrest_that_stays_holds_the_evidence_when_the_filing_that_names_it_goes()
    {
        var r = await WithoutTextArrestAsync();
        await TellAsync(r.IncidentId, "Report", "The door was open.");
        var filing = await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        await DeliverOutboxAsync();
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Contains(nameof(EvidenceHoldReason.ProsecutionPending), (await CustodyAsync(chain)).Holds);
        await using var db = CreateDb();
        Assert.False(await db.CaseFilings.IgnoreQueryFilters().AnyAsync(f => f.Id == filing));
    }

    /// <summary>
    /// The prosecution of the arrest was over when a filing for it was sent, which took it up again (1.11, D11) and with it the hold on evidence of another report that the arrest is on. The filing
    /// goes with the person, or with a case that an order removes: neither ends that hold quietly. The case's own report has the same evidence of nobody, so it is not in the way.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.ArrestRecord)]
    [InlineData(CourtOrders.CaseRecord)]
    public async Task A_filing_that_took_a_prosecution_up_again_does_not_quietly_end_it(string onTheOrder)
    {
        var r = await WithoutTextArrestAsync();
        await TellAsync(r.IncidentId, "Report", "The door was open.");
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await DeliverOutboxAsync();
        var elsewhere = await CreateIncidentAsync();
        await LinkAsync(elsewhere, r.ArrestId);
        await ListedAsync(InvolvementOwnerTypes.Incident, elsewhere);
        Guid orderId;
        if (onTheOrder == CourtOrders.CaseRecord)
            orderId = await ConfirmedAsync((CourtOrders.CaseRecord, caseId));
        else
        {
            orderId = await MistakenAsync();
            await LineAsync(orderId, r.ArrestId, r.NameId);
            await ConfirmAsync(orderId);
        }
        await ReadTextsAsync(orderId, "Quillfeather");

        Assert.EndsWith("Line 1: " + FilingHolds + " Record on the arrest it names that the prosecution has ended, or deal with the evidence, first.",
            (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);
    }

    /// <summary>
    /// The filing holds one item through its own report, and another through the arrest whose prosecution it took up again, on a report that is closed to the caller. Which record they are sent to is that of
    /// the item they may know of: sent to the arrest, they would read that there is another.
    /// </summary>
    [Fact]
    public async Task Where_to_record_the_end_of_a_prosecution_says_nothing_of_evidence_the_caller_may_not_know_of()
    {
        var r = await WithoutTextArrestAsync();
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId);
        var filedOn = await CreateIncidentAsync();
        await WithoutTextAsync(filedOn);
        await TellAsync(filedOn, "Report", "The door was open.");
        await LinkAsync(filedOn, r.ArrestId);
        await FileAsync(await OpenCaseAsync(filedOn), r.NameId, r.ArrestId);
        await using (var db = CreateDb()) // taken off the report since: the arrest gives it no hold any more
            await db.IncidentArrestLinks.Where(l => l.IncidentId == filedOn && l.ArrestId == r.ArrestId).ExecuteDeleteAsync();
        await ListedAsync(InvolvementOwnerTypes.Incident, filedOn);
        await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId);
        await ConfirmAsync(orderId);
        Assert.Contains("Line 1: " + FilingHolds + " Record on the arrest it names", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await ClosedToTheCallerAsync(r.IncidentId);

        Assert.Contains("Line 1: " + FilingHolds + " Record on the report of its case", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);
    }

    /// <summary>With somebody else in the wrongly named person's place the filing is that person's (D17), so it ends no hold: the order goes, and the evidence is held as before.</summary>
    [Fact]
    public async Task A_filing_that_goes_to_whoever_takes_the_persons_place_holds_the_evidence_as_before()
    {
        var r = await WithoutTextArrestAsync();
        await TellAsync(r.IncidentId, "Report", "The door was open.");
        var filing = await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, arrestId: null);
        await ConcludedAsync(InvolvementOwnerTypes.Arrest, r.ArrestId); // the filing alone holds it for a prosecution
        await DeliverOutboxAsync();
        var chain = await ListedAsync(InvolvementOwnerTypes.Incident, r.IncidentId);
        var orderId = await MistakenAsync();
        var real = await RealAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId, "Quillfeather");

        await CarryOutAsync(orderId, CourtOrders.EvidenceNotDirected);

        Assert.Contains(nameof(EvidenceHoldReason.ProsecutionPending), (await CustodyAsync(chain)).Holds);
        await using var db = CreateDb();
        Assert.Equal(real, (await db.CaseFilings.IgnoreQueryFilters().SingleAsync(f => f.Id == filing)).DefendantNameId);
    }

    /// <summary>
    /// An arrest that goes holds the evidence of its report for its prosecution. That there is any is told only to somebody who may open the report, also where the item was taken in on
    /// another, which they may open.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Evidence_that_a_removed_arrest_holds_on_a_report_closed_to_the_caller_is_not_told_of(bool isFromElsewhere)
    {
        var r = await WithoutTextArrestAsync();
        await ListedAsync(InvolvementOwnerTypes.Incident, isFromElsewhere ? await CreateIncidentAsync() : r.IncidentId, null, false, (InvolvementOwnerTypes.Incident, r.IncidentId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.EndsWith("Line 1: A prosecution that nobody has recorded as ended holds evidence of another report, and that hold would go with this record. Record on this record that the "
            + "prosecution has ended, or deal with the evidence, first.", (await RefusedAsync(orderId)).Message, StringComparison.Ordinal);

        await ClosedToTheCallerAsync(r.IncidentId);

        IsHidden(1, await RefusedAsync(orderId));
    }

    private const string FilingHolds = "A filing goes with it, and without that filing nothing holds evidence for a prosecution any more.";

    private async Task LinkAsync(Guid incidentId, Guid arrestId)
    {
        await using var db = CreateDb();
        db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, incidentId, arrestId, UserA));
        await db.SaveChangesAsync();
    }

    /// <summary>The refusal says only that something is in the way at the line, in the words for whatever the caller cannot open.</summary>
    private static void IsHidden(int line, DomainException refused)
    {
        Assert.Equal((CarryOutCourtOrderHandler.CannotFinishCode, "The order was not carried out, and nothing was deleted. "
            + $"Line {line}: Something stands in its way. Somebody who can open every record it concerns can see what it is."), (refused.Code, refused.Message));
    }

    /// <summary>The record is restricted, and from here on the caller is somebody who may not open it.</summary>
    private async Task ClosedToTheCallerAsync(Guid recordId, string type = RestrictableRecordTypes.Incident)
    {
        await Send(new RestrictRecordCommand(type, recordId, RestrictionCategories.Sensitive, "Officer involved."));
        ActAs(UserB, AgencyA);
        ActWith(Clerk.Except([Permissions.RestrictedSensitive]).ToHashSet());
    }
}

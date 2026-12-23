using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// The law of the agency's state on the disposal of evidence (roadmap 1.11 PR 5b-1, D18), asked at the request, the approval, the act and the
/// witness's confirmation of what the records say. Each rule's own days are <c>EvidenceDispositionLawTests</c>'.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    private const EvidenceDispositionKind Destroy = EvidenceDispositionKind.Destroy;

    /// <summary>The agency is in Texas, as it is unless a test says otherwise.</summary>
    private async Task<Guid> TexasRoomAsync()
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        return drop;
    }

    /// <summary>A shelved item, nothing holding it, of another class, reason or seizure basis than it was taken in with, taken in 900 days ago.</summary>
    private async Task<Held> ShelvedAsync(Guid drop, string retentionClass, EvidenceCustodyReason reason = EvidenceCustodyReason.Evidence, EvidenceSeizureBasis? basis = null)
    {
        var held = await ShelvedItemAsync(drop);
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.SubmittedAtUtc, DaysAgo(900)).SetProperty(i => i.RetentionClass, retentionClass)
            .SetProperty(i => i.CustodyReason, reason).SetProperty(i => i.SeizureBasis, basis));
        return held;
    }

    private EvidenceStateTerms AfterSentence(int noticesDaysAgo) => new(EvidenceReleaseGround.SentenceServed,
        Today().AddDays(-noticesDaysAgo), Today().AddDays(-noticesDaysAgo - 3), Today().AddDays(-noticesDaysAgo - 3));

    /// <summary>What a request was refused for, with the words, of its one item.</summary>
    private static async Task<(string Code, string Message)> RefusalAsync(Func<Task> act)
    {
        var refusal = Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(act)).Refusals);
        return (refusal.Code, refusal.Message);
    }

    private static async Task<string> FieldAsync(Func<Task> act) => Assert.Single((await Assert.ThrowsAsync<ValidationException>(act)).Errors).PropertyName;

    private Task<EvidenceDispositionActed> DestroyAttestingAsync(Guid request, IReadOnlyList<EvidenceAttestation>? attestations, params Held[] items)
    {
        InDirectory(Reader, RoleNames.Officer);
        AsCustodian();
        return Send(new CarryOutEvidenceDispositionCommand(request, 1, items.Select(i => i.Item).ToList(), WitnessUserId: Reader, Attestations: attestations));
    }

    [Fact]
    public async Task In_Texas_biological_evidence_is_destroyed_on_a_ground_the_prosecutor_attests_with_no_objection_to_the_notices()
    {
        var drop = await TexasRoomAsync();
        var swab = await ShelvedAsync(drop, EvidenceRetentionClasses.Biological);

        var noGround = await RefusalAsync(() => AskAsync(swab));
        Assert.Equal(EvidenceDispositionCodes.State, noGround.Code);
        Assert.Contains("art. 38.43", noGround.Message, StringComparison.Ordinal);
        // With no defendant to notify, no proof of their notice, and this is not the ground (art. 38.43(d)).
        Assert.Equal("Terms.State.DefendantNoticeProvedOn", await FieldAsync(() =>
            AskAsync(Destroy, Incinerate with { State = AfterSentence(100) with { DefendantNoticeProvedOn = null } }, swab.Item)));

        var asked = await AskAsync(Destroy, Incinerate with { State = AfterSentence(100) }, swab.Item);
        var read = await ReadAsync(asked.Id);
        Assert.Equal(AfterSentence(100), read.Terms.State);
        var item = Assert.Single(read.Items);
        Assert.Equal((Today().AddDays(-9), EvidenceAttestation.NoObjectionReceived), (item.MayGoOn!.Value, item.AttestationsNeeded.Single()));
        Assert.Contains("nobody is still sought for it (Code of Criminal Procedure art. 38.43)", item.ProsecutorMustAttest, StringComparison.Ordinal);
        Assert.Empty(item.Blockers);

        await BothSignAsync(asked.Id, swab);
        AsApprover();
        var unsaid = await RefusalAsync(() => ApproveAsync(asked.Id, swab));
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, unsaid.Code);
        Assert.Contains(item.ProsecutorMustAttest!, unsaid.Message, StringComparison.Ordinal);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, swab);
        AsApprover();
        await ApproveAsync(asked.Id, swab);

        AsCustodian();
        Assert.True((await ReadAsync(asked.Id)).Items.Single().CallerMayCarryOut);
        Assert.Equal(EvidenceDispositionCodes.AttestationRequired, (await RefusalAsync(() => DestroyAttestingAsync(asked.Id, null, swab))).Code);
        Assert.Equal(nameof(CarryOutEvidenceDispositionCommand.Attestations), await FieldAsync(() =>
            DestroyAttestingAsync(asked.Id, [EvidenceAttestation.NoObjectionReceived, EvidenceAttestation.SoldToLicensedDealer], swab)));
        await DestroyAttestingAsync(asked.Id, [EvidenceAttestation.NoObjectionReceived], swab);
        await ConfirmsAsync(swab);

        AsCustodian();
        read = await ReadAsync(asked.Id);
        Assert.Equal((EvidenceDispositionStatus.Completed, 2, 1), (read.Status, read.Items.Single().SignOffs.Count(s => s.Kind == EvidenceSignOffKind.Prosecutor), read.Items.Single().SignOffs.Count(s => s.AttestsGround == true)));
        var chain = (await Send(new GetEvidenceChainQuery(swab.Item)))!.Events;
        Assert.Equal([EvidenceAttestation.NoObjectionReceived], chain.Single(e => e.Kind == EvidenceCustodyKind.Destroyed).Attestations);
        Assert.All(chain.Where(e => e.Kind != EvidenceCustodyKind.Destroyed), e => Assert.Empty(e.Attestations));
    }

    [Fact]
    public async Task What_is_attested_stands_on_the_item_whose_law_asks_for_it_and_a_witness_refused_is_not_told_the_ground()
    {
        var drop = await TexasRoomAsync();
        var (swab, sample, coat) = (await ShelvedAsync(drop, EvidenceRetentionClasses.Biological), await ShelvedAsync(drop, EvidenceRetentionClasses.Biological),
            await ShelvedAsync(drop, EvidenceRetentionClasses.General));
        var asked = await AskAsync(Destroy, Incinerate with { State = AfterSentence(95) }, swab.Item, sample.Item, coat.Item);
        AsCommander();
        await OfficerSignsAsync(asked.Id, swab, sample, coat);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, swab, sample, coat);
        AsApprover();
        await ApproveAsync(asked.Id, swab, sample, coat);

        // It is the day of the act that counts, not the day it is recorded: the first was four days ago, and this says ten.
        InDirectory(Reader, RoleNames.Officer);
        AsCustodian();
        var late = await RefusalAsync(() => Send(new CarryOutEvidenceDispositionCommand(asked.Id, 1, [swab.Item], WitnessUserId: Reader,
            OccurredAtUtc: DateTime.UtcNow.AddDays(-10), Reason: "Recorded late.", Attestations: [EvidenceAttestation.NoObjectionReceived])));
        Assert.Equal(EvidenceDispositionCodes.State, late.Code);
        Assert.Contains("The first day is", late.Message, StringComparison.Ordinal);

        await DestroyAttestingAsync(asked.Id, [EvidenceAttestation.NoObjectionReceived], swab, sample, coat);
        async Task<IReadOnlyList<EvidenceAttestation>> AttestedAsync(Held held) =>
            (await Send(new GetEvidenceChainQuery(held.Item)))!.Events.Single(e => e.Kind == EvidenceCustodyKind.Destroyed).Attestations;
        AsCustodian();
        Assert.Equal([EvidenceAttestation.NoObjectionReceived], await AttestedAsync(swab));
        Assert.Empty(await AttestedAsync(coat));

        // A hold sets the sign-offs aside, and what the document must say then is not the witness's to know.
        AsCommander();
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, swab.Item));
        var refused = await Assert.ThrowsAsync<DomainException>(() => ConfirmsAsync(swab));
        Assert.Equal(EvidenceDispositionCodes.OnHold, refused.Code);
        Assert.Contains("whoever recorded the destruction can see why", refused.Message, StringComparison.Ordinal);
        foreach (var told in new[] { "38.43", "parole", "sign-off", "prosecutor" })
            Assert.DoesNotContain(told, refused.Message, StringComparison.OrdinalIgnoreCase);
        await ConfirmsAsync(sample);
        await ConfirmsAsync(coat);
    }

    [Fact]
    public async Task In_Texas_an_item_is_approved_while_a_notice_runs_and_not_carried_out_before_its_day()
    {
        var swab = await ShelvedAsync(await TexasRoomAsync(), EvidenceRetentionClasses.Biological);
        var asked = await AskAsync(Destroy, Incinerate with { State = AfterSentence(90) }, swab.Item);
        AsCommander();
        await OfficerSignsAsync(asked.Id, swab);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, swab);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, swab)).Status);

        AsCustodian();
        var item = (await ReadAsync(asked.Id)).Items.Single();
        Assert.Equal((Today().AddDays(1), false, 0), (item.MayGoOn!.Value, item.CallerMayCarryOut, item.Blockers.Count));
        Assert.Equal(EvidenceDispositionCodes.State, (await RefusalAsync(() => DestroyAttestingAsync(asked.Id, [EvidenceAttestation.NoObjectionReceived], swab))).Code);
        Assert.Equal([EvidenceCustodyKind.Submitted, EvidenceCustodyKind.Accepted], await ChainAsync(swab));
    }

    /// <summary>The class, the reason and the seizure basis are the item's own, and the order is the request's.</summary>
    [Fact]
    public async Task In_Texas_what_an_item_is_and_why_it_was_taken_decide_what_the_law_asks()
    {
        var drop = await TexasRoomAsync();
        var (drugs, gun, found, coat) = (await ShelvedAsync(drop, EvidenceRetentionClasses.Drugs),
            await ShelvedAsync(drop, EvidenceRetentionClasses.Firearm, EvidenceCustodyReason.Safekeeping, EvidenceSeizureBasis.EmergencyDetention),
            await ShelvedAsync(drop, EvidenceRetentionClasses.General, EvidenceCustodyReason.FoundProperty), await ShelvedAsync(drop, EvidenceRetentionClasses.General));

        async Task RefusedAsync(string article, EvidenceDispositionKind kind, EvidenceDispositionTerms terms, Held held)
        {
            var refusal = await RefusalAsync(() => AskAsync(kind, terms, held.Item));
            Assert.Equal(EvidenceDispositionCodes.State, refusal.Code);
            Assert.Contains(article, refusal.Message, StringComparison.Ordinal);
        }
        var sell = new EvidenceDispositionTerms("Never claimed.");
        var ordered = Incinerate with { OrderCourt = "296th District Court", OrderNumber = "Zebra-114" };
        await RefusedAsync("sec. 481.159", Destroy, Incinerate, drugs);
        await RefusedAsync("art. 18.191(h)", Destroy, ordered, gun);
        await RefusedAsync("art. 18.17", Destroy, Incinerate, found);
        await RefusedAsync("art. 18.17", EvidenceDispositionKind.Sale, sell with { State = new(FairMarketValue: 20) }, coat);

        var burned = await AskAsync(Destroy, ordered, drugs.Item);
        Assert.Equal(("296th District Court", "Zebra-114"), ((await ReadAsync(burned.Id)).Terms.OrderCourt, (await ReadAsync(burned.Id)).Terms.OrderNumber));
        await AskAsync(EvidenceDispositionKind.Sale, sell with { State = new(ReturnNoticeOn: Today().AddDays(-200)) }, gun.Item);
        await AskAsync(Destroy, Incinerate with { State = new(OwnerNotice: EvidenceOwnerNotice.CertifiedMail, OwnerNoticeOn: Today().AddDays(-95)) }, found.Item);
        // What was evidence and is nothing the law speaks of is destroyed on the sign-offs, as everywhere.
        await AskAsync(coat);
        Assert.Null((await ReadAsync((await PendingAsync(coat)).Id)).Items.Single().ProsecutorMustAttest);
    }

    private async Task<EvidenceDispositionListItemDto> PendingAsync(Held held) =>
        Assert.Single((await Send(new GetEvidenceDispositionsPageQuery(ItemId: held.Item))).Items);

    /// <summary>Why a weapon was seized decides which law it is under, so what was signed for one reason does not count for another.</summary>
    [Fact]
    public async Task A_weapon_seized_for_another_reason_than_recorded_is_signed_off_and_approved_again()
    {
        var gun = await ShelvedItemAsync(await TexasRoomAsync());
        async Task ReclassifyAsync(EvidenceSeizureBasis basis)
        {
            AsCustodian();
            var proposed = await Send(new RequestReclassificationCommand(gun.Item, EvidenceCustodyReason.Evidence, EvidenceCategories.Firearm, "Per the report.", SeizureBasis: basis));
            AsApprover(Approver2);
            await Send(new ConfirmReclassificationCommand(gun.Item, proposed.EventId, Confirm: true));
        }
        await ReclassifyAsync(EvidenceSeizureBasis.Other);
        var asked = await AskAsync(EvidenceDispositionKind.TransferPermanently, new EvidenceDispositionTerms("The court keeps it.", PartyCode: EvidenceParties.Court), gun.Item);
        await BothSignAsync(asked.Id, gun);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, gun)).Status);

        await ReclassifyAsync(EvidenceSeizureBasis.WeaponOffense);
        AsCustodian();
        var item = (await ReadAsync(asked.Id)).Items.Single();
        Assert.Equal(EvidenceDispositionSignOffs.Default, item.SignOffsNeeded);
        Assert.False(item.SignOffs.Any(s => s.Stands) || item.Decisions.Single().Stands || item.CallerMayCarryOut);
    }

    /// <summary>What only a state's law asks is a stranger to an agency elsewhere (3.1): it is refused, never shown, and no statute is named.</summary>
    [Fact]
    public async Task Another_state_is_asked_for_none_of_it_and_takes_none_of_it()
    {
        var drop = await RoomAsync();
        var (swab, drugs) = (await ShelvedAsync(drop, EvidenceRetentionClasses.Biological), await ShelvedAsync(drop, EvidenceRetentionClasses.Drugs));
        Assert.Equal("Terms.State", await FieldAsync(() => AskAsync(Destroy, Incinerate with { State = AfterSentence(100) }, swab.Item)));
        var asked = await AskAsync(Destroy, Incinerate with { State = new EvidenceStateTerms() }, swab.Item, drugs.Item);
        Assert.Equal("Prosecutor.AttestsGround", await FieldAsync(() => ProsecutorSignsAsync(asked.Id, Reyes with { AttestsGround = true }, swab)));
        var read = await ReadAsync(asked.Id);
        Assert.Null(read.Terms.State);
        Assert.All(read.Items, i => Assert.Equal((null, null, 0, 0), (i.MayGoOn, i.ProsecutorMustAttest, i.AttestationsNeeded.Count, i.Blockers.Count)));

        await BothSignAsync(asked.Id, swab, drugs);
        AsApprover();
        await ApproveAsync(asked.Id, swab, drugs);
        Assert.Equal(nameof(CarryOutEvidenceDispositionCommand.Attestations), await FieldAsync(() => DestroyAttestingAsync(asked.Id, [EvidenceAttestation.NoObjectionReceived], swab)));
        await DestroyAttestingAsync(asked.Id, null, swab, drugs);
    }

    [Fact]
    public async Task A_request_of_an_agency_that_moves_to_Texas_goes_on_as_its_law_allows_at_every_step()
    {
        var drop = await RoomAsync();
        var (coat, waiting, approved, asked) = (await ShelvedAsync(drop, EvidenceRetentionClasses.General), await ShelvedAsync(drop, EvidenceRetentionClasses.Drugs),
            await ShelvedAsync(drop, EvidenceRetentionClasses.Drugs), await ShelvedAsync(drop, EvidenceRetentionClasses.Drugs));
        var request = await AskAsync(coat, waiting, approved, asked);
        await BothSignAsync(request.Id, coat, waiting, approved, asked);
        AsApprover();
        await ApproveAsync(request.Id, coat, waiting, approved);
        await DestroyAsync(request.Id, waiting);
        await SetAsync(ConfigurationKeys.AgencyState, "TX");

        AsApprover();
        Assert.Equal(EvidenceDispositionCodes.State, (await RefusalAsync(() => ApproveAsync(request.Id, asked))).Code);
        Assert.Equal(EvidenceDispositionCodes.State, (await RefusalAsync(() => DestroyAsync(request.Id, approved))).Code);
        var refused = await Assert.ThrowsAsync<DomainException>(() => ConfirmsAsync(waiting));
        Assert.Equal((EvidenceDispositionCodes.State, "What the request rests on does not allow it now: whoever recorded the destruction can see why."), (refused.Code, refused.Message));
        await DestroyAsync(request.Id, coat);
        await ConfirmsAsync(coat);
        AsApprover();
        await DenyAsync(request.Id, asked);
        Assert.Equal([EvidenceDispositionItemState.CarriedOut, EvidenceDispositionItemState.Open, EvidenceDispositionItemState.Open, EvidenceDispositionItemState.Denied],
            new[] { coat, waiting, approved, asked }.Select(h => h.Item).Select(id => ReadAsync(request.Id).GetAwaiter().GetResult().Items.Single(i => i.ItemId == id).State));
    }

    /// <summary>For 30 days after it left Texas its law still binds the agency (D27), and no Texas statute is named to it.</summary>
    [Fact]
    public async Task An_agency_that_left_Texas_is_bound_by_its_law_uncited_until_it_ends()
    {
        var drugs = await StoredItemAsync(await DropLockerAsync(), 900, 800, EvidenceRetentionClasses.Drugs);
        UserAgencies[Custodian] = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var refusal = await RefusalAsync(() => AskAsync(drugs));
        Assert.Equal(EvidenceDispositionCodes.State, refusal.Code);
        foreach (var cited in new[] { "481", "Code", "Texas" })
            Assert.DoesNotContain(cited, refusal.Message, StringComparison.Ordinal);
        // It still takes what that law asks for, and once it ends neither asks nor takes it.
        var noticed = Incinerate with { State = AfterSentence(100) };
        Assert.Equal(EvidenceDispositionCodes.State, (await RefusalAsync(() => AskAsync(Destroy, noticed, drugs.Item))).Code);
        await DueAsync(ConfigurationKeys.EvidenceFormerStates);
        Assert.Equal("Terms.State", await FieldAsync(() => AskAsync(Destroy, noticed, drugs.Item)));
        await AskAsync(drugs);
    }

    [Fact]
    public async Task What_the_law_asks_for_is_withheld_with_the_words_from_who_only_reads()
    {
        var swab = await ShelvedAsync(await TexasRoomAsync(), EvidenceRetentionClasses.Biological);
        var asked = await AskAsync(Destroy, Incinerate with { State = AfterSentence(100), OrderCourt = "296th District Court", OrderNumber = "Zebra-114" }, swab.Item);
        AsCommander();
        await OfficerSignsAsync(asked.Id, swab);
        await ProsecutorSignsAsync(asked.Id, swab);
        Assert.Equal([EvidenceSignOffKind.Prosecutor], (await ReadAsync(asked.Id)).Items.Single().SignOffsNeeded);
        As(Reader, RoleNames.Records);
        // The prosecutor's sign-off stands, and that it does not say the ground is not theirs to know.
        Assert.Empty((await ReadAsync(asked.Id)).Items.Single().SignOffsNeeded);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, swab);
        As(Reader, RoleNames.Records);
        var read = await ReadAsync(asked.Id);
        Assert.True(read.WordsWithheld);
        Assert.Equal((null, null, null, null), (read.Terms.State, read.Terms.OrderCourt, read.Terms.OrderNumber, read.Items.Single().ProsecutorMustAttest));
        // Nor what tells the ground, or a notice's day by counting back from it.
        Assert.Equal((null, 0), (read.Items.Single().MayGoOn, read.Items.Single().AttestationsNeeded.Count));
        Assert.Equal([null, null, null], read.Items.Single().SignOffs.Select(s => s.AttestsGround));
        // The trail holds no ground, notice or order either.
        await using var db = CreateDb();
        var trail = await db.Set<Shared.Infrastructure.Outbox.OutboxMessage>().Select(m => m.Content).ToListAsync();
        Assert.DoesNotContain(trail, t => t.Contains("SentenceServed", StringComparison.Ordinal) || t.Contains("Zebra", StringComparison.Ordinal) || t.Contains("296th", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_return_to_the_owner_is_offered_nowhere_yet()
    {
        var held = await OldItemAsync(await RoomAsync());
        foreach (var state in new[] { "OK", "TX" })
        {
            await SetAsync(ConfigurationKeys.AgencyState, state);
            Assert.Equal(EvidenceDispositionCodes.NotAvailable,
                await CodeAsync(() => AskAsync(EvidenceDispositionKind.ReturnToOwner, new EvidenceDispositionTerms("Its owner asked."), held.Item)));
        }
    }
}

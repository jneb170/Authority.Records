using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 5a's second part (D14 to D16) through the real pipeline: an approved disposition carried out, and what it leaves on the
/// item, its chain and the request; everything asked again at that moment, and once more when a destruction's witness confirms it; who may
/// neither carry out nor witness; and an item written off that turns up.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    private static readonly EvidenceDispositionTerms GivenUp = new("Searched for twice.");
    private const string AwaitsWitness = "evidence.disposition.awaits-witness";

    /// <summary>Runs once, after everything an act on a chain read and just before it saves.</summary>
    private sealed class BeforeSave : SaveChangesInterceptor
    {
        private Func<Task>? _act;

        public void Once(Func<Task> act) => _act = act;

        public bool Ran => _act is null;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_act is { } act && eventData.Context!.ChangeTracker.Entries<EvidenceCustodyEvent>().Any(e => e.State == EntityState.Added))
            {
                _act = null;
                await act();
            }
            return result;
        }
    }

    private readonly BeforeSave _atSave = new();

    // ---- Arrangement ----

    private async Task<Guid> LocationAsync(string code)
    {
        await using var db = CreateDb();
        return await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == code).Select(l => l.Id).SingleAsync();
    }

    /// <summary>An item nothing holds, whose days have run, which its own acts put on the shelf, so that its chain replays.</summary>
    private async Task<Held> ShelvedItemAsync(Guid drop)
    {
        var held = await FreeItemAsync(drop);
        await ClosedAsync(held.Incident, 800);
        var shelf = await LocationAsync("MAIN-GEN");
        AsCustodian(Custodian2);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Accepted, [held.Item], LocationId: shelf, SealIntact: true));
        return held;
    }

    /// <summary>A user of the agency an act can name, in a role.</summary>
    private void InDirectory(Guid user, string role) => (_directory[user], _roles[user]) = (true, role);

    /// <summary>A request signed off by both and approved, for what each kind of disposition needs of its items first.</summary>
    private async Task<Guid> ApprovedAsync(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, params Held[] items)
    {
        var asked = await AskAsync(kind, terms, items.Select(i => i.Item).ToArray());
        if (kind != EvidenceDispositionKind.Retain)
            await BothSignAsync(asked.Id, items);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, items)).Status);
        return asked.Id;
    }

    private Task<Guid> ApprovedAsync(params Held[] items) => ApprovedAsync(EvidenceDispositionKind.Destroy, Incinerate, items);

    private Task<EvidenceDispositionActed> CarryOutAsync(Guid request, params Held[] items) =>
        Send(new CarryOutEvidenceDispositionCommand(request, 1, items.Select(i => i.Item).ToList()));

    /// <summary>The custodian destroys the items before the officer, who has yet to confirm it.</summary>
    private Task<EvidenceDispositionActed> DestroyAsync(Guid request, params Held[] items)
    {
        InDirectory(Reader, RoleNames.Officer);
        AsCustodian();
        return Send(new CarryOutEvidenceDispositionCommand(request, 1, items.Select(i => i.Item).ToList(), WitnessUserId: Reader));
    }

    private async Task<EvidenceActRecorded> ConfirmsAsync(Held held, params string[] more)
    {
        As(Reader, RoleNames.Officer, more);
        return await Send(new ConfirmEvidenceActCommand(held.Item, (await ItemAsync(held)).PendingWitnessEventId!.Value));
    }

    private async Task<EvidenceItem> ItemAsync(Held held)
    {
        await using var db = CreateDb();
        return await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == held.Item);
    }

    private async Task<List<EvidenceCustodyKind>> ChainAsync(Held held)
    {
        await using var db = CreateDb();
        return await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == held.Item).OrderBy(e => e.Sequence).Select(e => e.Kind).ToListAsync();
    }

    private async Task MissingAsync(Held held)
    {
        AsCustodian(Custodian2);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReportedMissing, [held.Item], Reason: "Not on the shelf at the count"));
        AsApprover(Approver2);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.MissingConfirmed, [held.Item]));
    }

    private async Task FindAsync(Held held)
    {
        var shelf = await LocationAsync("MAIN-GEN");
        AsCustodian();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Found, [held.Item], LocationId: shelf));
    }

    [Fact]
    public async Task An_approval_by_someone_who_then_moves_the_item_is_shown_as_no_longer_counting()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var request = await ApprovedAsync(held);
        AsCustodian();
        var before = (await ReadAsync(request)).Items.Single();
        Assert.Equal((true, true), (before.CallerMayCarryOut, before.Decisions.Single().Stands));

        As(Approver, RoleNames.EvidenceTechnician);
        var elsewhere = await LocationAsync("MAIN-DRUG");
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, [held.Item], LocationId: elsewhere));

        AsCustodian();
        var after = (await ReadAsync(request)).Items.Single();
        Assert.Equal((false, false), (after.CallerMayCarryOut, after.Decisions.Single().Stands));
        AsApprover(Approver2);
        Assert.True((await ReadAsync(request)).Items.Single().CallerMayDecide);
    }

    [Fact]
    public async Task A_sign_off_asked_for_while_a_destruction_waits_is_recorded_by_whoever_neither_destroyed_nor_watched_it()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, "None");
        await DueAsync(ConfigurationKeys.EvidenceDispositionSignOffsPending);
        AsCustodian(Custodian2);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate, [held.Item]));
        AsApprover();
        await ApproveAsync(asked.Id, held);
        await DestroyAsync(asked.Id, held); // by the custodian, before the officer
        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, nameof(EvidenceSignOffKind.Prosecutor));

        Task SignsAsync() => Send(new RecordProsecutorSignOffCommand(asked.Id, 1, [held.Item], Reyes with { SignedOn = Today() }));
        foreach (var (who, may) in new[] { (Custodian2, false), (Approver, false), (Custodian, false), (Reader, false), (Detective, true) })
        {
            As(who, RoleNames.EvidenceTechnician);
            var shown = (await ReadAsync(asked.Id)).Items.Single();
            Assert.Equal((who, may), (who, shown.CallerMayRecordProsecutor));
            Assert.Equal([EvidenceSignOffKind.Prosecutor], shown.SignOffsNeeded);
            // Nor taken from them if it is sent all the same.
            if (!may)
                Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, await Assert.ThrowsAnyAsync<Exception>(SignsAsync) is EvidenceBatchRefusedException batch
                    ? Assert.Single(batch.Refusals).Code
                    : await CodeAsync(SignsAsync));
        }
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, await CodeAsync(() => ConfirmsAsync(held)));
        As(Detective, RoleNames.EvidenceTechnician);
        await SignsAsync();
        await ConfirmsAsync(held);
        Assert.Equal(EvidenceDispositionStatus.Completed, (await ReadAsync(asked.Id)).Status);
    }

    // ---- What it leaves ----

    [Fact]
    public async Task A_destruction_takes_effect_item_by_item_as_its_witness_confirms_and_the_last_completes_the_request()
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var request = await ApprovedAsync(knife, coat);
        AsCustodian();
        Assert.All((await ReadAsync(request)).Items, i => Assert.Equal((true, (EvidenceDispositionOutcomeDto?)null), (i.CallerMayCarryOut, i.Outcome)));
        Assert.Equal("WitnessUserId", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => CarryOutAsync(request, knife))).Errors).PropertyName);
        Assert.Equal(EvidenceDispositionStatus.Approved, (await DestroyAsync(request, knife, coat)).Status);

        // Recorded, and not yet so: the items wait on the shelf for the witness, and take no other act.
        var waiting = await ReadAsync(request);
        Assert.All(waiting.Items, i =>
        {
            Assert.Equal((EvidenceDispositionItemState.Open, false, false), (i.State, i.CallerMayCarryOut, i.CallerMayDecide));
            Assert.Empty(i.Blockers); // of the witness's confirmation
            Assert.Equal((true, "Tech Cole", (Guid?)Reader, (DateTime?)null), (i.Outcome!.AwaitsWitness, i.Outcome.CarriedOutByName, i.Outcome.WitnessUserId, i.Outcome.WitnessConfirmedAtUtc));
        });
        var destroyed = await ItemAsync(knife);
        Assert.Equal((EvidenceStatus.InStorage, nameof(EvidenceCustodyKind.Destroyed), true), (destroyed.Status, destroyed.DisposedKind, destroyed.AwaitsDestructionWitness));
        var drug = await LocationAsync("MAIN-DRUG");
        Assert.Equal(["evidence.disposal.pending"], (await RefusedAsync(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, [knife.Item], LocationId: drug)))).Values);
        Assert.Equal([EvidenceDispositionCodes.State], (await RefusedAsync(() => DestroyAsync(request, knife))).Values.Distinct());
        // Nor does the request.
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new ChangeDispositionRequestCommand(request, 1, Incinerate with { Reason = "Said better now." })),
                     () => Send(new RemoveDispositionItemsCommand(request, [knife.Item])), () => Send(new CancelEvidenceDispositionCommand(request, "Changed my mind.")),
                 })
            Assert.Equal(AwaitsWitness, await CodeAsync(act));

        Assert.Equal(EvidenceCustodyKind.WitnessConfirmed, (await ConfirmsAsync(knife)).Kind);
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ReadAsync(request)).Status);
        await ConfirmsAsync(coat);

        AsCustodian();
        var done = await ReadAsync(request);
        Assert.Equal(EvidenceDispositionStatus.Completed, done.Status);
        Assert.All(done.Items, i =>
        {
            Assert.Equal((EvidenceDispositionItemState.CarriedOut, 0, false), (i.State, i.Blockers.Count, i.CallerMayCarryOut));
            Assert.Equal((false, 1, Custodian), (i.Outcome!.AwaitsWitness, i.Outcome.TermsVersion, i.Outcome.CarriedOutByUserId));
            Assert.NotNull(i.Outcome.WitnessConfirmedAtUtc);
        });
        var item = await ItemAsync(knife);
        Assert.Equal((EvidenceStatus.Disposed, (Guid?)null, (Guid?)null, false), (item.Status, item.LocationId, item.PendingWitnessEventId, item.AwaitsDestructionWitness));
        Assert.Equal([EvidenceCustodyKind.Submitted, EvidenceCustodyKind.Accepted, EvidenceCustodyKind.Destroyed, EvidenceCustodyKind.WitnessConfirmed], await ChainAsync(knife));
        await using var db = CreateDb();
        var act2 = await db.EvidenceCustodyEvents.SingleAsync(e => e.EvidenceItemId == knife.Item && e.Kind == EvidenceCustodyKind.Destroyed);
        Assert.Equal((request, "Incineration", done.Items.Single(i => i.ItemId == knife.Item).Outcome!.CustodyEventId), (act2.DispositionRequestId!.Value, act2.DestructionMethodCode, act2.Id));
        // The trail names the items and what was done, and no word anyone typed.
        var trail = await db.Set<Shared.Infrastructure.Outbox.OutboxMessage>().Where(m => m.Type.Contains(nameof(EvidenceDispositionChangedDomainEvent))).Select(m => m.Content).ToListAsync();
        foreach (var word in new[] { "The case is over", "Reyes", "Zebra", "Incineration" })
            Assert.DoesNotContain(trail, t => t.Contains(word, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync(r => r.Message.Contains("waiting for its witness")));
    }

    [Fact]
    public async Task What_carried_a_request_out_never_changes_and_nothing_leaves_custody_without_its_request()
    {
        var drop = await RoomAsync();
        var (gone, open) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await MissingAsync(gone);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, gone);
        var sale = await ApprovedAsync(EvidenceDispositionKind.Sale, new EvidenceDispositionTerms("No longer needed."), open);
        AsCustodian();
        await CarryOutAsync(request, gone);

        async Task<string> RefusedAsync(Func<Shared.Infrastructure.Persistence.AppDbContext, Task> change)
        {
            await using var db = CreateDb();
            await change(db);
            return (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync())).Message;
        }
        var outcome = "An EvidenceDispositionOutcome is never changed or deleted; it stays on file with its request.";
        Assert.Equal(outcome, await RefusedAsync(async db => db.Entry(await db.EvidenceDispositionOutcomes.SingleAsync()).Property(o => o.CarriedOutByName).CurrentValue = "Somebody else"));
        Assert.Equal(outcome, await RefusedAsync(async db => db.Remove(await db.EvidenceDispositionOutcomes.SingleAsync())));
        Assert.Equal("A denied, cancelled or completed disposition request never changes (D14).", await RefusedAsync(async db =>
            db.Entry(await db.EvidenceDispositionRequests.SingleAsync(r => r.Id == request)).Property(r => r.Status).CurrentValue = EvidenceDispositionStatus.Approved));
        // An act of the item alone, with nothing on the request that says so.
        Assert.Equal("What is on a disposition request, or carries it out, is saved only with the request (D14).", await RefusedAsync(async db =>
        {
            var item = await db.EvidenceItems.SingleAsync(i => i.Id == open.Item);
            db.EvidenceCustodyEvents.Add(item.CarryOut(sale, EvidenceDispositionKind.Sale, new EvidenceDispositionTerms("No longer needed."), null, null,
                new EvidenceAct(new EvidencePerson(Custodian, "Tech Cole", null), DateTime.UtcNow)));
        }));
        // And an outcome alone, with no act of an item.
        Assert.Equal("What is on a disposition request, or carries it out, is saved only with the request (D14).", await RefusedAsync(async db =>
            db.Entry(await db.EvidenceDispositionOutcomes.AsNoTracking().SingleAsync()).State = EntityState.Added));
        Assert.Equal((EvidenceStatus.Disposed, EvidenceStatus.InStorage), ((await ItemAsync(gone)).Status, (await ItemAsync(open)).Status));
    }

    [Theory]
    [InlineData(EvidenceDispositionKind.Sale, EvidenceCustodyKind.Sold)]
    [InlineData(EvidenceDispositionKind.ConvertToAgencyUse, EvidenceCustodyKind.Converted)]
    [InlineData(EvidenceDispositionKind.TransferPermanently, EvidenceCustodyKind.TransferredPermanently)]
    [InlineData(EvidenceDispositionKind.DeliverForDisposition, EvidenceCustodyKind.Delivered)]
    [InlineData(EvidenceDispositionKind.KeptByParty, EvidenceCustodyKind.KeptByParty)]
    [InlineData(EvidenceDispositionKind.WriteOff, EvidenceCustodyKind.WrittenOff)]
    [InlineData(EvidenceDispositionKind.Destroy, EvidenceCustodyKind.Destroyed)]
    public async Task Every_kind_of_disposal_ends_the_items_custody_with_one_act_on_its_chain(EvidenceDispositionKind kind, EvidenceCustodyKind recorded)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await SetAsync(ConfigurationKeys.EvidenceDestructionWitness, "NotRequired");
        await DueAsync(ConfigurationKeys.EvidenceDestructionWitnessPending);
        if (kind == EvidenceDispositionKind.KeptByParty)
        {
            AsCustodian(Custodian2);
            await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [held.Item], Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst Kim", "L-55"),
                PurposeCode: "LaboratoryAnalysis", DueOn: Today().AddDays(30)));
        }
        if (kind == EvidenceDispositionKind.WriteOff)
            await MissingAsync(held);
        var party = kind is EvidenceDispositionKind.TransferPermanently or EvidenceDispositionKind.DeliverForDisposition;
        var terms = new EvidenceDispositionTerms("No longer needed.",
            party ? "OtherAgency" : kind == EvidenceDispositionKind.KeptByParty ? "CrimeLaboratory" : null,
            kind == EvidenceDispositionKind.KeptByParty ? "LAB 26-9" : null, kind == EvidenceDispositionKind.Destroy ? "Incineration" : null);
        var request = await ApprovedAsync(kind, terms, held);
        var before = (await ChainAsync(held)).Count;

        AsCustodian();
        Assert.Equal(EvidenceDispositionStatus.Completed, (await Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item],
            Receipt: party ? new EvidencePartyReceipt("Dana Fox", "P-12", "PO 26-771") : null, Reason: "Done at noon."))).Status);
        var item = await ItemAsync(held);
        Assert.Equal((EvidenceStatus.Disposed, recorded.ToString(), (Guid?)null), (item.Status, item.DisposedKind, item.LocationId));
        Assert.Equal((before + 1, recorded), ((await ChainAsync(held)).Count, (await ChainAsync(held))[^1]));
        // Gone, it is held by nothing its report does from then on, and takes no custody act.
        var shelf = await LocationAsync("MAIN-GEN");
        if (kind != EvidenceDispositionKind.WriteOff)
            Assert.Equal(["evidence.disposed"], (await RefusedAsync(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Found, [held.Item], LocationId: shelf)))).Values);
        AsCommander();
        Assert.Equal((0, recorded.ToString()), ((await Send(new GetEligibleEvidenceQuery())).TotalCount, (await Send(new GetEvidenceItemQuery(held.Item)))!.DisposedKind));
        var shown = (await ReadAsync(request)).Items.Single().Outcome!;
        Assert.Equal((false, (Guid?)null), (shown.AwaitsWitness, shown.WitnessUserId));
        if (kind == EvidenceDispositionKind.WriteOff)
            return;
        // Also once its report is gone, which only what was written off is asked about.
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Draft);
        await Send(new SoftDeleteIncidentCommand(held.Incident));
        AsCustodian();
        Assert.Equal(["evidence.disposed"], (await RefusedAsync(() => Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Found, [held.Item], LocationId: shelf)))).Values);
    }

    [Fact]
    public async Task What_a_kind_of_disposal_does_not_take_is_refused_and_never_dropped()
    {
        var drop = await RoomAsync();
        var (sold, kept) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCustodian(Custodian2);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [kept.Item], Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst Kim", "L-55"),
            PurposeCode: "LaboratoryAnalysis", DueOn: Today().AddDays(30)));
        var sale = await ApprovedAsync(EvidenceDispositionKind.Sale, new EvidenceDispositionTerms("No longer needed."), sold);
        var keeping = await ApprovedAsync(EvidenceDispositionKind.KeptByParty, new EvidenceDispositionTerms("The lab keeps it.", "CrimeLaboratory", "LAB 26-9"), kept);
        InDirectory(Reader, RoleNames.Officer);
        AsCustodian();
        async Task<string> FieldAsync(CarryOutEvidenceDispositionCommand command) =>
            Assert.Single((await Assert.ThrowsAsync<ValidationException>(() => Send(command))).Errors).PropertyName;
        var fox = new EvidencePartyReceipt("Dana Fox", "P-12", null);
        Assert.Equal("WitnessUserId", await FieldAsync(new CarryOutEvidenceDispositionCommand(sale, 1, [sold.Item], WitnessUserId: Reader)));
        Assert.Equal("Receipt", await FieldAsync(new CarryOutEvidenceDispositionCommand(sale, 1, [sold.Item], Receipt: fox)));
        Assert.Equal("Receipt.Reference", await FieldAsync(new CarryOutEvidenceDispositionCommand(keeping, 1, [kept.Item], Receipt: fox with { Reference = "LAB 26-10" })));
        Assert.Equal((EvidenceStatus.InStorage, EvidenceStatus.CheckedOut), ((await ItemAsync(sold)).Status, (await ItemAsync(kept)).Status));
    }

    [Fact]
    public async Task A_destruction_whose_approval_was_set_aside_is_corrected_before_anyone_decides_the_item_again()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var request = await ApprovedAsync(held);
        AsCommander();
        Assert.Equal(1, (await Send(new GetEligibleEvidenceQuery())).TotalCount);
        await DestroyAsync(request, held);
        // Nobody looks at it again to dispose of it while it waits for the witness, and a list says why it is not on its shelf.
        AsCommander();
        Assert.Equal(0, (await Send(new GetEligibleEvidenceQuery())).TotalCount);
        var listed = Assert.Single((await Send(new GetEvidenceItemsPageQuery())).Items);
        Assert.Equal((EvidenceStatus.InStorage, nameof(EvidenceCustodyKind.Destroyed)), (listed.Status, listed.DisposedKind));

        // A hold sets the approval aside, and lifting it brings none back.
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, held.Item, Note: "Asked by the DA."));
        AsApprover();
        Assert.Equal(AwaitsWitness, await CodeAsync(() => DenyAsync(request, held)));
        AsCommander();
        await Send(new LiftEvidenceHoldCommand(hold, "The DA is done."));
        await BothSignAsync(request, held);
        var read = Assert.Single((await ReadAsync(request)).Items);
        Assert.Equal((0, EvidenceDispositionRequest.NotApprovedCode), (read.SignOffsNeeded.Count, Assert.Single(read.Blockers)));
        Assert.Equal(EvidenceDispositionRequest.NotApprovedCode, await CodeAsync(() => ConfirmsAsync(held)));
        AsApprover();
        Assert.Equal([EvidenceDispositionCodes.State], (await RefusedAsync(() => ApproveAsync(request, held))).Values);

        // Corrected, the item is approved again on the sign-offs given meanwhile, and goes.
        AsCustodian();
        await Send(new CorrectCustodyEventCommand(held.Item, (await ItemAsync(held)).PendingWitnessEventId!.Value, "It was held before the burn."));
        AsApprover();
        Assert.Empty(Assert.Single((await ReadAsync(request)).Items).Blockers);
        await ApproveAsync(request, held);
        await DestroyAsync(request, held);
        await ConfirmsAsync(held);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
    }

    [Fact]
    public async Task An_item_kept_stays_where_it_is_and_comes_up_again_on_its_day()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        AsCommander();
        Assert.Equal(1, (await Send(new GetEligibleEvidenceQuery())).TotalCount);
        // Kept under a hold too.
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));
        var day = Today().AddYears(2);
        var request = await ApprovedAsync(EvidenceDispositionKind.Retain, new EvidenceDispositionTerms("Civil suit may follow.", ReviewOn: day), held);
        AsCustodian();
        Assert.Equal(EvidenceDispositionStatus.Completed, (await CarryOutAsync(request, held)).Status);
        var item = await ItemAsync(held);
        Assert.Equal((EvidenceStatus.InStorage, (string?)null, (DateOnly?)day, true), (item.Status, item.DisposedKind, item.ReviewOn, item.LocationId is not null));

        AsCommander();
        await Send(new LiftEvidenceHoldCommand(hold, "The suit settled."));
        Assert.Equal((0, day), ((await Send(new GetEligibleEvidenceQuery())).TotalCount, (await Send(new GetEvidenceItemQuery(held.Item)))!.ReviewOn));
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.ReviewOn, Today()));
        Assert.Equal(1, (await Send(new GetEligibleEvidenceQuery())).TotalCount);
        // Asked for before its day, it may still go: the day says when to look again, and an approval looks.
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.ReviewOn, day));
        await ApprovedAsync(held);
    }

    // ---- Everything asked again ----

    [Theory]
    [InlineData("a hold placed on the item", false)]
    [InlineData("the report reopened", false)]
    [InlineData("a case reopened", false)]
    [InlineData("an arrest linked to the report", false)]
    [InlineData("a hold placed on the item", true)]
    [InlineData("the report reopened", true)]
    [InlineData("a case reopened", true)]
    [InlineData("an arrest linked to the report", true)]
    public async Task What_holds_an_item_since_its_approval_stops_it_and_every_item_with_it(string how, bool recorded)
    {
        var drop = await RoomAsync();
        var (held, other) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var start = await PrepareAsync(how, held);
        await ClosedAsync(held.Incident, 800);
        var request = await ApprovedAsync(held, other);
        if (recorded)
            await DestroyAsync(request, held, other);
        AsCommander();
        await start();

        if (!recorded)
        {
            Assert.Equal(new Dictionary<string, string> { [held.Tag] = EvidenceDispositionCodes.OnHold }, await RefusedAsync(() => DestroyAsync(request, held, other)));
            Assert.Equal((EvidenceStatus.InStorage, EvidenceStatus.InStorage), ((await ItemAsync(held)).Status, (await ItemAsync(other)).Status));
            return;
        }
        // Each waits for its own confirmation, so what stops one does not stop the other.
        Assert.Equal(EvidenceDispositionCodes.OnHold, await CodeAsync(() => ConfirmsAsync(held)));
        await ConfirmsAsync(other);
        Assert.Equal((EvidenceStatus.InStorage, EvidenceStatus.Disposed), ((await ItemAsync(held)).Status, (await ItemAsync(other)).Status));
        AsCustodian();
        var read = (await ReadAsync(request)).Items.Single(i => i.ItemId == held.Item);
        Assert.Contains(EvidenceDispositionCodes.OnHold, read.Blockers);
        Assert.True(read.Outcome!.AwaitsWitness);

        // The custodian who recorded it sets it aside, and the item is as before, with its approval gone.
        await Send(new CorrectCustodyEventCommand(held.Item, (await ItemAsync(held)).PendingWitnessEventId!.Value, "It was held before the burn."));
        var back = await ItemAsync(held);
        Assert.Equal((EvidenceStatus.InStorage, (string?)null, true), (back.Status, back.DisposedKind, back.LocationId is not null));
        await Send(new RemoveDispositionItemsCommand(request, [held.Item]));
        Assert.Equal(EvidenceDispositionStatus.Completed, (await ReadAsync(request)).Status);
    }

    [Theory]
    [InlineData("a hold placed on the item", false)]
    [InlineData("the report reopened", false)]
    [InlineData("a case reopened", false)]
    [InlineData("a hold placed on the item", true)]
    [InlineData("the report reopened", true)]
    [InlineData("a case reopened", true)]
    public async Task A_hold_that_begins_between_the_check_and_the_save_makes_it_fail(string how, bool recorded)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        AsCommander();
        var start = await PrepareAsync(how, held);
        await ClosedAsync(held.Incident, 800);
        var request = await ApprovedAsync(held);
        if (recorded)
            await DestroyAsync(request, held);
        _atSave.Once(async () =>
        {
            AsCommander();
            await start();
            As(Reader, RoleNames.Officer);
        });
        if (recorded)
        {
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ConfirmsAsync(held));
        }
        else
        {
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => DestroyAsync(request, held));
        }
        Assert.True(_atSave.Ran);
        await using var db = CreateDb();
        Assert.Empty(await db.EvidenceDispositionOutcomes.ToListAsync());
        Assert.Equal((EvidenceStatus.InStorage, recorded), ((await ItemAsync(held)).Status, (await ItemAsync(held)).AwaitsDestructionWitness));
    }

    [Fact]
    public async Task Of_two_custodians_who_carry_an_item_out_at_the_same_moment_one_is_told_to_read_again()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await MissingAsync(held);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
        AsCustodian();
        _atRead.Once("OldCustodyReason", () => CarryOutAsync(request, held));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => CarryOutAsync(request, held));
        Assert.True(_atRead.Ran);
        await using var db = CreateDb();
        Assert.Equal((1, 1), (await db.EvidenceDispositionOutcomes.CountAsync(), await db.EvidenceCustodyEvents.CountAsync(e => e.Kind == EvidenceCustodyKind.WrittenOff)));
    }

    [Fact]
    public async Task Terms_changed_since_the_approval_stop_it()
    {
        var changed = await ApprovedAsync(await ShelvedItemAsync(await RoomAsync()));
        AsCustodian();
        await Send(new ChangeDispositionRequestCommand(changed, 1, Incinerate with { DestructionMethodCode = "Smelting" }));
        var item = (await ReadAsync(changed)).Items.Single().ItemId;
        InDirectory(Reader, RoleNames.Officer);
        Assert.Equal(EvidenceDispositionCodes.TermsChanged, await CodeAsync(() => Send(new CarryOutEvidenceDispositionCommand(changed, 1, [item], Reader))));
        // The approval was of the old terms.
        Assert.Equal([EvidenceDispositionCodes.SignOffRequired], (await RefusedAsync(() => Send(new CarryOutEvidenceDispositionCommand(changed, 2, [item], Reader)))).Values);
    }

    // ---- Who ----

    [Fact]
    public async Task Whoever_approved_an_item_or_recorded_the_prosecutors_word_neither_carries_it_out_nor_witnesses_it()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var request = await ApprovedAsync(held);
        foreach (var user in new[] { Approver, Custodian2, Custodian, Detective })
            InDirectory(user, RoleNames.EvidenceTechnician);
        foreach (var barred in new[] { Approver, Custodian2 })
        {
            ActAs(barred, AgencyA);
            ActWith(Everything); // an administrator's, and more
            Assert.False((await ReadAsync(request)).Items.Single().CallerMayCarryOut);
            Assert.Equal([EvidenceDispositionCodes.SeparationOfDuties], (await RefusedAsync(() =>
                Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], Detective)))).Values);
            AsCustodian();
            Assert.Equal([EvidenceDispositionCodes.SeparationOfDuties], (await RefusedAsync(() =>
                Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], barred)))).Values);
        }
        AsCustodian();
        Assert.Equal("evidence.person.self", await CodeAsync(() => Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], Custodian))));
        Assert.Equal("evidence.person.unknown", await CodeAsync(() => Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], Boss))));
        // Who may only decide or read does not carry out.
        foreach (var role in new[] { RoleNames.Supervisor, RoleNames.Officer, RoleNames.Investigator })
        {
            As(Detective, role);
            Assert.False((await ReadAsync(request)).Items.Single().CallerMayCarryOut);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CarryOutAsync(request, held));
        }

        await DestroyAsync(request, held);
        // Only the witness named confirms it, not the carrier nor anyone else.
        var waiting = (await ItemAsync(held)).PendingWitnessEventId!.Value;
        foreach (var other in new[] { Custodian, Approver, Detective })
        {
            ActAs(other, AgencyA);
            ActWith(Everything);
            Assert.StartsWith("evidence.witness", await CodeAsync(() => Send(new ConfirmEvidenceActCommand(held.Item, waiting))), StringComparison.Ordinal);
        }
        await ConfirmsAsync(held);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
    }

    [Fact]
    public async Task An_item_out_of_sight_keeps_the_whole_request_and_a_witness_who_may_not_see_it_is_not_named()
    {
        var drop = await RoomAsync();
        var (open, secret) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var request = await ApprovedAsync(open, secret);
        await RestrictAsync(secret.Incident);
        ActAs(Custodian, AgencyB);
        ActWith(Everything);
        Assert.Equal("Evidence disposition record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => CarryOutAsync(request, open))).Message);

        Assert.Equal(new Dictionary<string, string> { [secret.Tag] = "evidence.person.cannot-act" }, await RefusedAsync(() => DestroyAsync(request, open, secret)));
        await DestroyAsync(request, open);
        await ConfirmsAsync(open);
        AsCustodian();
        Assert.Equal([EvidenceDispositionItemState.CarriedOut, EvidenceDispositionItemState.Open], (await ReadAsync(request)).Items.OrderBy(i => i.State == EvidenceDispositionItemState.Open).Select(i => i.State));
    }

    [Fact]
    public async Task A_destruction_that_waits_out_of_the_callers_sight_stops_their_cancelling_and_is_not_told()
    {
        var drop = await RoomAsync();
        var (open, secret) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var request = await ApprovedAsync(open, secret);
        await DestroyAsync(request, secret);
        await RestrictAsync(secret.Incident);
        AsApprover();
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new CancelEvidenceDispositionCommand(request, "Not now."))));
        AsCustodian();
        Assert.Equal(AwaitsWitness, await CodeAsync(() => Send(new CancelEvidenceDispositionCommand(request, "Not now."))));
    }

    // ---- An order of the register ----

    [Fact]
    public async Task A_disposal_an_order_is_the_basis_of_asks_for_the_order_again_and_tells_only_who_may_know_of_it()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));
        await BothSignAsync(asked.Id, held);
        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        await ApproveAsync(asked.Id, held);

        // A custodian who may not open the register sees that part of the request is out of their sight, and is not offered it.
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => DestroyAsync(asked.Id, held)));
        Assert.False(Assert.Single((await ReadAsync(asked.Id)).Items).CallerMayCarryOut);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        Assert.True(Assert.Single((await ReadAsync(asked.Id)).Items).CallerMayCarryOut);
        await Send(new CarryOutEvidenceDispositionCommand(asked.Id, 1, [held.Item], Reader));
        // Withdrawn meanwhile: the witness is not told that there is an order, unless they may know of one.
        await EndOrderAsync(order);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => ConfirmsAsync(held)));
        Assert.Equal(EvidenceDispositionCodes.Order, await CodeAsync(() => ConfirmsAsync(held, Permissions.CourtOrderRead)));
        await using (var db = CreateDb())
        {
            var again = await db.CourtOrders.SingleAsync(o => o.Id == order);
            db.Entry(again).Property(o => o.Status).CurrentValue = CourtOrders.Received;
            await db.SaveChangesAsync();
        }
        // Received again it holds the item from then on, so the approval is gone, and the witness is told that much.
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, await CodeAsync(() => ConfirmsAsync(held)));
        Assert.Equal(EvidenceStatus.InStorage, (await ItemAsync(held)).Status);
    }

    /// <summary>A witness who may open the register, and to whom the order's page says nothing of the item's report, is told no more than one who may not.</summary>
    [Fact]
    public async Task A_witness_from_whom_the_orders_page_keeps_its_line_is_not_told_of_the_order()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Obliterate);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));
        await BothSignAsync(asked.Id, held);
        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        await ApproveAsync(asked.Id, held);
        InDirectory(Reader, RoleNames.Officer);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        await Send(new CarryOutEvidenceDispositionCommand(asked.Id, 1, [held.Item], Reader));
        await EndOrderAsync(order);

        var waiting = new ConfirmEvidenceActCommand(held.Item, (await ItemAsync(held)).PendingWitnessEventId!.Value);
        ActAs(Reader, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.CourtOrderRead).Except([Permissions.NameRead]).ToHashSet());
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(waiting)));
        Assert.Equal(EvidenceDispositionCodes.Order, await CodeAsync(() => ConfirmsAsync(held, Permissions.CourtOrderRead)));
    }

    [Fact]
    public async Task What_rests_on_an_order_withdrawn_since_is_offered_to_no_custodian_whether_or_not_they_may_know_of_it()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));
        await BothSignAsync(asked.Id, held);
        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        await ApproveAsync(asked.Id, held);
        await EndOrderAsync(order);

        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var told = Assert.Single((await ReadAsync(asked.Id)).Items);
        Assert.Equal((false, EvidenceDispositionCodes.Order), (told.CallerMayCarryOut, Assert.Single(told.Blockers)));
        // To someone who may not open the register nothing stands in the item's way, but part of the request is out of their sight.
        AsCustodian();
        var read = await ReadAsync(asked.Id);
        Assert.Equal((true, false, 0), (read.PartNotShown, read.Items.Single().CallerMayCarryOut, read.Items.Single().Blockers.Count));
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => DestroyAsync(asked.Id, held)));
    }

    [Fact]
    public async Task What_an_order_in_force_is_the_basis_of_is_destroyed_before_a_witness_who_never_learns_of_it()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));
        await BothSignAsync(asked.Id, held);
        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        await ApproveAsync(asked.Id, held);
        InDirectory(Reader, RoleNames.Officer);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        await Send(new CarryOutEvidenceDispositionCommand(asked.Id, 1, [held.Item], Reader));
        await ConfirmsAsync(held);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
        Assert.Null((await ReadAsync(asked.Id)).Terms.CourtOrderId);
    }

    // ---- Written off, and found ----

    [Fact]
    public async Task An_item_written_off_and_found_is_in_the_room_again_and_free_to_be_asked_for()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await MissingAsync(held);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
        AsCustodian();
        await CarryOutAsync(request, held);
        await FindAsync(held);
        var item = await ItemAsync(held);
        Assert.Equal((EvidenceStatus.InStorage, (string?)null, true), (item.Status, item.DisposedKind, item.LocationId is not null));
        // The write-off stands on its request, closed, and the item goes by a new one.
        var read = await ReadAsync(request);
        Assert.Equal((EvidenceDispositionStatus.Completed, EvidenceDispositionItemState.CarriedOut), (read.Status, read.Items.Single().State));
        await DestroyAsync(await ApprovedAsync(held), held);
        await ConfirmsAsync(held);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
    }

    [Theory]
    [InlineData("taken in again")]
    [InlineData("its entry taken off the report")]
    [InlineData("its report deleted")]
    public async Task An_item_written_off_is_not_found_once_its_report_let_it_go_or_the_agency_holds_it_again(string since)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await using (var db = CreateDb())
        {
            var entry = await db.PropertyInvolvements.Where(p => p.OwnerId == held.Incident).Select(p => p.Id).SingleAsync();
            await SetStatusAsync<Incident>(held.Incident, RecordStatus.Open);
            AsCommander();
            // While the agency holds it, or counts it missing, its report keeps it.
            Assert.Equal(EvidenceReportGuard.Code, await CodeAsync(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, entry))));
            await MissingAsync(held);
            AsCommander();
            Assert.Equal(EvidenceReportGuard.Code, await CodeAsync(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, entry))));
            await ClosedAsync(held.Incident, 800);
            var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
            AsCustodian();
            await CarryOutAsync(request, held);

            AsCommander();
            await SetStatusAsync<Incident>(held.Incident, RecordStatus.Draft);
            switch (since)
            {
                case "taken in again":
                    var second = await CreateIncidentAsync();
                    var listed = await EntryAsync(InvolvementOwnerTypes.Incident, second, held.Property);
                    await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, second, listed, EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence,
                        new EvidenceValuesInput(1, "PaperBag", "S-2"), DropOffLocationId: await LocationAsync("MAIN-DROP")));
                    break;
                case "its entry taken off the report":
                    await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, entry));
                    break;
                default:
                    await Send(new SoftDeleteIncidentCommand(held.Incident));
                    break;
            }
        }
        Assert.Equal([since == "taken in again" ? "evidence.already-held" : EvidenceReportGuard.Code], (await RefusedAsync(() => FindAsync(held))).Values);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
    }

    [Fact]
    public async Task An_item_written_off_and_found_while_its_report_lets_it_go_is_one_of_the_two()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await MissingAsync(held);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
        AsCustodian();
        await CarryOutAsync(request, held);
        Guid entry;
        await using (var db = CreateDb())
            entry = await db.PropertyInvolvements.Where(p => p.OwnerId == held.Incident).Select(p => p.Id).SingleAsync();
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Open);
        // The entry is read after the property item's token.
        _atRead.Once("FROM \"PropertyInvolvements\"", async () =>
        {
            AsCommander();
            await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, entry));
            AsCustodian();
        });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => FindAsync(held));
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(held)).Status);
    }
}

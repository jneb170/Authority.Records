using System.Text.Json;
using System.Data.Common;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 5a's first part (D14, D15, D24) through the real pipeline: a disposition asked for, signed off and decided; every hold and
/// rule asked again at each step; who the case officer is; who may not decide, read from what they really did; what each reader is shown.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    private static readonly Guid Custodian = Guid.NewGuid();
    private static readonly Guid Custodian2 = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid Approver2 = Guid.NewGuid();
    private static readonly Guid Detective = Guid.NewGuid();
    private static readonly Guid Boss = Guid.NewGuid();
    private static readonly Guid Reader = Guid.NewGuid();

    private static readonly EvidenceDispositionTerms Incinerate = new("The case is over.", DestructionMethodCode: "Incineration");
    /// <summary>The prosecutor's document, from before anything that happens to an item in a test.</summary>
    private static readonly EvidenceProsecutorSignOff Reyes = new("Quincy Reyes", "County Attorney", new DateOnly(2026, 12, 1), "Zebra letter 26-114");

    /// <summary>Runs once, just after a command that reads the text given, so that something happens between a handler's reads and its save.</summary>
    private sealed class AfterRead : DbCommandInterceptor
    {
        private string? _text;
        private Func<Task>? _act;

        public void Once(string text, Func<Task> act) => (_text, _act) = (text, act);

        public bool Ran => _act is null;

        public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            if (_act is { } act && command.CommandText.Contains(_text!, StringComparison.Ordinal))
            {
                _act = null;
                // The tests share one connection, which takes no other work while a reader is open on it.
                eventData.DataReader.Dispose();
                Task.Run(act).GetAwaiter().GetResult();
            }
            return result;
        }
    }

    private readonly AfterRead _atRead = new();

    // ---- Arrangement ----

    /// <summary>The user in a role's own permissions, with <paramref name="more"/>.</summary>
    private void As(Guid user, string role, params string[] more)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role).Concat(more).ToHashSet());
    }

    private void AsCustodian(Guid? who = null) => As(who ?? Custodian, RoleNames.EvidenceTechnician);

    private void AsApprover(Guid? who = null) => As(who ?? Approver, RoleNames.Supervisor);

    /// <summary>A room in a state with no evidence rules of its own, where every kind but a return is offered.</summary>
    private async Task<Guid> RoomAsync()
    {
        foreach (var (user, name) in new[]
                 {
                     (Custodian, "Tech Cole"), (Custodian2, "Tech Diaz"), (Approver, "Lt. Price"), (Approver2, "Lt. Shaw"), (Detective, "Det. Lane"),
                     (Boss, "Sgt. Boyd"), (Reader, "Officer Wade"),
                 })
            (UserNames[user], UserAgencies[user]) = (name, AgencyA);
        var drop = await DropLockerAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        return drop;
    }

    private async Task SetAsync(string key, string value)
    {
        AsCommander();
        await Send(new SetAgencyConfigurationCommand(key, value));
    }

    /// <summary>An item nothing holds, whose days have run; the commander wrote its report, so they are its case officer.</summary>
    private Task<Held> OldItemAsync(Guid drop, string retentionClass = EvidenceRetentionClasses.General) =>
        StoredItemAsync(drop, takenInDaysAgo: 900, closedDaysAgo: 800, retentionClass);

    private async Task<EvidenceDispositionOpened> AskAsync(EvidenceDispositionKind kind, EvidenceDispositionTerms terms, params Guid[] items)
    {
        AsCustodian();
        return await Send(new RequestEvidenceDispositionCommand(kind, terms, items));
    }

    private Task<EvidenceDispositionOpened> AskAsync(params Held[] items) =>
        AskAsync(EvidenceDispositionKind.Destroy, Incinerate, items.Select(i => i.Item).ToArray());

    private Task<EvidenceDispositionActed> OfficerSignsAsync(Guid request, params Held[] items) =>
        Send(new SignOffAsCaseOfficerCommand(request, 1, items.Select(i => i.Item).ToList()));

    /// <summary>With a document of today, so given since whatever happened to the items.</summary>
    private Task<EvidenceDispositionActed> ProsecutorSignsAsync(Guid request, params Held[] items) =>
        ProsecutorSignsAsync(request, Reyes with { SignedOn = Today() }, items);

    private Task<EvidenceDispositionActed> ProsecutorSignsAsync(Guid request, EvidenceProsecutorSignOff document, params Held[] items)
    {
        AsCustodian(Custodian2);
        return Send(new RecordProsecutorSignOffCommand(request, 1, items.Select(i => i.Item).ToList(), document));
    }

    /// <summary>Makes someone the officer who answers for a report, and so the case officer of its evidence.</summary>
    private async Task AnswersForAsync(Guid incident, Guid officer)
    {
        await using var db = CreateDb();
        var owner = OfficerOwner.Of(await db.Incidents.SingleAsync(i => i.Id == incident));
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(owner, OfficerOfRecordRoles.Reporting, officer, "Someone", null, 0, Commander, Now));
        await db.SaveChangesAsync();
    }

    private async Task BothSignAsync(Guid request, params Held[] items)
    {
        AsCommander();
        await OfficerSignsAsync(request, items);
        await ProsecutorSignsAsync(request, items);
    }

    private Task<EvidenceDispositionActed> ApproveAsync(Guid request, params Held[] items) =>
        Send(new DecideEvidenceDispositionCommand(request, 1, Approve: true, items.Select(i => i.Item).ToList()));

    private Task<EvidenceDispositionActed> DenyAsync(Guid request, params Held[] items) =>
        Send(new DecideEvidenceDispositionCommand(request, 1, Approve: false, items.Select(i => i.Item).ToList(), "Xylophone: not yet."));

    private async Task<EvidenceDispositionDto> ReadAsync(Guid request) =>
        await Send(new GetEvidenceDispositionQuery(request)) ?? throw new InvalidOperationException("The reader is not shown the request.");

    /// <summary>What each item was refused for: the first code, by tag.</summary>
    private static async Task<Dictionary<string, string>> RefusedAsync(Func<Task> act) =>
        (await Assert.ThrowsAsync<EvidenceBatchRefusedException>(act)).Refusals.ToDictionary(r => r.Item, r => r.Code);

    private static async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    // ---- The whole way ----

    [Fact]
    public async Task A_destruction_is_asked_for_signed_off_twice_and_approved_by_someone_else_and_moves_no_item()
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        AsCustodian();
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate, [knife.Item], [coat.Tag.ToLowerInvariant()]));
        Assert.Equal((90000L, 1, 2), (asked.RecordNumber, asked.TermsVersion, asked.ItemIds.Count));
        var waiting = await ReadAsync(asked.Id);
        Assert.All(waiting.Items, i => Assert.Equal([EvidenceSignOffKind.CaseOfficer, EvidenceSignOffKind.Prosecutor], i.SignOffsNeeded));
        Assert.Equal((true, (bool?)true), (waiting.Items.All(i => i.Blockers.Count == 0 && !i.IsCaseOfficer && !i.CallerMayDecide), waiting.NeedsDestructionWitness));

        AsApprover();
        Assert.All((await ReadAsync(asked.Id)).Items, i => Assert.True(i.CallerMayDecide));
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, (await RefusedAsync(() => ApproveAsync(asked.Id, knife)))[knife.Tag]);

        // The custodian who asked does not record the prosecutor's sign-off, and nobody but the case officer gives theirs.
        AsCustodian();
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties,
            await CodeAsync(() => Send(new RecordProsecutorSignOffCommand(asked.Id, 1, [knife.Item], Reyes))));
        Assert.Equal("evidence.sign-off.not-case-officer", (await RefusedAsync(() => OfficerSignsAsync(asked.Id, knife)))[knife.Tag]);
        await BothSignAsync(asked.Id, knife, coat);

        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Requested, (await ApproveAsync(asked.Id, knife)).Status);
        Assert.Equal([coat.Tag], (await ReadAsync(asked.Id)).Items.Where(i => i.CallerMayDecide).Select(i => i.TagNumber)); // once on these terms
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, coat)).Status);
        var approved = await ReadAsync(asked.Id);
        Assert.All(approved.Items, i => Assert.Equal((true, "Lt. Price", 2, 0), (i.Decisions.Single().Approved, i.Decisions.Single().DecidedByName, i.SignOffs.Count, i.SignOffsNeeded.Count)));

        // Nothing moved: carrying it out is an act of its own.
        await using var db = CreateDb();
        Assert.All(await db.EvidenceItems.ToListAsync(), i => Assert.Equal(EvidenceStatus.InStorage, i.Status));
        Assert.Equal(2, await db.EvidenceCustodyEvents.CountAsync());
        // The trail says which items and what was done, and no word anyone typed.
        var trail = await db.Set<Shared.Infrastructure.Outbox.OutboxMessage>().Where(m => m.Type.Contains(nameof(EvidenceDispositionChangedDomainEvent))).Select(m => m.Content).ToListAsync();
        Assert.Equal(5, trail.Count);
        foreach (var word in new[] { "The case is over", "Reyes", "County Attorney", "Zebra", "Incineration" })
            Assert.DoesNotContain(trail, t => t.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_item_on_hold_can_be_kept_with_a_day_to_look_again_which_needs_an_approval_and_no_sign_off()
    {
        var drop = await DropLockerAsync();
        var held = await FreeItemAsync(drop);
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.Status, EvidenceStatus.InStorage));
        UserAgencies[Custodian] = UserAgencies[Approver] = AgencyA;
        // Keeping it is what a hold asks for.
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));

        var kept = await AskAsync(EvidenceDispositionKind.Retain, new EvidenceDispositionTerms("Civil suit may follow."), held.Item);
        var read = await ReadAsync(kept.Id);
        Assert.Equal((Today().AddYears(1), (bool?)null, 0), (read.Terms.ReviewOn!.Value, read.NeedsDestructionWitness, read.Items.Single().SignOffsNeeded.Count));
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(kept.Id, held)).Status);
        // A hold that begins asks for what was approved, so it stands.
        AsCommander();
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, held.Item));
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ReadAsync(kept.Id)).Status);
    }

    // ---- Asking ----

    [Fact]
    public async Task A_batch_with_an_item_that_may_not_go_asks_for_none_and_says_why_for_each()
    {
        var drop = await RoomAsync();
        var (free, held, recent) = (await OldItemAsync(drop), await OldItemAsync(drop), await StoredItemAsync(drop, 300, 20));
        var asked = await OldItemAsync(drop);
        var number = (await AskAsync(asked)).RecordNumber;
        AsCommander();
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item, Note: "Zebulon's suit."));

        var unknown = Guid.NewGuid();
        var refused = await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            AskAsync(EvidenceDispositionKind.Destroy, Incinerate, free.Item, held.Item, recent.Item, asked.Item, unknown));
        Assert.Equal(new Dictionary<string, string>
        {
            [held.Tag] = EvidenceDispositionCodes.OnHold, [recent.Tag] = EvidenceDispositionCodes.NotEligible,
            [asked.Tag] = "evidence.disposition.already-requested", [unknown.ToString()] = "evidence.not-found",
        }, refused.Refusals.ToDictionary(r => r.Item, r => r.Code));
        Assert.Contains($"disposition request {number}", refused.Message);
        Assert.DoesNotContain("Zebulon", refused.Message);
        await using var db = CreateDb();
        Assert.Equal(1, await db.EvidenceDispositionRequests.CountAsync());
        Assert.Equal(1, await db.EvidenceDispositionItems.CountAsync());
    }

    [Fact]
    public async Task What_is_asked_for_is_named_from_the_agencys_lists_and_said_in_full()
    {
        var held = await OldItemAsync(await RoomAsync());
        var missing = await Assert.ThrowsAsync<ValidationException>(() => AskAsync(EvidenceDispositionKind.Destroy, Incinerate with { DestructionMethodCode = null }, held.Item));
        Assert.Equal("Terms.DestructionMethodCode", Assert.Single(missing.Errors).PropertyName);
        Assert.Equal("evidence.disposition.method", await CodeAsync(() => AskAsync(EvidenceDispositionKind.Destroy, Incinerate with { DestructionMethodCode = "Dynamite" }, held.Item)));
        Assert.Equal("evidence.party", await CodeAsync(() => AskAsync(EvidenceDispositionKind.TransferPermanently,
            new EvidenceDispositionTerms("They asked for it.", PartyCode: "Nobody"), held.Item)));
        await Assert.ThrowsAsync<ValidationException>(() => AskAsync(EvidenceDispositionKind.Destroy, Incinerate));
        await Assert.ThrowsAsync<ValidationException>(() => AskAsync(EvidenceDispositionKind.Destroy, Incinerate, held.Item, Guid.Empty));
        AsApprover();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate, [held.Item])));
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("cancelled")]
    [InlineData("denied")]
    public async Task An_item_is_on_one_open_request_at_a_time_and_is_free_once_it_leaves(string how)
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var first = await AskAsync(knife, coat);
        Assert.Equal(["evidence.disposition.already-requested"], (await RefusedAsync(() => AskAsync(knife))).Values);
        switch (how)
        {
            case "removed":
                AsCustodian(Custodian2);
                await Send(new RemoveDispositionItemsCommand(first.Id, [knife.Item]));
                break;
            case "cancelled":
                AsApprover(); // who may not decide it still may
                await Send(new CancelEvidenceDispositionCommand(first.Id, "Asked for by mistake."));
                break;
            default:
                AsApprover();
                await DenyAsync(first.Id, knife);
                break;
        }
        var second = await AskAsync(knife);
        Assert.Equal(how == "cancelled" ? 0 : 1, (await ReadAsync(first.Id)).Items.Count(i => i.State == EvidenceDispositionItemState.Open));
        // Only a denial follows the item to its next request, with its words.
        var earlier = (await ReadAsync(second.Id)).Items.Single().EarlierDenials;
        Assert.Equal(how == "denied" ? [(first.RecordNumber, "Xylophone: not yet.")] : [], earlier.Select(d => (d.RequestNumber, d.Note!)));
    }

    [Fact]
    public async Task Of_two_requests_for_an_item_at_the_same_moment_one_is_told_to_read_again()
    {
        var held = await OldItemAsync(await RoomAsync());
        AsCustodian();
        // The second is asked for after the first has seen that the item is free.
        _atRead.Once("EvidenceHoldReleases", () => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate, [held.Item])));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => AskAsync(held));
        Assert.True(_atRead.Ran);
        await using var db = CreateDb();
        Assert.Equal(1, await db.EvidenceDispositionRequests.CountAsync());
    }

    // ---- Asked again at each step ----

    [Fact]
    public async Task A_hold_placed_or_a_report_opened_after_the_sign_offs_stops_the_approval_and_not_a_denial()
    {
        var drop = await RoomAsync();
        var (knife, coat, bag) = (await OldItemAsync(drop), await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(knife, coat, bag);
        await BothSignAsync(asked.Id, knife, coat, bag);
        AsCommander();
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, knife.Item));
        await SetStatusAsync<Incident>(coat.Incident, RecordStatus.Open);

        AsApprover();
        Assert.Equal(new Dictionary<string, string> { [knife.Tag] = EvidenceDispositionCodes.OnHold, [coat.Tag] = EvidenceDispositionCodes.OnHold },
            await RefusedAsync(() => ApproveAsync(asked.Id, knife, coat, bag)));
        var shown = (await ReadAsync(asked.Id)).Items.ToDictionary(i => i.TagNumber, i => string.Join(",", i.Blockers));
        Assert.Equal((EvidenceDispositionCodes.OnHold, $"{EvidenceDispositionCodes.OnHold},{EvidenceDispositionCodes.NotEligible}", ""), (shown[knife.Tag], shown[coat.Tag], shown[bag.Tag]));
        await DenyAsync(asked.Id, knife, coat);
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, bag)).Status);
    }

    [Fact]
    public async Task A_hold_that_begins_sets_the_sign_offs_and_the_approval_aside_and_ending_it_brings_neither_back()
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(knife, coat);
        AsCommander();
        await OfficerSignsAsync(asked.Id, knife, coat);
        await ProsecutorSignsAsync(asked.Id, Reyes, knife, coat);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, knife, coat)).Status);

        AsCommander();
        await Send(new LiftEvidenceHoldCommand(await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, knife.Item)), "The suit settled."));
        var shown = await ReadAsync(asked.Id);
        Assert.Equal(EvidenceDispositionStatus.Requested, shown.Status);
        var (held, other) = (shown.Items.Single(i => i.ItemId == knife.Item), shown.Items.Single(i => i.ItemId == coat.Item));
        Assert.Equal((0, false, false), (held.Blockers.Count, held.SignOffs.Any(s => s.Stands), held.Decisions.Single().Stands));
        Assert.Equal(EvidenceDispositionSignOffs.Default, held.SignOffsNeeded);
        Assert.True(other.SignOffsNeeded.Count == 0 && other.Decisions.Single().Stands);
        Assert.Equal(1, (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).TotalCount);

        // The letter from before the hold says nothing of it.
        Assert.Equal(new Dictionary<string, string> { [knife.Tag] = EvidenceDispositionCodes.OldDocument }, await RefusedAsync(() => ProsecutorSignsAsync(asked.Id, Reyes, knife)));
        await BothSignAsync(asked.Id, knife);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, knife)).Status);
    }

    [Fact]
    public async Task A_hold_the_prosecutor_answers_lets_the_item_go_only_with_sign_offs_given_since_it_began()
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(EvidenceDispositionKind.TransferPermanently, new EvidenceDispositionTerms("It is theirs.", PartyCode: "OtherAgency"), knife.Item, coat.Item);
        await BothSignAsync(asked.Id, knife, coat);
        await SetStatusAsync<Incident>(knife.Incident, RecordStatus.Open);

        AsApprover();
        var shown = (await ReadAsync(asked.Id)).Items.ToDictionary(i => i.TagNumber);
        Assert.Equal((0, 0), (shown[knife.Tag].Blockers.Count, shown[coat.Tag].SignOffsNeeded.Count));
        Assert.Equal(EvidenceDispositionSignOffs.Default, shown[knife.Tag].SignOffsNeeded);
        Assert.Equal(new Dictionary<string, string> { [knife.Tag] = EvidenceDispositionCodes.SignOffRequired }, await RefusedAsync(() => ApproveAsync(asked.Id, knife, coat)));

        // Recorded just as another report about the item opens, it conflicts: whoever records it reads what changed first.
        _atRead.Once("FROM \"EvidenceDispositionDecisions\"", async () =>
        {
            AsCommander();
            await EntryAsync(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), knife.Property);
            AsCustodian(Custodian2);
        });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ProsecutorSignsAsync(asked.Id, knife));
        Assert.True(_atRead.Ran);
        await BothSignAsync(asked.Id, knife);
        Assert.Equal(EvidenceDispositionRequest.SignedOffCode, await CodeAsync(() => ProsecutorSignsAsync(asked.Id, knife)));
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, knife, coat)).Status);
    }

    [Theory]
    [InlineData(EvidenceCustodyReason.Evidence, EvidenceCategories.Currency)]
    [InlineData(EvidenceCustodyReason.Safekeeping, EvidenceCategories.GeneralEvidence)] // its reason alone
    public async Task An_item_classed_otherwise_or_held_for_another_reason_is_signed_off_and_approved_again(EvidenceCustodyReason reason, string category)
    {
        var drop = await RoomAsync();
        var (envelope, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(EvidenceDispositionKind.TransferPermanently, new EvidenceDispositionTerms("The court keeps it.", PartyCode: EvidenceParties.Court), envelope.Item, coat.Item);
        await BothSignAsync(asked.Id, envelope, coat);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, envelope, coat)).Status);

        AsCustodian();
        var proposed = await Send(new RequestReclassificationCommand(envelope.Item, reason, category, "It was opened",
            Values: category == EvidenceCategories.Currency ? new EvidenceValuesInput(1, "PaperBag", "S-1", 75.50m) : null));
        AsApprover(Approver2);
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ReadAsync(asked.Id)).Status); // proposed only
        await Send(new ConfirmReclassificationCommand(envelope.Item, proposed.EventId, Confirm: true));

        AsCommander();
        var shown = await ReadAsync(asked.Id);
        Assert.Equal(EvidenceDispositionStatus.Requested, shown.Status);
        var (changed, other) = (shown.Items.Single(i => i.ItemId == envelope.Item), shown.Items.Single(i => i.ItemId == coat.Item));
        Assert.Equal(EvidenceDispositionSignOffs.Default, changed.SignOffsNeeded);
        Assert.False(changed.SignOffs.Any(s => s.Stands) || changed.Decisions.Single().Stands);
        Assert.True(other.SignOffsNeeded.Count == 0 && other.Decisions.Single().Stands);

        await BothSignAsync(asked.Id, envelope);
        AsCommander();
        Assert.Equal(0, (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).TotalCount);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, envelope)).Status);
        Assert.Equal([false, true], (await ReadAsync(asked.Id)).Items.Single(i => i.ItemId == envelope.Item).Decisions.Select(d => d.Stands));
    }

    [Fact]
    public async Task An_approved_write_off_does_not_cover_an_item_found_and_missing_again()
    {
        var held = await OldItemAsync(await RoomAsync());
        async Task MissingAsync()
        {
            AsCustodian();
            await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReportedMissing, [held.Item], Reason: "Not on the shelf at the count"));
            AsApprover(Approver2);
            await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.MissingConfirmed, [held.Item]));
        }
        await MissingAsync();
        var asked = await AskAsync(EvidenceDispositionKind.WriteOff, new EvidenceDispositionTerms("Searched for twice."), held.Item);
        await BothSignAsync(asked.Id, held);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, held)).Status);

        await using (var db = CreateDb())
        {
            var shelf = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && !l.IsTemporary && l.IsActive).Select(l => l.Id).FirstAsync();
            AsCustodian();
            await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Found, [held.Item], LocationId: shelf));
        }
        await MissingAsync();
        var shown = await ReadAsync(asked.Id);
        Assert.Equal((EvidenceDispositionStatus.Requested, 0, 2, false),
            (shown.Status, shown.Items.Single().Blockers.Count, shown.Items.Single().SignOffsNeeded.Count, shown.Items.Single().Decisions.Single().Stands));
    }

    [Fact]
    public async Task Whoever_approved_an_item_is_not_asked_for_its_sign_off_when_the_agency_asks_for_one_later()
    {
        var held = await OldItemAsync(await RoomAsync());
        await AnswersForAsync(held.Incident, Approver);
        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, "None");
        await DueAsync(ConfigurationKeys.EvidenceDispositionSignOffsPending);
        var asked = await AskAsync(held);
        AsApprover();
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, held)).Status);

        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, "CaseOfficer");
        AsApprover();
        var shown = (await ReadAsync(asked.Id)).Items.Single();
        Assert.Equal((true, false), (shown.IsCaseOfficer, shown.CallerMaySignAsCaseOfficer));
        Assert.Equal([EvidenceSignOffKind.CaseOfficer], shown.SignOffsNeeded);
        Assert.Equal(0, (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).TotalCount);
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, await CodeAsync(() => OfficerSignsAsync(asked.Id, held)));
        // Asked of the officer who answers for the report from now on, though the request is approved.
        await using (var db = CreateDb())
            await db.OfficersOfRecord.Where(o => o.UserId == Approver).ExecuteUpdateAsync(s => s.SetProperty(o => o.UserId, Reader));
        As(Reader, RoleNames.Officer);
        Assert.Equal(1, (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).TotalCount);
        await OfficerSignsAsync(asked.Id, held);
    }

    [Fact]
    public async Task A_hold_placed_between_the_check_and_the_approvals_save_makes_the_approval_fail()
    {
        var held = await OldItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        await BothSignAsync(asked.Id, held);
        AsApprover();
        // The chain of custody is read after the holds.
        _atRead.Once("OldCustodyReason", async () =>
        {
            AsCommander();
            await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));
            AsApprover();
        });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ApproveAsync(asked.Id, held));
        Assert.True(_atRead.Ran);
        await using var db = CreateDb();
        Assert.Empty(await db.EvidenceDispositionDecisions.ToListAsync());
    }

    [Fact]
    public async Task Two_acts_on_one_request_at_the_same_moment_do_not_both_stand()
    {
        var held = await OldItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        await BothSignAsync(asked.Id, held);
        AsApprover();
        _atRead.Once("EvidenceHoldReleases", async () =>
        {
            AsCustodian();
            await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { DestructionMethodCode = "Smelting" }));
            AsApprover();
        });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ApproveAsync(asked.Id, held));
        Assert.Equal((EvidenceDispositionStatus.Requested, 2, 0), ((await ReadAsync(asked.Id)).Status, (await ReadAsync(asked.Id)).TermsVersion, (await ReadAsync(asked.Id)).Items.Single().Decisions.Count));
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("deny")]
    [InlineData("sign off")]
    [InlineData("change the terms")]
    public async Task Of_two_people_doing_the_same_to_a_request_at_the_same_moment_one_is_told_to_read_again(string act)
    {
        var drop = await RoomAsync();
        var (held, other) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(held, other);
        if (act == "approve")
            await BothSignAsync(asked.Id, held, other);
        Task ActAsync(Guid approver, string method)
        {
            switch (act)
            {
                case "approve":
                    AsApprover(approver);
                    return ApproveAsync(asked.Id, held);
                case "deny":
                    AsApprover(approver);
                    return DenyAsync(asked.Id, held);
                case "sign off":
                    return ProsecutorSignsAsync(asked.Id, held);
                default:
                    AsCustodian();
                    return Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { DestructionMethodCode = method }));
            }
        }
        // The second does it once the first has read the request.
        _atRead.Once(act == "sign off" ? "FROM \"EvidenceDispositionDecisions\"" : "EvidenceHoldReleases", () => ActAsync(Approver2, "Smelting"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ActAsync(Approver, "Shredding"));
        Assert.True(_atRead.Ran);
        await using var db = CreateDb();
        Assert.Equal(act switch { "approve" or "deny" => (1, 1, act == "approve" ? 4 : 0), "sign off" => (1, 0, 1), _ => (2, 0, 0) },
            (await db.EvidenceDispositionRequests.Select(r => r.TermsVersion).SingleAsync(), await db.EvidenceDispositionDecisions.CountAsync(), await db.EvidenceSignOffs.CountAsync()));
    }

    [Fact]
    public async Task Whoever_put_an_item_on_a_request_is_told_that_someone_else_records_its_prosecutors_sign_off()
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(knife);
        async Task<List<string>> MayRecordAsync() =>
            (await ReadAsync(asked.Id)).Items.Where(i => i.CallerMayRecordProsecutor).Select(i => i.TagNumber).ToList();

        Assert.Empty(await MayRecordAsync()); // the custodian who asked
        AsApprover();
        Assert.Empty(await MayRecordAsync()); // no custody
        AsCustodian(Custodian2);
        Assert.Equal([knife.Tag], await MayRecordAsync());

        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate, AddTags: [coat.Tag]));
        Assert.Equal([knife.Tag], await MayRecordAsync()); // the coat is theirs
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, await CodeAsync(() => ProsecutorSignsAsync(asked.Id, coat)));
        await ProsecutorSignsAsync(asked.Id, knife);
        Assert.Empty(await MayRecordAsync()); // signed
    }

    [Fact]
    public async Task Changed_terms_set_the_sign_offs_aside_and_whoever_read_the_old_ones_is_told()
    {
        var drop = await RoomAsync();
        var (knife, coat) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(knife);
        AsCommander();
        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate, AddTags: [coat.Tag]));
        await BothSignAsync(asked.Id, knife, coat);

        AsCustodian();
        Assert.Equal(1, (await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { Reason = " The case is over. " }))).TermsVersion);
        Assert.Equal(2, (await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { DestructionMethodCode = "Smelting" }))).TermsVersion);
        AsApprover();
        Assert.Equal(EvidenceDispositionCodes.TermsChanged, await CodeAsync(() => ApproveAsync(asked.Id, knife)));
        var read = await ReadAsync(asked.Id);
        Assert.Equal(("Smelting", "Incineration"), (read.Terms.DestructionMethodCode, Assert.Single(read.EarlierTerms).DestructionMethodCode));
        Assert.All(read.Items, i => Assert.Equal((2, true), (i.SignOffsNeeded.Count, i.SignOffs.All(s => !s.Stands))));
        var late = await OldItemAsync(drop);
        AsCustodian();
        Assert.Equal(EvidenceDispositionRequest.ItemsFixedCode, await CodeAsync(() =>
            Send(new ChangeDispositionRequestCommand(asked.Id, 2, Incinerate with { DestructionMethodCode = "Smelting" }, [late.Item]))));
    }

    // ---- Sign-offs ----

    [Fact]
    public async Task The_sign_offs_the_agency_asks_for_are_loosened_in_thirty_days_and_the_rules_ask_for_theirs_whatever_it_says()
    {
        var drop = await RoomAsync();
        var (knife, sample, old) = (await OldItemAsync(drop), await OldItemAsync(drop, EvidenceRetentionClasses.Biological), await StoredItemAsync(drop, 900, closedDaysAgo: null));
        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, "None");
        var asked = await AskAsync(knife, sample, old);
        async Task<Dictionary<string, string>> NeededAsync() => (await ReadAsync(asked.Id)).Items.ToDictionary(i => i.TagNumber, i => string.Join(",", i.SignOffsNeeded));
        Assert.All((await NeededAsync()).Values, n => Assert.Equal("CaseOfficer,Prosecutor", n));

        await DueAsync(ConfigurationKeys.EvidenceDispositionSignOffsPending);
        // Kept until a sign-off: the prosecutor's. Closed before that time was kept, so no day comes: both.
        Assert.Equal(new Dictionary<string, string> { [knife.Tag] = "", [sample.Tag] = "Prosecutor", [old.Tag] = "CaseOfficer,Prosecutor" }, await NeededAsync());
        AsApprover();
        Assert.Equal([sample.Tag, old.Tag], (await RefusedAsync(() => ApproveAsync(asked.Id, knife, sample, old))).Keys);
        await ApproveAsync(asked.Id, knife);

        // Asked for again, it is at once.
        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, "CaseOfficer");
        AsCustodian();
        Assert.Equal("CaseOfficer,Prosecutor", (await NeededAsync())[sample.Tag]);
    }

    [Fact]
    public async Task What_was_once_held_as_evidence_is_signed_off_and_what_never_was_is_not()
    {
        var drop = await RoomAsync();
        var (once, never) = (await OldItemAsync(drop), await StoredItemAsync(drop, 900, 800, reason: EvidenceCustodyReason.FoundProperty));
        AsCustodian();
        var request = await Send(new RequestReclassificationCommand(once.Item, EvidenceCustodyReason.Safekeeping, EvidenceCategories.GeneralEvidence, "Owner identified."));
        AsApprover();
        await Send(new ConfirmReclassificationCommand(once.Item, request.EventId, Confirm: true));
        // An approver's part in the item, and no custodian's: they still decide it.
        var asked = await AskAsync(once, never);
        AsApprover();
        var read = (await ReadAsync(asked.Id)).Items.ToDictionary(i => i.TagNumber);
        Assert.Equal((2, 0), (read[once.Tag].SignOffsNeeded.Count, read[never.Tag].SignOffsNeeded.Count));
        Assert.True(read[once.Tag].CallerMayDecide);
        // The commander is the case officer of both, and only the one waits for them.
        var alone = await AskAsync((await StoredItemAsync(drop, 900, 800, reason: EvidenceCustodyReason.FoundProperty)));
        AsCommander();
        Assert.True((await ReadAsync(alone.Id)).Items.Single().IsCaseOfficer);
        Assert.Equal([asked.Id], (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).Items.Select(r => r.Id));
        await SetAsync(ConfigurationKeys.EvidenceDispositionSignOffs, nameof(EvidenceSignOffKind.Prosecutor));
        await DueAsync(ConfigurationKeys.EvidenceDispositionSignOffsPending);
        Assert.Empty((await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).Items);
    }

    [Fact]
    public async Task The_case_officer_is_the_investigator_of_the_reports_case_and_else_whoever_answers_for_the_report()
    {
        var drop = await RoomAsync();
        var (written, answered, investigated) = (await OldItemAsync(drop), await OldItemAsync(drop), await OldItemAsync(drop));
        async Task InvestigatesAsync(Guid incident, Guid officer)
        {
            AsCommander();
            var caseId = await CaseAsync(incident, CaseStatus.Unassigned);
            await using var db = CreateDb();
            (await db.Cases.SingleAsync(c => c.Id == caseId)).Assign(officer, null, null, Commander, Now);
            await db.SaveChangesAsync();
            await SetCaseStatusAsync(caseId, CaseStatus.Closed);
            var closed = DaysAgo(400);
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.ClosedAtUtc, closed));
        }
        await AnswersForAsync(answered.Incident, Reader);
        await AnswersForAsync(investigated.Incident, Reader);
        await InvestigatesAsync(investigated.Incident, Detective);

        var asked = await AskAsync(written, answered, investigated);
        foreach (var (user, own) in new[] { (Commander, written), (Reader, answered), (Detective, investigated) })
        {
            As(user, RoleNames.Officer);
            Assert.Equal([own.Tag], (await ReadAsync(asked.Id)).Items.Where(i => i.IsCaseOfficer).Select(i => i.TagNumber));
            Assert.Equal(1, (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).TotalCount);
            Assert.Equal(new[] { written, answered, investigated }.Except([own]).Select(h => h.Tag).Order(),
                (await RefusedAsync(() => OfficerSignsAsync(asked.Id, written, answered, investigated))).Keys.Order());
            await OfficerSignsAsync(asked.Id, own);
            Assert.Equal(0, (await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true))).TotalCount);
        }
    }

    [Fact]
    public async Task An_arrests_evidence_is_its_incidents_investigators_to_sign_for()
    {
        var drop = await RoomAsync();
        AsCommander();
        var incident = await CreateIncidentAsync();
        var arrest = await ArrestAsync(incident);
        var property = await PropertyAsync();
        var entry = await EntryAsync(InvolvementOwnerTypes.Arrest, arrest, property);
        var taken = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Arrest, arrest, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop));
        await AlterItemAsync(taken.Id, s => s.SetProperty(i => i.Status, EvidenceStatus.InStorage));
        var caseId = await CaseAsync(incident, CaseStatus.Unassigned);
        await using (var db = CreateDb())
        {
            (await db.Cases.SingleAsync(c => c.Id == caseId)).Assign(Detective, null, null, Commander, Now);
            await db.SaveChangesAsync();
        }
        // Everything is still open: to a court it goes all the same.
        var asked = await AskAsync(EvidenceDispositionKind.TransferPermanently, new EvidenceDispositionTerms("The court keeps it.", PartyCode: EvidenceParties.Court), taken.Id);
        As(Detective, RoleNames.Investigator);
        Assert.True((await ReadAsync(asked.Id)).Items.Single().IsCaseOfficer);
        AsCommander();
        Assert.False((await ReadAsync(asked.Id)).Items.Single().IsCaseOfficer); // who wrote both, and has an investigator in their place

        // Another incident of the same arrest, with a case of its own: the officer of either signs, once for both.
        var second = await CreateIncidentAsync();
        var secondCase = await CaseAsync(second, CaseStatus.Unassigned);
        async Task AssignAsync(Guid officer)
        {
            await using var db = CreateDb();
            (await db.Cases.SingleAsync(c => c.Id == secondCase)).Assign(officer, null, null, Commander, Now);
            await db.SaveChangesAsync();
        }
        await using (var db = CreateDb())
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, second, arrest, Commander));
            await db.SaveChangesAsync();
        }
        await AssignAsync(Reader);
        foreach (var officer in new[] { Detective, Reader })
        {
            As(officer, RoleNames.Investigator);
            Assert.True((await ReadAsync(asked.Id)).Items.Single() is { IsCaseOfficer: true, CallerMaySignAsCaseOfficer: true });
        }
        await Send(new SignOffAsCaseOfficerCommand(asked.Id, 1, [taken.Id]));
        // It stands though the case is another's since.
        await AssignAsync(Boss);
        As(Boss, RoleNames.Investigator);
        Assert.True((await ReadAsync(asked.Id)).Items.Single() is { IsCaseOfficer: true, CallerMaySignAsCaseOfficer: false, SignOffsNeeded: [EvidenceSignOffKind.Prosecutor] });
        Assert.Equal(EvidenceDispositionRequest.SignedOffCode, await CodeAsync(() => Send(new SignOffAsCaseOfficerCommand(asked.Id, 1, [taken.Id]))));
    }

    [Fact]
    public async Task A_supervisor_signs_for_a_case_officer_who_left_and_for_no_other()
    {
        var held = await OldItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        void AsBoss(params string[] without)
        {
            ActAs(Boss, AgencyA);
            ActWith(RolePermissions.For(RoleNames.InvestigationsSupervisor).Except(without).ToHashSet());
        }
        async Task<bool> SignsAsync()
        {
            // What a read tells them is what the act then does.
            var told = (await ReadAsync(asked.Id)).Items.Single();
            Assert.False(told.IsCaseOfficer);
            var signs = await TriesAsync();
            Assert.Equal(signs, told.CallerMaySignAsCaseOfficer);
            return signs;
        }
        async Task<bool> TriesAsync()
        {
            try
            {
                await OfficerSignsAsync(asked.Id, held);
                return true;
            }
            catch (EvidenceBatchRefusedException refused) when (refused.Refusals.Single().Code == "evidence.sign-off.not-case-officer")
            {
                return false;
            }
        }
        // Active, and one the directory leaves out while they still belong to the agency.
        AsBoss();
        _directory[Commander] = true;
        Assert.False(await SignsAsync());
        _directory[Commander] = false;
        AsBoss(Permissions.CaseSupervise);
        Assert.False(await SignsAsync());
        AsBoss();
        Assert.True(await SignsAsync());
        var signed = (await ReadAsync(asked.Id)).Items.Single();
        Assert.True(signed.SignOffs.Single().ForOfficerWhoLeft && !signed.CallerMaySignAsCaseOfficer);
        await using (var db = CreateDb())
            Assert.Contains("by a supervisor for a case officer who has left", (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(r => r.Message.Contains("signed off"))).Message);
        // And whoever signed for them does not decide it.
        ActWith(RolePermissions.For(RoleNames.InvestigationsSupervisor).Append(Permissions.EvidenceApproveDisposition).ToHashSet());
        Assert.Equal(EvidenceDispositionCodes.SeparationOfDuties, (await RefusedAsync(() => DenyAsync(asked.Id, held)))[held.Tag]);
    }

    // ---- Separation of duties, from what people really did ----

    [Theory]
    [InlineData("asked for it")]
    [InlineData("changed what is asked for")]
    [InlineData("moved it")]
    [InlineData("recorded the prosecutor's sign-off on an earlier request")]
    [InlineData("lifted a hold on it")]
    [InlineData("lifted a hold on its report")]
    [InlineData("lifted a hold on a report it was since taken off")]
    [InlineData("released its voided report")]
    [InlineData("recorded the end of a prosecution")]
    [InlineData("recorded the end of a prosecution on a citation")]
    [InlineData("recorded the end of a prosecution of an arrest since unlinked")]
    [InlineData("recorded the end of a prosecution only a filing names")]
    [InlineData("ended the link that held it")]
    public async Task Whoever_had_a_part_in_an_item_neither_approves_nor_denies_it_whatever_they_hold(string part)
    {
        var drop = await RoomAsync();
        var (held, other) = (await OldItemAsync(drop), await OldItemAsync(drop));
        void AsThem()
        {
            ActAs(Approver, AgencyA);
            ActWith(Everything); // an administrator's, and more
        }
        var asks = part == "asked for it" ? Approver : Custodian;
        switch (part)
        {
            case "moved it":
                await using (var db = CreateDb())
                {
                    var shelf = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && !l.IsTemporary && l.IsActive).Select(l => l.Id).FirstAsync();
                    AsThem();
                    await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, [held.Item], LocationId: shelf));
                }
                break;
            case "recorded the prosecutor's sign-off on an earlier request":
                var earlier = await AskAsync(held);
                AsThem();
                await Send(new RecordProsecutorSignOffCommand(earlier.Id, 1, [held.Item], Reyes));
                await Send(new CancelEvidenceDispositionCommand(earlier.Id, "Asked for by mistake."));
                break;
            case "lifted a hold on it":
                AsCommander();
                var onItem = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item));
                AsThem();
                await Send(new LiftEvidenceHoldCommand(onItem, "The suit settled."));
                break;
            case "lifted a hold on its report":
                AsCommander();
                var onReport = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: held.Incident));
                AsThem();
                await Send(new LiftEvidenceHoldCommand(onReport, "The suit settled."));
                break;
            case "lifted a hold on a report it was since taken off":
                AsCommander();
                var second = await CreateIncidentAsync();
                var entry = await EntryAsync(InvolvementOwnerTypes.Incident, second, held.Property);
                var onSecond = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: second));
                AsThem();
                await Send(new LiftEvidenceHoldCommand(onSecond, "The suit settled."));
                await DeletedAsync<PropertyInvolvement>(entry); // as an entry taken off before the item was evidence is
                break;
            case "released its voided report":
                await SetStatusAsync<Incident>(held.Incident, RecordStatus.Voided);
                AsThem();
                await Send(new ReleaseDerivedHoldCommand(EvidenceHoldReleaseKind.VoidedReport, InvolvementOwnerTypes.Incident, held.Incident, "Entered twice."));
                break;
            case "recorded the end of a prosecution only a filing names":
                // The arrest is of another incident: this one's case was filed for it, which holds the item until its prosecution ends.
                var elsewhere = await ArrestAsync(await CreateIncidentAsync());
                await BackdateArrestAsync(elsewhere);
                AsCommander();
                await FilingAsync(await CaseAsync(held.Incident, CaseStatus.Closed), elsewhere, sentAt: DaysAgo(750));
                var closed = DaysAgo(740);
                await using (var db = CreateDb())
                    await db.Cases.ExecuteUpdateAsync(s => s.SetProperty(c => c.ClosedAtUtc, closed));
                AsCustodian();
                Assert.Equal(EvidenceDispositionCodes.OnHold, (await RefusedAsync(() => AskAsync(EvidenceDispositionKind.Destroy, Incinerate, held.Item)))[held.Tag]);
                AsThem();
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, elsewhere, Today().AddDays(-700));
                break;
            case "recorded the end of a prosecution on a citation":
                var citation = await CitationAsync(held.Incident);
                AsThem();
                await ConcludeAsync(InvolvementOwnerTypes.Citation, citation);
                break;
            case "recorded the end of a prosecution":
            case "recorded the end of a prosecution of an arrest since unlinked":
            case "ended the link that held it":
                var arrest = await ArrestAsync(held.Incident);
                await BackdateArrestAsync(arrest);
                if (part == "ended the link that held it")
                {
                    AsThem();
                    await Send(new AcquireArrestLockCommand(arrest));
                    await Send(new UnlinkArrestFromIncidentCommand(arrest, held.Incident));
                    break;
                }
                AsThem();
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, arrest, Today().AddDays(-700));
                if (part.EndsWith("unlinked", StringComparison.Ordinal))
                {
                    AsCommander();
                    await Send(new AcquireArrestLockCommand(arrest));
                    await Send(new UnlinkArrestFromIncidentCommand(arrest, held.Incident));
                }
                break;
        }

        // Kept, not destroyed: what is asked here is only who decides.
        ActAs(asks, AgencyA);
        ActWith(asks == Approver ? Everything : RolePermissions.For(RoleNames.EvidenceTechnician));
        var keep = new EvidenceDispositionTerms("Civil suit may follow.");
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Retain, keep, [held.Item, other.Item]));
        var version = 1;
        if (part == "changed what is asked for")
        {
            AsThem();
            await Send(new ChangeDispositionRequestCommand(asked.Id, 1, keep with { Reason = "A suit was filed." }));
            AsCustodian();
            version = (await Send(new ChangeDispositionRequestCommand(asked.Id, 2, keep))).TermsVersion;
        }

        AsThem();
        // Whoever asked did so for both; any other part was in one item alone.
        var both = part is "asked for it" or "changed what is asked for";
        Assert.Equal(both ? [] : [other.Tag], (await ReadAsync(asked.Id)).Items.Where(i => i.CallerMayDecide).Select(i => i.TagNumber));
        foreach (var approve in new[] { true, false })
            Assert.Equal(new Dictionary<string, string> { [held.Tag] = EvidenceDispositionCodes.SeparationOfDuties },
                await RefusedAsync(() => Send(new DecideEvidenceDispositionCommand(asked.Id, version, approve, [held.Item], "Not for me."))));

        AsApprover(Approver2);
        Assert.Equal(EvidenceDispositionStatus.Approved,
            (await Send(new DecideEvidenceDispositionCommand(asked.Id, version, true, [held.Item, other.Item]))).Status);
    }

    // ---- An order of the register ----

    /// <summary>
    /// The register's read permission opens an order, and its page still keeps a line from some readers: here one that names a person, from whoever reads
    /// no name records (roadmap 1.20 PR 4d-2; 1.27). A disposal that names the order as its basis says that the order is about the report of its item,
    /// so to such a reader the order is as one that does not cover the item: no basis they can name, in the very words they are told of any other order the
    /// item is not covered by, and not shown on a request that somebody else made on it.
    /// </summary>
    [Fact]
    public async Task An_order_is_no_basis_and_is_not_shown_where_its_own_page_keeps_its_line_on_the_items_report_from_the_reader()
    {
        var drop = await RoomAsync();
        var (covered, elsewhere) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var (order, line) = await OrderAsync(CourtOrders.IncidentRecord, covered.Incident, CourtOrders.Obliterate);
        await OrderAsync(CourtOrders.IncidentRecord, elsewhere.Incident, CourtOrders.Obliterate);
        var naming = Incinerate with { CourtOrderId = order };
        Task<EvidenceDispositionOpened> RequestAsync(EvidenceDispositionTerms terms, Held item) =>
            Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, terms, [item.Item]));

        AsCommander(Permissions.NameRead);
        Assert.False(Assert.Single((await Send(new GetCourtOrderQuery(order)))!.ScopeLines, l => l.Id == line).Readable);
        // What they are told of an item on a report that this order has no line on, and another has: that another order holds it is theirs to know.
        async Task<List<(string Code, string Message)>> ToldAsync(Held item) => (await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => RequestAsync(naming, item)))
            .Refusals.Where(r => r.Item == item.Tag).Select(r => (r.Code, r.Message)).ToList();
        var kept = await ToldAsync(covered);
        Assert.Equal(EvidenceDispositionCodes.Order, kept[0].Code);
        Assert.StartsWith("The court order named does not cover this item.", kept[0].Message, StringComparison.Ordinal);
        Assert.Equal(await ToldAsync(elsewhere), kept);
        AsCommander(Permissions.NameRead);
        // Beside an item that the order does not cover in truth, which of the two it is does not show either.
        var both = (await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, naming, [covered.Item, elsewhere.Item])))).Refusals;
        Assert.Equal(both.Where(r => r.Item == covered.Tag).Select(r => (r.Code, r.Message)), both.Where(r => r.Item == elsewhere.Tag).Select(r => (r.Code, r.Message)));

        // Whoever is shown the line asks on the order's basis, and reads it on the request.
        AsCommander();
        var asked = await RequestAsync(naming, covered);
        var read = await ReadAsync(asked.Id);
        Assert.Equal((order, 0), (read.Terms.CourtOrderId!.Value, read.Items.Single().Blockers.Count));

        AsCommander(Permissions.NameRead);
        var unseen = await ReadAsync(asked.Id);
        Assert.Equal(((Guid?)null, false), (unseen.Terms.CourtOrderId, unseen.Terms.OrderDirectsDisposition));
        Assert.Equal([EvidenceDispositionCodes.OnHold], unseen.Items.Single().Blockers);
        Assert.DoesNotContain(order.ToString(), JsonSerializer.Serialize(unseen), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => ApproveAsync(asked.Id, covered)));
    }

    /// <summary>
    /// An item that two reports list, with a line of the order on each: one that the order's page keeps from the reader, and one it shows. The line shown says
    /// that the order is about the item, as the item's own page does of the hold, so there is nothing to keep: the order is a basis they may name, and sign off on.
    /// </summary>
    [Fact]
    public async Task An_order_with_one_line_told_and_one_kept_on_the_items_reports_is_a_basis_like_any_other()
    {
        var held = await OldItemAsync(await RoomAsync());
        var second = await SecondReportAsync(held);
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Obliterate, second);

        AsCommander(Permissions.NameRead);
        Assert.Equal([false, true], (await Send(new GetCourtOrderQuery(order)))!.ScopeLines.Select(l => l.Readable).Order());
        Assert.Contains((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds, h => h.CourtOrderId == order);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));
        var read = await ReadAsync(asked.Id);
        Assert.Equal((order, 0), (read.Terms.CourtOrderId!.Value, read.Items.Single().Blockers.Count));
    }

    /// <summary>
    /// Every kind of line that the order's page keeps from a reader keeps the order from them: one on a report that hides a victim's name, one on an arrest that
    /// lists her and the item, and one on the case of the item's report. An order that is closed since is asked the same way, by its lines.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.IncidentRecord, Permissions.RecordsPseudonym)]
    [InlineData(CourtOrders.ArrestRecord, Permissions.RecordsPseudonym)]
    [InlineData(CourtOrders.CaseRecord, Permissions.CaseRead)]
    public async Task An_order_is_not_shown_as_a_basis_for_a_line_on_a_victims_report_on_an_arrest_that_lists_them_or_on_a_case(string type, string without)
    {
        var drop = await RoomAsync();
        var (held, hers) = (await OldItemAsync(drop), await OldItemAsync(drop));
        AsCommander();
        var record = held.Incident;
        if (type == CourtOrders.CaseRecord)
            record = await CaseAsync(held.Incident, CaseStatus.Closed);
        else
        {
            var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
            var role = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
            var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, type == CourtOrders.ArrestRecord ? hers.Incident : held.Incident, victim, role));
            // The room is in a state with no evidence rules of its own, and none for a pseudonym either: hers is Texas's.
            await SetAsync(ConfigurationKeys.AgencyState, "TX");
            await Send(new RecordVictimPseudonymCommand(entry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
            await SetAsync(ConfigurationKeys.AgencyState, "OK");
            await SetAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On);
            if (type == CourtOrders.ArrestRecord)
            {
                // Long over, so that nothing but the order holds the item.
                record = await ArrestAsync(hers.Incident);
                await BackdateArrestAsync(record);
                await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, record, victim, role));
                await EntryAsync(InvolvementOwnerTypes.Arrest, record, held.Property);
                await ConcludeAsync(InvolvementOwnerTypes.Arrest, record, Today().AddDays(-790));
                var closed = DaysAgo(780);
                await using var db = CreateDb();
                await db.Arrests.Where(a => a.Id == record).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Closed).SetProperty(a => a.ClosedAtUtc, closed));
            }
        }
        var (order, line) = await OrderAsync(type, record, CourtOrders.Remove);
        var naming = new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]);
        async Task<Guid?> ShownAsync(Guid request, params string[] less)
        {
            AsCommander(less);
            return (await ReadAsync(request)).Terms.CourtOrderId;
        }

        AsCommander(without);
        Assert.False(Assert.Single((await Send(new GetCourtOrderQuery(order)))!.ScopeLines, l => l.Id == line).Readable);
        Assert.Equal(new Dictionary<string, string> { [held.Tag] = EvidenceDispositionCodes.Order }, await RefusedAsync(() => Send(naming)));
        AsCommander();
        var asked = (await Send(naming)).Id;

        Assert.Equal(order, await ShownAsync(asked));
        Assert.Null(await ShownAsync(asked, without));
        await EndOrderAsync(order);
        Assert.Equal(order, await ShownAsync(asked));
        Assert.Null(await ShownAsync(asked, without));
    }

    /// <summary>
    /// The list of requests that wait for the caller reads the same answer: without the order the item is on hold, which takes no sign-off away, so the case
    /// officer still finds the request there and signs, and learns of no order.
    /// </summary>
    [Fact]
    public async Task A_request_on_an_order_kept_from_the_case_officer_still_waits_for_their_sign_off()
    {
        var held = await OldItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Obliterate);
        AsCommander();
        await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));

        foreach (var without in new string[][] { [], [Permissions.NameRead] })
        {
            AsCommander(without);
            var waiting = await Send(new GetEvidenceDispositionsPageQuery(AwaitingMySignOff: true));
            Assert.Equal(1, waiting.TotalCount);
            Assert.DoesNotContain(order.ToString(), JsonSerializer.Serialize(waiting), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task An_order_is_the_basis_only_of_what_it_covers_and_only_for_who_may_open_the_register()
    {
        var drop = await RoomAsync();
        var (covered, not) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, covered.Incident, CourtOrders.Remove);
        var naming = Incinerate with { CourtOrderId = order };
        Assert.Equal([EvidenceDispositionCodes.OnHold], (await RefusedAsync(() => AskAsync(covered))).Values);

        // The technician may not open the register, so an order that is there and one that is not are the same to them.
        var there = await Assert.ThrowsAsync<DomainException>(() => AskAsync(EvidenceDispositionKind.Destroy, naming, covered.Item));
        var notThere = await Assert.ThrowsAsync<DomainException>(() => AskAsync(EvidenceDispositionKind.Destroy, naming with { CourtOrderId = Guid.NewGuid() }, covered.Item));
        Assert.Equal((EvidenceDispositionCodes.Order, there.Message), (there.Code, notThere.Message));

        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        Assert.Equal(new Dictionary<string, string> { [not.Tag] = EvidenceDispositionCodes.Order },
            await RefusedAsync(() => Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, naming, [covered.Item, not.Item]))));
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, naming, [covered.Item]));
        var read = await ReadAsync(asked.Id);
        Assert.Equal((order, false, 0), (read.Terms.CourtOrderId!.Value, read.PartNotShown, read.Items.Single().Blockers.Count));

        // Whoever may not open it learns only that something is out of their sight, and that the item is on hold, as any reader does.
        await BothSignAsync(asked.Id, covered);
        As(Approver, RoleNames.Supervisor);
        ActWith(RolePermissions.For(RoleNames.Supervisor).Except([Permissions.CourtOrderRead]).ToHashSet());
        var unseen = await ReadAsync(asked.Id);
        Assert.Equal(((Guid?)null, false, true, false), (unseen.Terms.CourtOrderId, unseen.Terms.OrderDirectsDisposition, unseen.PartNotShown, unseen.Items.Single().CallerMayDecide));
        Assert.Equal([EvidenceDispositionCodes.OnHold], unseen.Items.Single().Blockers);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => ApproveAsync(asked.Id, covered)));
        // Someone who could do neither is not told even that: seeing every item, they would know what else it is.
        As(Reader, RoleNames.Officer);
        Assert.Equal((false, (Guid?)null, true), ((await ReadAsync(asked.Id)).PartNotShown, (await ReadAsync(asked.Id)).Terms.CourtOrderId, (await ReadAsync(asked.Id)).WordsWithheld));

        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        // Withdrawn, the order holds nothing and is no basis any more.
        await EndOrderAsync(order);
        Assert.Equal([EvidenceDispositionCodes.Order], (await RefusedAsync(() => ApproveAsync(asked.Id, covered))).Values);
        await using (var db = CreateDb())
        {
            var again = await db.CourtOrders.SingleAsync(o => o.Id == order);
            db.Entry(again).Property(o => o.Status).CurrentValue = CourtOrders.Received;
            await db.SaveChangesAsync();
        }
        // Received again, it holds the item from then on, and is signed off as anything that begins is.
        await BothSignAsync(asked.Id, covered);
        As(Approver, RoleNames.Supervisor, Permissions.CourtOrderRead);
        Assert.Equal(EvidenceDispositionStatus.Approved, (await ApproveAsync(asked.Id, covered)).Status);
    }

    [Fact]
    public async Task An_order_to_seal_that_was_carried_out_is_named_to_a_custodian_of_records_alone()
    {
        var covered = await OldItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, covered.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var naming = Incinerate with { CourtOrderId = order };
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, naming, [covered.Item]));
        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, naming with { Reason = "Said better now." }));
        // The mark alone: carrying a seal out is a later slice (roadmap 1.20 PR 7b-1b).
        async Task SetAsync(string effect, DateTime? carriedOut)
        {
            await using var db = CreateDb();
            await db.CourtOrders.Where(o => o.Id == order).ExecuteUpdateAsync(s => s.SetProperty(o => o.Effect, effect).SetProperty(o => o.CarriedOutAtUtc, carriedOut));
        }
        async Task<(Guid? Order, Guid? Earlier, bool PartNotShown)> ShownToAsync(params string[] more)
        {
            As(Approver, RoleNames.Supervisor, [Permissions.CourtOrderRead, .. more]);
            var read = await ReadAsync(asked.Id);
            return (read.Terms.CourtOrderId, Assert.Single(read.EarlierTerms).CourtOrderId, read.PartNotShown);
        }

        // Until it is carried out, whoever reads the register sees it; and one that destroys, after it too.
        await SetAsync(CourtOrders.Seal, null);
        Assert.Equal((order, order, false), await ShownToAsync());
        await SetAsync(CourtOrders.Remove, Now);
        Assert.Equal((order, order, false), await ShownToAsync());

        // From then on it says whose records are sealed: to everybody else it is an order they may not open.
        await SetAsync(CourtOrders.Seal, Now);
        Assert.Equal(((Guid?)null, (Guid?)null, true), await ShownToAsync());
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new DecideEvidenceDispositionCommand(asked.Id, 2, true, [covered.Item]))));
        Assert.Equal((order, order, false), await ShownToAsync(Permissions.RestrictedSealed));
    }

    // ---- Who is shown what ----

    [Fact]
    public async Task A_request_is_shown_to_who_sees_an_item_of_it_without_the_words_and_part_of_it_cannot_be_decided()
    {
        var drop = await RoomAsync();
        var (open, secret) = (await OldItemAsync(drop), await OldItemAsync(drop));
        var asked = await AskAsync(open, secret);
        var alone = await AskAsync(await OldItemAsync(drop));
        await ProsecutorSignsAsync(asked.Id, open, secret);
        await RestrictAsync(secret.Incident);
        await using (var db = CreateDb())
        {
            var other = (await db.EvidenceDispositionItems.SingleAsync(i => i.EvidenceDispositionRequestId == alone.Id)).EvidenceItemId;
            await RestrictAsync((await db.EvidenceItems.SingleAsync(i => i.Id == other)).OwnerId);
        }

        As(Reader, RoleNames.Officer);
        var read = await ReadAsync(asked.Id);
        Assert.Equal((open.Tag, true, true), (Assert.Single(read.Items).TagNumber, read.PartNotShown, read.WordsWithheld));
        Assert.Equal((null, "Incineration"), (read.Terms.Reason, read.Terms.DestructionMethodCode));
        var signed = Assert.Single(read.Items[0].SignOffs);
        Assert.Equal((EvidenceSignOffKind.Prosecutor, null, null, null), (signed.Kind, signed.ProsecutorName, signed.ProsecutorOffice, signed.DocumentReference));
        Assert.Null(await Send(new GetEvidenceDispositionQuery(alone.Id)));
        var listed = Assert.Single((await Send(new GetEvidenceDispositionsPageQuery())).Items);
        Assert.Equal((asked.Id, 1), (listed.Id, listed.ItemCount));
        // A filter by an item they may not see says nothing of it.
        Assert.Equal((1, 0), ((await Send(new GetEvidenceDispositionsPageQuery(ItemId: open.Item))).TotalCount, (await Send(new GetEvidenceDispositionsPageQuery(ItemId: secret.Item))).TotalCount));

        AsApprover();
        Assert.False((await ReadAsync(asked.Id)).WordsWithheld);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => DenyAsync(asked.Id, open)));
        // Named, the other item is one that does not exist.
        As(Reader, RoleNames.Officer);
        Assert.Equal("evidence.not-found", (await RefusedAsync(() => OfficerSignsAsync(asked.Id, secret)))[secret.Item.ToString()]);
        // Its case officer signs for it, whether they may see it or not, and reads the words that concern them.
        ActAs(Commander, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer));
        Assert.False((await ReadAsync(asked.Id)).WordsWithheld);
        await OfficerSignsAsync(asked.Id, open, secret);

        ActAs(Approver, AgencyB);
        ActWith(Everything);
        Assert.Null(await Send(new GetEvidenceDispositionQuery(asked.Id)));
        Assert.Empty((await Send(new GetEvidenceDispositionsPageQuery())).Items);
        Assert.Equal("Evidence disposition record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => DenyAsync(asked.Id, open))).Message);
    }

    [Fact]
    public async Task Why_an_item_was_denied_before_is_shown_to_its_own_case_officer_and_not_to_another_items()
    {
        var drop = await RoomAsync();
        var (mine, theirs) = (await OldItemAsync(drop), await OldItemAsync(drop));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == theirs.Incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedBy, Detective));
        var before = await AskAsync(mine, theirs);
        AsApprover();
        await DenyAsync(before.Id, mine, theirs);
        var asked = await AskAsync(mine, theirs);
        async Task<Dictionary<string, string?>> NotesAsync() =>
            (await ReadAsync(asked.Id)).Items.ToDictionary(i => i.TagNumber, i => Assert.Single(i.EarlierDenials).Note);
        ActAs(Commander, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Officer));
        Assert.Equal(("Xylophone: not yet.", null), ((await NotesAsync())[mine.Tag], (await NotesAsync())[theirs.Tag]));
        As(Detective, RoleNames.Officer);
        Assert.Equal((null, "Xylophone: not yet."), ((await NotesAsync())[mine.Tag], (await NotesAsync())[theirs.Tag]));
        AsApprover();
        Assert.All((await NotesAsync()).Values, note => Assert.Equal("Xylophone: not yet.", note));
        As(Reader, RoleNames.Officer);
        Assert.All((await NotesAsync()).Values, Assert.Null);
    }

    [Fact]
    public async Task The_list_filters_by_status_and_kind_and_sorts_by_day_or_number()
    {
        var drop = await RoomAsync();
        var first = await AskAsync(await OldItemAsync(drop));
        var second = await AskAsync(EvidenceDispositionKind.Retain, new EvidenceDispositionTerms("Civil suit may follow."), (await OldItemAsync(drop)).Item);
        AsApprover();
        await Send(new CancelEvidenceDispositionCommand(first.Id, "Asked for by mistake."));
        async Task<Guid[]> ListAsync(GetEvidenceDispositionsPageQuery query) => (await Send(query)).Items.Select(i => i.Id).ToArray();
        Assert.Equal([second.Id, first.Id], await ListAsync(new()));
        Assert.Equal([first.Id, second.Id], await ListAsync(new(SortField: EvidenceDispositionSortFields.Number, SortDescending: false)));
        Assert.Equal([first.Id], await ListAsync(new(Status: EvidenceDispositionStatus.Cancelled)));
        Assert.Equal([second.Id], await ListAsync(new(Kind: EvidenceDispositionKind.Retain)));
        await Assert.ThrowsAsync<ValidationException>(() => ListAsync(new(SortField: "reason")));
        // Keeping an item asks for nobody's sign-off, so it waits for no case officer.
        AsCommander();
        Assert.Empty(await ListAsync(new(AwaitingMySignOff: true)));
    }
}

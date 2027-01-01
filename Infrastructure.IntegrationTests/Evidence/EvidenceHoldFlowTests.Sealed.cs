using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

// Evidence of a report a court sealed (roadmap 1.20; the owner's ruling of 23 December 2026, Documents/rulings/1.20.md): the property room is told the
// tag, the shelf and "legal hold", by every read, print and refusal, and moves the item and checks it in; a custodian of records has the rest. Nobody
// else is told of it. An item of a report that is sensitive or internal, and not sealed, stays as the other parts of this class have it.
public sealed partial class EvidenceHoldFlowTests
{
    private const string LegalHoldCode = "evidence.legal-hold";

    /// <summary>Every agency permission but the one that opens a sealed record: a custodian of evidence who may do anything else.</summary>
    private void AsRoomBoss(params string[] without) => AsCommander([Permissions.RestrictedSealed, .. without]);

    private Task SealAsync(Guid incident) => SaveAsync(db => db.Set<RestrictedRecord>().Add(new RestrictedRecord(incident, JurisdictionId, AgencyA,
        RestrictableRecordTypes.Incident, RecordRestrictions.Sealed, Now)));

    private async Task<Guid[]> ListedAsync(GetEvidenceItemsPageQuery? query = null)
    {
        var page = await Send((query ?? new GetEvidenceItemsPageQuery()) with { PageSize = 100 });
        Assert.Equal(page.Items.Count, page.TotalCount);
        return page.Items.Select(i => i.Id).ToArray();
    }

    /// <summary>The fields that say anything: neither null, false, nor an empty list.</summary>
    private static string[] Told(object dto) => JsonSerializer.SerializeToElement(dto, dto.GetType()).EnumerateObject()
        .Where(p => p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False) && !(p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0))
        .Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private static readonly string[] TagAndShelf = ["Id", "LocationId", "LocationPath", "TagNumber", "TagOnly"];

    // ---- What is read ----

    [Fact]
    public async Task Evidence_staff_are_told_of_a_sealed_reports_item_by_its_tag_its_shelf_and_legal_hold_alone()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await SealAsync(coat.Incident);

        AsCustodian();
        _audit.Clear();
        var view = (await Send(new GetEvidenceItemQuery(coat.Item)))!;
        Assert.Equal(TagAndShelf, Told(view));
        Assert.Equal((coat.Tag, await LocationAsync("MAIN-GEN"), true), (view.TagNumber, view.LocationId!.Value, view.LocationPath!.EndsWith("General shelving", StringComparison.Ordinal)));
        // The view is on the record as any other of the item, and names no report.
        Assert.Equal([coat.Item], Assert.Single(_audit.Entries).Subjects.Select(s => s.RecordId!.Value));
        Assert.Null(await Send(new GetEvidenceChainQuery(coat.Item)));
        Assert.Equal(TagAndShelf, Told(Assert.Single(await Send(new FindEvidenceByTagQuery(coat.Tag)))));

        var held = (await Send(new GetEvidenceHoldsQuery(coat.Item, IncludeLifted: true)))!;
        Assert.Equal((coat.Tag, (EvidenceRetentionDto?)null), (held.TagNumber, held.Retention));
        Assert.Equal(new EvidenceHoldDto(EvidenceHoldReason.LegalHold, null, null, null, false, null, null, null, null, null, null, null, null), Assert.Single(held.Holds));
        Assert.Null(await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, coat.Incident)));

        var listed = Assert.Single((await Send(new GetEvidenceItemsPageQuery())).Items, i => i.Id == coat.Item);
        Assert.Equal(TagAndShelf, Told(listed));
        Assert.False((await Send(new GetEvidenceItemQuery(knife.Item)))!.TagOnly);

        // A custodian of records has it as any item, its report with it.
        AsCommander();
        var whole = (await Send(new GetEvidenceItemQuery(coat.Item)))!;
        Assert.Equal((false, coat.Incident, 1), (whole.TagOnly, whole.OwnerId!.Value, whole.Quantity!.Value));
        Assert.Equal(2, (await Send(new GetEvidenceChainQuery(coat.Item)))!.Events.Count);
        Assert.Contains(coat.Item, await ListedAsync(new(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: coat.Incident)));

        // To anyone who does not keep the room it is not there, whatever else they may do, and whoever took it in.
        AsRoomBoss(Permissions.EvidenceCustody);
        Assert.Null(await Send(new GetEvidenceItemQuery(coat.Item)));
        Assert.Empty(await Send(new FindEvidenceByTagQuery(coat.Tag)));
        Assert.Null(await Send(new GetEvidenceHoldsQuery(coat.Item)));
        Assert.Equal([knife.Item], await ListedAsync());
        Assert.Empty(await ListedAsync(new(OnHold: true)));
    }

    /// <summary>A report may carry other marks beside the seal, which open nothing; and the seal is read on every read, so a lifted one leaves nothing behind.</summary>
    [Theory]
    [InlineData(RecordRestrictions.Sealed)]
    [InlineData(RecordRestrictions.Sealed | RecordRestrictions.Juvenile)]
    [InlineData(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder)]
    public async Task Another_mark_beside_the_seal_tells_no_more_and_a_lifted_seal_gives_all_of_it_back(RecordRestrictions marks)
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var asked = (await AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item, knife.Item)).Id;
        async Task<string> ReadAllAsync()
        {
            AsCustodian();
            object?[] read =
            [
                await Send(new GetEvidenceItemQuery(coat.Item)), await Send(new GetEvidenceChainQuery(coat.Item)), await Send(new GetEvidenceHoldsQuery(coat.Item)),
                await Send(new GetEvidenceItemsPageQuery(SortField: EvidenceListSortFields.Intake, SortDescending: false)), await ReadAsync(asked),
                await Send(new GetEvidenceChainQuery(knife.Item)),
            ];
            return JsonSerializer.Serialize(read);
        }
        async Task<int> MaskedAsync()
        {
            AsRoomBoss();
            return (await Send(new GetJurisdictionAuditLogsQuery(new() { PageSize = 200 }))).Items.Count(r => r.RecordType == AuditLogQueryExecutor.SealedRecordType);
        }
        var before = await ReadAllAsync();
        Assert.Equal(0, await MaskedAsync());

        await SaveAsync(db => db.Set<RestrictedRecord>().Add(new RestrictedRecord(coat.Incident, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, marks, Now)));
        AsCustodian();
        Assert.Equal(TagAndShelf, Told((await Send(new GetEvidenceItemQuery(coat.Item)))!));
        Assert.Null(await Send(new GetEvidenceChainQuery(coat.Item)));
        Assert.True((await ReadAsync(asked)).WordsWithheld);
        Assert.NotEqual(0, await MaskedAsync());

        await SaveAsync(db => db.Set<RestrictedRecord>().Single(r => r.RecordId == coat.Incident).Set(RecordRestrictions.None, Now));
        Assert.Equal(before, await ReadAllAsync());
        Assert.Equal(0, await MaskedAsync());
    }

    /// <summary>A filter it answered to, or its place among the dates, would say what is not told of it.</summary>
    [Fact]
    public async Task The_list_finds_a_sealed_reports_item_by_what_is_told_of_it_and_by_nothing_else()
    {
        var drop = await RoomAsync();
        var (first, coat, last) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await SealAsync(coat.Incident);
        var shelf = await LocationAsync("MAIN-GEN");

        AsCustodian();
        // By intake it would be between the two.
        Assert.Equal([first.Item, last.Item, coat.Item], await ListedAsync(new(SortField: EvidenceListSortFields.Intake, SortDescending: false)));
        Assert.Equal([last.Item, first.Item, coat.Item], await ListedAsync(new(SortField: EvidenceListSortFields.Intake, SortDescending: true)));
        Assert.Equal(coat.Item, (await ListedAsync(new(SortField: EvidenceListSortFields.Due, SortDescending: false)))[^1]);
        Assert.Equal(coat.Item, (await ListedAsync(new(SortField: EvidenceListSortFields.Due, SortDescending: true)))[^1]);
        Assert.Equal([first.Item, coat.Item, last.Item], await ListedAsync(new(SortField: EvidenceListSortFields.Tag, SortDescending: false)));
        // Across pages too.
        var second = await Send(new GetEvidenceItemsPageQuery(SortField: EvidenceListSortFields.Intake, SortDescending: false, PageNumber: 2, PageSize: 2));
        Assert.Equal((3, coat.Item, true), (second.TotalCount, Assert.Single(second.Items).Id, second.Items[0].TagOnly));

        Assert.Contains(coat.Item, await ListedAsync(new(LocationId: shelf)));
        Assert.Equal([coat.Item], await ListedAsync(new(OnHold: true)));
        foreach (var filter in new GetEvidenceItemsPageQuery[]
                 {
                     new(Status: EvidenceStatus.InStorage), new(CustodyReason: EvidenceCustodyReason.Evidence), new(RetentionClass: EvidenceRetentionClasses.General),
                     new(LocationId: shelf, Status: EvidenceStatus.InStorage), new(OnHold: true, Status: EvidenceStatus.InStorage),
                     new(OwnerType: InvolvementOwnerTypes.Incident), new(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: coat.Incident), new(HeldByMe: true),
                 })
            Assert.DoesNotContain(coat.Item, await ListedAsync(filter));
        Assert.Contains(first.Item, await ListedAsync(new(Status: EvidenceStatus.InStorage)));

        // Out to somebody, it is on no shelf, and is said to be with nobody but its holder.
        AsCommander();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item], UserId: Commander, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)));
        AsCustodian();
        Assert.Equal(["Id", "TagNumber", "TagOnly"], Told((await Send(new GetEvidenceItemQuery(coat.Item)))!));
        Assert.DoesNotContain(coat.Item, await ListedAsync(new(Overdue: true)));
        Assert.DoesNotContain(coat.Item, await ListedAsync(new(LocationId: shelf)));
        Assert.DoesNotContain((await Send(new GetEligibleEvidenceQuery())).Items, e => e.Item.Id == coat.Item);
        AsRoomBoss();
        Assert.Equal([coat.Item], await ListedAsync(new(HeldByMe: true)));
        var mine = await Send(new GetMyEvidenceQuery());
        Assert.Equal(["Id", "TagNumber", "TagOnly"], Told(Assert.Single(mine.Holding)));
        Assert.Empty(mine.ToReceive.Concat(mine.ToAccept).Concat(mine.ToWitness).Concat(mine.Submitted));
    }

    [Fact]
    public async Task What_waits_on_somebody_for_a_sealed_reports_item_waits_for_a_custodian_of_records_instead()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        InDirectory(Custodian2, RoleNames.EvidenceTechnician);
        AsCustodian();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item], UserId: Custodian2, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)));
        AsCustodian(Custodian2);
        Assert.Equal(coat.Item, Assert.Single((await Send(new GetMyEvidenceQuery())).ToReceive).Id);
        await SealAsync(coat.Incident);

        AsCustodian(Custodian2);
        Assert.Empty((await Send(new GetMyEvidenceQuery())).ToReceive);
        var handOff = (await ItemAsync(coat)).PendingHandOffEventId!.Value;
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(new ConfirmEvidenceActCommand(coat.Item, handOff))));
        // A custodian of records it was handed to still takes it.
        ActWith(Everything);
        await Send(new ConfirmEvidenceActCommand(coat.Item, handOff));
        Assert.Equal((EvidenceStatus.CheckedOut, (Guid?)Custodian2), ((await ItemAsync(coat)).Status, (await ItemAsync(coat)).HolderUserId));
    }

    /// <summary>Another report that lists the item, or an incident its arrest is on, may be the sealed one: it is told as the item's own would be.</summary>
    [Fact]
    public async Task A_hold_that_comes_from_a_sealed_report_reads_as_a_legal_hold_and_from_an_internal_one_as_a_related_report()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var second = await SecondReportAsync(coat);
        await SetStatusAsync<Incident>(second, RecordStatus.Open);
        await RestrictAsync(second);
        AsCustodian();
        var related = Assert.Single((await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds);
        Assert.Equal((EvidenceHoldReason.ReportOpen, true, (Guid?)null), (related.Reason, related.OnUnseenReport, related.OwnerId));

        await SaveAsync(db => db.Set<RestrictedRecord>().Single(r => r.RecordId == second).Set(RecordRestrictions.Sealed, Now));
        AsCustodian();
        Assert.Equal(["Reason"], Told(Assert.Single((await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds)));
        Assert.Equal(EvidenceHoldReason.LegalHold, Assert.Single((await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds).Reason);
        AsCommander();
        Assert.Equal((EvidenceHoldReason.ReportOpen, (Guid?)second), ((await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds.Single().Reason, (await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds.Single().OwnerId));
    }

    // ---- What is done ----

    [Fact]
    public async Task Evidence_staff_move_a_sealed_reports_item_and_check_it_in_and_every_other_act_waits_for_a_custodian_of_records()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await SealAsync(coat.Incident);
        var (general, vault) = (await LocationAsync("MAIN-GEN"), await LocationAsync("MAIN-CASH"));
        InDirectory(Reader, RoleNames.Officer);
        InDirectory(Custodian2, RoleNames.EvidenceTechnician);
        async Task<(string Code, string Message)> RefusalOfAsync(RecordCustodyEventsCommand act)
        {
            var before = await ChainAsync(coat);
            var refused = Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(act))).Refusals);
            Assert.Equal(coat.Tag, refused.Item);
            Assert.Equal(before, await ChainAsync(coat));
            return (refused.Code, refused.Message);
        }

        AsRoomBoss();
        var onHold = (LegalHoldCode, "The item is under a legal hold. A custodian of records does this.");
        RecordCustodyEventsCommand[] refused =
        [
            new(EvidenceCustodyKind.CheckedOut, [coat.Item], UserId: Commander, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)),
            new(EvidenceCustodyKind.CheckedOut, Tags: [coat.Tag], Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Lab Clerk", null), PurposeCode: "LaboratoryAnalysis", DueOn: new DateOnly(2099, 1, 15)),
            new(EvidenceCustodyKind.ReportedMissing, [coat.Item], Reason: "Not on the shelf"),
            new(EvidenceCustodyKind.MissingConfirmed, [coat.Item]),
            new(EvidenceCustodyKind.Found, [coat.Item], LocationId: general),
            new(EvidenceCustodyKind.Recounted, [coat.Item], Values: new EvidenceValuesInput(2, "PaperBag", "S-1"), WitnessUserId: Reader),
            new(EvidenceCustodyKind.Accepted, [coat.Item], LocationId: general, SealIntact: true),
            new(EvidenceCustodyKind.CheckoutExtended, [coat.Item], DueOn: new DateOnly(2099, 1, 15)),
            new(EvidenceCustodyKind.Withdrawn, [coat.Item]),
            // It is on a shelf, which the refusal of a check-in says no more of than of any other act.
            new(EvidenceCustodyKind.CheckedIn, [coat.Item], LocationId: general, SealIntact: true),
        ];
        foreach (var act in refused)
            Assert.Equal(onHold, await RefusalOfAsync(act));
        var item = await ItemAsync(coat);
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(new UpdateEvidenceNotesCommand(coat.Item, "Seen?", item.Version))));
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, coat.Item, Note: "Kept for a suit."))));

        // Where it is to go is refused in its own words, and a time given for the act is not taken: that it is before the last event would say when that was.
        AsCustodian();
        Assert.Equal("evidence.move.same", (await RefusalOfAsync(new(EvidenceCustodyKind.Moved, [coat.Item], LocationId: general))).Code);
        Assert.StartsWith("evidence.location.", (await RefusalOfAsync(new(EvidenceCustodyKind.Moved, [coat.Item], LocationId: drop))).Code, StringComparison.Ordinal);
        Assert.Equal("evidence.legal-hold.time", (await RefusalOfAsync(new(EvidenceCustodyKind.Moved, [coat.Item], LocationId: vault, OccurredAtUtc: DateTime.UtcNow.AddMinutes(-1)))).Code);
        // That somebody reported it missing is not said by which of the two refusals its own shelf is given.
        AsCommander();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReportedMissing, [coat.Item], Reason: "Not on the shelf"));
        AsCustodian();
        Assert.Equal("evidence.move.same", (await RefusalOfAsync(new(EvidenceCustodyKind.Moved, [coat.Item], LocationId: general))).Code);
        Assert.Equal(onHold, await RefusalOfAsync(new(EvidenceCustodyKind.Moved, [coat.Item], LocationId: vault)));
        AsCommander();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Found, [coat.Item], LocationId: general));
        AsCustodian();
        // A batch is all or nothing, whichever of its items is refused.
        Assert.Equal(LegalHoldCode, (await RefusalOfAsync(new(EvidenceCustodyKind.CheckedOut, [knife.Item, coat.Item], UserId: Custodian2, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)))).Code);
        Assert.Equal(EvidenceStatus.InStorage, (await ItemAsync(knife)).Status);

        var moved = await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, Tags: [coat.Tag, knife.Tag], LocationId: vault));
        Assert.Equal([(coat.Item, false, false), (knife.Item, true, true)], moved.Items.Select(i => (i.ItemId, i.Sequence is not null, i.Version is not null)));
        Assert.Equal(vault, (await Send(new GetEvidenceItemQuery(coat.Item)))!.LocationId);

        // Out by a custodian of records' act, whoever brings it back finds it a shelf; a move of it meanwhile says no more than that it is held.
        AsCommander();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item], UserId: Commander, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)));
        AsCustodian();
        Assert.Equal(onHold, await RefusalOfAsync(new(EvidenceCustodyKind.Moved, [coat.Item], LocationId: general)));
        Assert.Null(Assert.Single((await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedIn, [coat.Item], LocationId: general, SealIntact: true))).Items).Sequence);
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)general), ((await ItemAsync(coat)).Status, (await ItemAsync(coat)).LocationId));

        // Back from a laboratory it is checked in as well, by its tag, and from whom is not said.
        AsCommander();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item], Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Lab Clerk", null),
            PurposeCode: "LaboratoryAnalysis", DueOn: new DateOnly(2099, 1, 15)));
        AsCustodian();
        Assert.Equal(["Id", "TagNumber", "TagOnly"], Told((await Send(new GetEvidenceItemQuery(coat.Item)))!));
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedIn, Tags: [coat.Tag], LocationId: vault, SealIntact: true));
        Assert.Equal((EvidenceStatus.InStorage, (Guid?)vault), ((await ItemAsync(coat)).Status, (await ItemAsync(coat)).LocationId));

        // To an officer it is an item that does not exist.
        As(Reader, RoleNames.Officer);
        Assert.Equal(EvidenceItemRules.NotFoundCode, Assert.Single((await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() =>
            Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.HandedOver, [coat.Item], UserId: Custodian2)))).Refusals).Code);
    }

    // ---- Disposals ----

    [Fact]
    public async Task An_open_request_with_a_sealed_reports_item_waits_and_says_neither_why_nor_what_was_asked()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var asked = (await AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item, knife.Item)).Id;
        await BothSignAsync(asked, coat, knife);
        AsCustodian();
        Assert.Equal(("Brooks, Hannah", GiveBack.Reason), ((await ReadAsync(asked)).Terms.RecipientName, (await ReadAsync(asked)).Terms.Reason));
        await SealAsync(coat.Incident);

        AsCustodian();
        var read = await ReadAsync(asked);
        Assert.Equal(["ItemId", "LocationPath", "State", "TagNumber", "TagOnly"], Told(read.Items.Single(i => i.ItemId == coat.Item)).Union(["State"]).Order(StringComparer.Ordinal));
        Assert.Equal(EvidenceDispositionItemState.Open, read.Items.Single(i => i.ItemId == coat.Item).State);
        Assert.False(read.Items.Single(i => i.ItemId == knife.Item).TagOnly);
        Assert.Equal((true, true, true), (read.PartNotShown, read.WordsWithheld, read.Terms.RecipientNotShown));
        Assert.Equal(((string?)null, (string?)null, (Guid?)null), (read.Terms.Reason, read.Terms.RecipientName, read.Terms.RecipientNameId));
        Assert.DoesNotContain("Zebra", JsonSerializer.Serialize(read), StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single((await Send(new GetEvidenceDispositionsPageQuery())).Items).ItemCount);
        Assert.Empty((await Send(new GetEvidenceDispositionsPageQuery(ItemId: coat.Item))).Items);

        // Nobody else decides it, changes it or cancels it, and the sealed one's own case officer, its report's author, neither.
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(new CancelEvidenceDispositionCommand(asked, "Not needed after all"))));
        Assert.Equal(EvidenceDispositionAccess.UnseenCode, await CodeAsync(() => Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with { RecipientNameId = owner }))));
        Assert.Equal(LegalHoldCode, (await RefusedAsync(() => Send(new RemoveDispositionItemsCommand(asked, [coat.Item]))))[coat.Tag]);
        AsApprover();
        Assert.Equal([knife.Item], (await ReadAsync(asked)).Items.Select(i => i.ItemId));
        Assert.All((await ReadAsync(asked)).Items, i => Assert.False(i.CallerMayDecide));
        Assert.Equal(EvidenceDispositionAccess.UnseenCode, await CodeAsync(() => ApproveAsync(asked, knife)));
        AsRoomBoss();
        Assert.DoesNotContain((await ReadAsync(asked)).Items, i => i.TagOnly && (i.IsCaseOfficer || i.CallerMaySignAsCaseOfficer || i.CallerMayDecide));
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(new CancelEvidenceDispositionCommand(asked, "Not needed after all"))));

        // What is asked for the other item goes on where nothing of the sealed one is needed: its sign-off is recorded again, for terms changed since.
        AsCommander();
        await Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with { RecipientNameId = owner, Reason = "Zebra: asked for again." }));
        AsCustodian(Custodian2);
        var letter = Reyes with { SignedOn = Today() };
        await Send(new RecordProsecutorSignOffCommand(asked, 2, [knife.Item], letter));
        Assert.Contains((await ReadAsync(asked)).Items.Single(i => i.ItemId == knife.Item).SignOffs, s => s is { Kind: EvidenceSignOffKind.Prosecutor, TermsVersion: 2 });
        Assert.Equal(LegalHoldCode, (await RefusedAsync(() => Send(new RecordProsecutorSignOffCommand(asked, 2, [coat.Item], letter))))[coat.Tag]);

        // The room takes its own item off, to ask for it again; the request stays in the list as that item's past, with nothing on it that it counts.
        AsCustodian();
        await Send(new RemoveDispositionItemsCommand(asked, [knife.Item]));
        Assert.Equal((asked, 0), Assert.Single((await Send(new GetEvidenceDispositionsPageQuery(Status: EvidenceDispositionStatus.Requested))).Items.Select(r => (r.Id, r.ItemCount))));
        Assert.Equal(LegalHoldCode, (await RefusedAsync(() => AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item)))[coat.Tag]);

        // A custodian of records has all of it, and may end it.
        AsCommander();
        var whole = await ReadAsync(asked);
        Assert.Equal((false, false, "Brooks, Hannah"), (whole.PartNotShown, whole.WordsWithheld, whole.Terms.RecipientName));
        await Send(new CancelEvidenceDispositionCommand(asked, "Not needed after all"));
    }

    [Fact]
    public async Task A_request_of_sealed_reports_items_alone_is_no_request_to_the_property_room()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        var asked = (await AskAsync(coat)).Id;
        AsRoomBoss();
        Assert.Equal(asked, (await ReadAsync(asked)).Id);
        await SealAsync(coat.Incident);

        AsRoomBoss();
        Assert.Null(await Send(new GetEvidenceDispositionQuery(asked)));
        Assert.Empty((await Send(new GetEvidenceDispositionsPageQuery())).Items);
        AsCommander();
        Assert.Equal(asked, Assert.Single((await Send(new GetEvidenceDispositionsPageQuery())).Items).Id);
    }

    /// <summary>The other item's chain says to whom it went, and so whom the sealed one is to go to: once that is so the request no longer tells of it.</summary>
    [Fact]
    public async Task Once_another_item_of_it_went_back_the_request_no_longer_tells_of_the_sealed_one()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah", new DateTime(Today().Year - 12, 1, 1));
        var asked = await ApprovedAsync(Return, GiveBack with { RecipientNameId = owner }, coat, knife);
        await GiveBackAsync(asked, StolenCheck, new EvidencePartyReceipt("Theo Brooks"), items: [knife]);
        await SealAsync(coat.Incident);

        AsCustodian();
        var read = await ReadAsync(asked);
        Assert.Equal([knife.Item], read.Items.Select(i => i.ItemId));
        Assert.Equal((true, true), (read.PartNotShown, read.Terms.RecipientNotShown));
        Assert.Equal(EvidenceDispositionAccess.UnseenCode, await CodeAsync(() => Send(new CancelEvidenceDispositionCommand(asked, "Not needed after all"))));
        // The knife is not of a sealed report: whom it went back to stays told, and what was typed as the request was carried out does not.
        var release = (await Send(new GetEvidenceChainQuery(knife.Item)))!.Events[^1];
        Assert.Equal(("Brooks, Hannah", (string?)null, true), (release.RecipientName, release.ReceivedByName, release.WordsWithheld));

        // On paper as on the pages: the knife's chain names them; the request's record names nobody, nor says that it was a juvenile; and the
        // receipt, which prints the order, its condition and who took the items, is the custodian of records' to print.
        AsRoomBoss();
        var chain = Words(await PrintAsync(knife));
        Assert.Contains("Returned to: Brooks, Hannah", chain, StringComparison.Ordinal);
        var record = Words(await PrintRequestAsync(asked));
        Assert.Contains(knife.Tag, record, StringComparison.Ordinal);
        foreach (var said in new[] { "Brooks", "JUVENILE", "Contains juvenile", "Zebra", "Theo", coat.Tag })
            Assert.DoesNotContain(said, record, StringComparison.Ordinal);
        Assert.DoesNotContain("Theo", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("Zebra", chain, StringComparison.Ordinal);
        var receipt = new PrintEvidenceReceiptCommand([new EvidenceHandOffInput(knife.Item, release.Id)]);
        Assert.Equal(EvidenceDispositionAccess.UnseenCode, await CodeAsync(() => Send(receipt)));
        // Nor does correcting whom it names tell a right guess from a wrong one.
        var other = await CreateNameAsync("Okafor", "Chidi");
        foreach (var guess in new[] { owner, other })
            Assert.Equal("name.link.not-found", await CodeAsync(() =>
                Send(new RelinkNameRecordCommand(NameLinkRecordTypes.EvidenceRecipient, asked, guess, guess == owner ? other : owner, "Typed for the wrong person"))));

        // The custodian of records prints the knife's own papers. The request's record would name the coat, and goes to whoever received
        // the items: none is made while the coat's report is sealed (3.3 B9).
        AsCommander();
        Assert.Contains("Taken by: Theo Brooks", Words(await PrintAsync(knife)), StringComparison.Ordinal);
        Assert.Equal(SealedMarking.OutwardCode, await CodeAsync(() => PrintRequestAsync(asked)));
        Assert.False((await ReadAsync(asked)).Terms.RecipientNotShown); // on the page it is theirs to read
        await Send(receipt);
    }

    /// <summary>One reason is typed for every item a request disposes of: beside an item of a sealed report it may be about that one.</summary>
    [Fact]
    public async Task What_was_typed_of_a_disposal_is_withheld_where_its_request_had_a_sealed_reports_item()
    {
        var drop = await RoomAsync();
        var (coat, knife, alone) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var terms = new EvidenceDispositionTerms("Zebra: the other agency has the case.", PartyCode: "OtherAgency");
        async Task<Guid> TransferredAsync(params Held[] items)
        {
            var id = await ApprovedAsync(EvidenceDispositionKind.TransferPermanently, terms, items);
            AsCustodian();
            await Send(new CarryOutEvidenceDispositionCommand(id, 1, items.Select(i => i.Item).ToList(), Reason: "Walrus: written up at noon.",
                Receipt: new EvidencePartyReceipt("Dana Fox", "P-12", "Yak 26-114")));
            return id;
        }

        var together = await TransferredAsync(coat, knife);
        await TransferredAsync(alone);
        AsRoomBoss();
        async Task<EvidenceCustodyEventDto> EndOfAsync(Held held) => (await Send(new GetEvidenceChainQuery(held.Item)))!.Events[^1];
        Assert.Equal(("Walrus: written up at noon.", false), ((await EndOfAsync(knife)).Reason, (await EndOfAsync(knife)).WordsWithheld));
        await SealAsync(coat.Incident);

        AsRoomBoss();
        var end = await EndOfAsync(knife);
        Assert.Equal((EvidenceCustodyKind.TransferredPermanently, (string?)null, (string?)null, true), (end.Kind, end.Reason, end.ExternalReference, end.WordsWithheld));
        foreach (var paper in new[] { await PrintAsync(knife), await PrintRequestAsync(together) })
        {
            Assert.Contains("Reason: Not shown to the person who printed this", Words(paper), StringComparison.Ordinal);
            foreach (var typed in new[] { "Walrus", "Zebra", "Yak" })
                Assert.DoesNotContain(typed, Words(paper), StringComparison.Ordinal);
        }
        Assert.Equal(("Walrus: written up at noon.", false), ((await EndOfAsync(alone)).Reason, (await EndOfAsync(alone)).WordsWithheld));
        AsCommander();
        Assert.Equal(("Walrus: written up at noon.", false), ((await EndOfAsync(knife)).Reason, (await EndOfAsync(knife)).WordsWithheld));
        // On the page the custodian of records reads it. The knife's chain is read in court, where it may tell of the coat, whoever prints it (3.3 B9).
        var forCourt = Words(await PrintAsync(knife));
        Assert.Contains("Reason: Not shown to the person who printed this", forCourt, StringComparison.Ordinal);
        foreach (var typed in new[] { "Walrus", "Zebra", "Yak" })
            Assert.DoesNotContain(typed, forCourt, StringComparison.Ordinal);
        Assert.Contains("Walrus: written up at noon.", Words(await PrintAsync(alone)), StringComparison.Ordinal);
    }

    /// <summary>
    /// The chain of an item that is not a sealed report's is read in court: another report that lists the item, once a court has sealed it, holds it by a legal
    /// hold on the paper, for a custodian of records' print as for anybody's, and a hold of it that was lifted is not on the paper (3.3 B9).
    /// </summary>
    [Fact]
    public async Task A_chain_for_court_names_no_sealed_report_that_holds_the_item_whoever_prints_it()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var second = await SecondReportAsync(coat);
        await SetStatusAsync<Incident>(second, RecordStatus.Open);
        var lifted = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: second, Note: "Walrus: kept for the plea."));
        await Send(new LiftEvidenceHoldCommand(lifted, "Zebra: the plea is in."));
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: second, Note: "Yak: kept for the appeal."));
        async Task<string[]> HoldsOnPaperAsync() => [.. RowsOf(await PrintAsync(coat), "holds").Select(row => string.Join("|", row))];
        var before = await HoldsOnPaperAsync();
        Assert.Equal((3, 3), (before.Length, before.Count(h => h.Contains("Incident", StringComparison.Ordinal))));

        await SealAsync(second);

        AsCommander();
        var shown = (await Send(new GetEvidenceHoldsQuery(coat.Item, IncludeLifted: true)))!.Holds;
        Assert.Equal(3, shown.Count(h => h.OwnerId == second)); // on the page they are the custodian's to read
        var custodians = await PrintAsync(coat);
        var rows = await HoldsOnPaperAsync();
        Assert.All(rows, h => Assert.DoesNotContain("Incident", h, StringComparison.Ordinal));
        foreach (var typed in new[] { "Walrus", "Zebra", "Yak" })
            Assert.DoesNotContain(typed, Words(custodians), StringComparison.Ordinal);
        Assert.DoesNotContain(custodians.AlsoNames, s => s.RecordId == second);
        AsRoomBoss();
        Assert.Equal(await HoldsOnPaperAsync(), rows);
    }

    /// <summary>
    /// The same property taken in before on a report that a court sealed since has a tag of its own: no paper about the later one names it, whoever prints it, and
    /// it says, as it does to whoever sees less, that there could be one.
    /// </summary>
    [Fact]
    public async Task A_chain_for_court_names_no_tag_the_property_had_on_a_sealed_report_whoever_prints_it()
    {
        var drop = await RoomAsync();
        var before = await ShelvedItemAsync(drop);
        await SetStatusAsync<Incident>(before.Incident, RecordStatus.Open);
        await MissingAsync(before);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, before);
        AsCustodian();
        await Send(new CarryOutEvidenceDispositionCommand(request, 1, [before.Item]));
        AsCommander();
        var incident = await CreateIncidentAsync();
        var again = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, await EntryAsync(InvolvementOwnerTypes.Incident, incident, before.Property), EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-2"), DropOffLocationId: drop));
        var held = before with { Incident = incident, Item = again.Id, Tag = again.TagNumber };
        Assert.Equal($"{before.Tag} (no longer in custody)", FieldOf(await PrintAsync(held), "Same property under another tag"));

        await SealAsync(before.Incident);

        AsCommander(); // a custodian of records
        var chain = await PrintAsync(held);
        Assert.DoesNotContain(before.Tag, Words(chain), StringComparison.Ordinal);
        Assert.DoesNotContain(chain.AlsoNames, s => s.RecordId == before.Item);
        Assert.Contains("Any custody of the same property under a tag that is not in the printing person's sight", chain.NotIncluded);
    }

    /// <summary>A filing goes with its sealed arrest: what it holds stays held, by a legal hold to whoever the seal is closed to, and the arrest's to a custodian.</summary>
    [Fact]
    public async Task A_filing_on_a_sealed_arrest_holds_the_item_and_is_told_to_nobody_but_a_custodian_of_records()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        await SetStatusAsync<Incident>(coat.Incident, RecordStatus.Closed);
        var arrest = await ArrestAsync(coat.Incident);
        await FilingAsync(await CaseAsync(coat.Incident, CaseStatus.Closed), arrest);
        Assert.Equal(new[] { $"ProsecutionPending {arrest}", "ProsecutionPending report" }.Order(StringComparer.Ordinal), await HoldsAsync(coat));

        await SaveAsync(db => db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrest, JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, RecordRestrictions.Sealed, Now)));

        AsCommander();
        Assert.All(await HoldsAsync(coat), h => Assert.Equal($"ProsecutionPending {arrest}", h));
        var custodians = Assert.Single((await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds);
        Assert.Equal((EvidenceHoldReason.ProsecutionPending, (Guid?)arrest), (custodians.Reason, custodians.OwnerId));
        AsRoomBoss();
        var told = Assert.Single((await Send(new GetEvidenceHoldsQuery(coat.Item)))!.Holds);
        Assert.Equal((EvidenceHoldReason.LegalHold, (Guid?)null), (told.Reason, told.OwnerId));
        Assert.Contains(coat.Item, await ListedAsync(new(OnHold: true)));

        // The report itself is open to them, and what it says of a prosecution, or of the day given for its end, tells of no filing they do not find.
        Assert.False((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, coat.Incident)))!.ProsecutionPending);
        foreach (var day in new[] { new DateOnly(2020, 1, 1), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)) })
            Assert.Equal("evidence.hold.nothing-to-release",
                (await Assert.ThrowsAsync<DomainException>(() => ConcludeAsync(InvolvementOwnerTypes.Incident, coat.Incident, day))).Code);
        AsCommander();
        Assert.True((await Send(new GetReportEvidenceHoldsQuery(InvolvementOwnerTypes.Incident, coat.Incident)))!.ProsecutionPending);
    }

    /// <summary>Its changes are rows of the audit log of their own: of the item, of what holds it, of a request to dispose of it.</summary>
    [Fact]
    public async Task The_audit_log_says_that_evidence_of_a_sealed_record_was_touched_and_not_which()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, coat.Item, Note: "Kept for a suit."));
        var ofReport = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: coat.Incident, Note: "Kept for a suit."));
        var ofItem = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, coat.Item, Note: "Kept for a second suit."));
        // A lift's row has the release for its record.
        await Send(new LiftEvidenceHoldCommand(ofItem, "The suit settled."));
        await Send(new LiftEvidenceHoldCommand(ofReport, "The suit settled."));
        var ofKnife = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, knife.Item, Note: "Kept for a suit."));
        await Send(new LiftEvidenceHoldCommand(ofKnife, "The suit settled."));
        var asked = (await AskAsync(EvidenceDispositionKind.Retain, new EvidenceDispositionTerms("Still wanted.", ReviewOn: new DateOnly(2027, 6, 1)), coat.Item)).Id;
        // What was printed is said by the print's row in its content alone.
        AsCommander();
        await PrintAsync(coat);
        await PrintRequestAsync(asked);
        await SealAsync(coat.Incident);
        var about = new HashSet<Guid> { coat.Item, asked };
        await using (var db = CreateDb())
        {
            about.UnionWith(await db.EvidenceHolds.IgnoreQueryFilters().Where(h => h.EvidenceItemId == coat.Item || h.OwnerId == coat.Incident).Select(h => h.Id).ToListAsync());
            about.UnionWith(await db.RecordOutputs.IgnoreQueryFilters().Where(o => o.SubjectId == coat.Item || o.SubjectId == asked).Select(o => o.Id).ToListAsync());
            about.UnionWith(await db.EvidenceHoldReleases.IgnoreQueryFilters().Where(r => r.EvidenceHoldId == ofItem || r.EvidenceHoldId == ofReport).Select(r => r.Id).ToListAsync());
        }
        Assert.Equal(9, about.Count);
        List<Guid> rows;
        List<string> types;
        await using (var db = CreateDb())
        {
            rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => about.Contains(a.AggregateId)).Select(a => a.Id).ToListAsync();
            Assert.Equal(9, await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => rows.Contains(a.Id)).Select(a => a.AggregateId).Distinct().CountAsync());
            types = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => rows.Contains(a.Id)).Select(a => a.RecordType).Distinct().ToListAsync();
        }
        // A print's row has the type of what was printed.
        Assert.Equal(new[] { AuditSubjects.EvidenceDisposition, AuditSubjects.EvidenceHold, AuditSubjects.EvidenceItem }.Order(), types.Order());
        // A search that found it behind another item is filed under that one, and so is a list that had it, or a hold on it, or its request.
        // Somebody else's than the reader's: a reader's own lists stay as they are.
        var somebody = Guid.NewGuid();
        AuditLogReadModel Behind(AuditKind kind, string type, Guid id) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(kind), ActionType = kind.ToString(), EventType = nameof(FindEvidenceByTagQuery), Outcome = AuditOutcomes.Succeeded,
            Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = JurisdictionId, AgencyId = AgencyA, UserId = somebody, Source = "Web",
            Message = "Searched.", Subjects = [AuditSubject.ById(AuditSubjects.EvidenceItem, knife.Item), AuditSubject.ById(type, id)],
        }, null);
        List<AuditLogReadModel> behind =
        [
            Behind(AuditKind.Search, AuditSubjects.EvidenceItem, coat.Item), Behind(AuditKind.List, AuditSubjects.EvidenceItem, coat.Item),
            Behind(AuditKind.List, AuditSubjects.EvidenceHold, ofReport), Behind(AuditKind.List, AuditSubjects.EvidenceHold, ofItem),
            Behind(AuditKind.Export, AuditSubjects.EvidenceDisposition, asked),
        ];
        await SaveAsync(db => db.AuditLogReadModels.AddRange(behind));
        rows.AddRange(behind.Select(b => b.Id));

        async Task<IReadOnlyList<AuditLogEntryDto>> ReadLogAsync(bool asSuper, AuditLogSearchRequest search) => (await Send(asSuper
            ? new GetSuperAuditLogsQuery(search with { PageSize = 200 })
            : (MediatR.IRequest<AuditLogQueryResult>)new GetJurisdictionAuditLogsQuery(search with { PageSize = 200 }))).Items;
        foreach (var asSuper in new[] { false, true })
        {
            if (asSuper)
            {
                ActAs(Reader, Guid.Empty);
                ActInRole(RoleNames.Super);
            }
            else
            {
                // Somebody else than who did it all: of that, more below.
                AsRoomBoss();
                ActAs(Guid.NewGuid(), AgencyA);
            }

            var read = (await ReadLogAsync(asSuper, new())).Where(r => rows.Contains(r.Id)).ToList();
            Assert.Equal(rows.Count, read.Count);
            Assert.All(read, r => Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedMessage, Guid.Empty, string.Empty),
                (r.RecordType, r.Message, r.AggregateId, r.Payload)));
            foreach (var type in types)
                Assert.DoesNotContain(await ReadLogAsync(asSuper, new(RecordType: type)), r => rows.Contains(r.Id));
            Assert.Contains(await ReadLogAsync(asSuper, new(RecordType: AuditSubjects.EvidenceItem)), r => r.AggregateId == knife.Item);
            var lifted = await ReadLogAsync(asSuper, new(ActionType: "Lifted"));
            Assert.DoesNotContain(lifted, r => rows.Contains(r.Id));
            Assert.Contains(lifted, r => r.Payload.Contains(ofKnife.ToString("D"), StringComparison.OrdinalIgnoreCase));
        }

        // Who did it is not given their own changes, which beside what they asked for would say which item it is. What they printed reads as
        // of an item that is none.
        AsRoomBoss();
        List<Guid> changes, asks;
        await using (var db = CreateDb())
        {
            var own = db.AuditLogReadModels.IgnoreQueryFilters().Where(a => rows.Contains(a.Id) && a.UserId == Commander);
            changes = await own.Where(a => a.Category == AuditCategories.Change && !a.EventType.Contains("Output")).Select(a => a.Id).ToListAsync();
            asks = await own.Where(a => !changes.Contains(a.Id)).Select(a => a.Id).ToListAsync();
        }
        Assert.NotEmpty(changes);
        Assert.NotEmpty(asks);
        var theirs = (await ReadLogAsync(false, new())).Where(r => rows.Contains(r.Id)).ToDictionary(r => r.Id);
        Assert.Equal(rows.Except(changes).Order(), theirs.Keys.Order());
        Assert.All(asks, id => Assert.Equal((false, null), (theirs[id].RecordRestricted, theirs[id].NavigationUrl)));
        Assert.All(asks, id => Assert.NotEqual(AuditLogQueryExecutor.SealedRecordType, theirs[id].RecordType));
        Assert.All(rows.Except(changes).Except(asks), id => Assert.Equal(AuditLogQueryExecutor.SealedRecordType, theirs[id].RecordType));

        AsCommander();
        Assert.Equal(rows.Count - behind.Count, (await ReadLogAsync(false, new())).Count(r => about.Contains(r.AggregateId)));
        var full = await ReadLogAsync(false, new());
        Assert.All(behind, b => Assert.Contains(full, r => r.Id == b.Id && r.AggregateId == knife.Item));
    }

    [Fact]
    public async Task A_name_is_not_said_to_be_given_evidence_of_a_sealed_report_and_whom_it_went_to_is_not_told()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var (owner, other) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Okafor", "Chidi"));
        var asked = (await AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item, knife.Item)).Id;
        var (ownerNumber, otherNumber) = (await NameNumberAsync(owner), await NameNumberAsync(other));
        async Task<(int, int?)> SeenAsync() =>
            ((await Send(new GetNameLinksQuery(owner))).Count(l => l.RecordType == NameLinkRecordTypes.EvidenceRecipient && l.RecordId == asked),
                (await Send(new GetNameMergePreviewQuery(ownerNumber, otherNumber)))!.First.EvidenceReturns);
        AsRoomBoss();
        Assert.Equal((1, 1), await SeenAsync());

        // The page of the request does not say to whom its items go, so the person's page does not name the request.
        await SealAsync(coat.Incident);
        AsRoomBoss();
        Assert.Equal((0, 0), await SeenAsync());
        AsCommander();
        Assert.Equal((1, 1), await SeenAsync());
    }

    // ---- Counts and papers ----

    [Fact]
    public async Task A_count_takes_a_sealed_reports_item_as_a_tag_on_a_shelf()
    {
        var drop = await RoomAsync();
        var (coat, scarf, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await SealAsync(coat.Incident);
        await SealAsync(scarf.Incident);
        var shelf = await LocationAsync("MAIN-GEN");

        AsCustodian();
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, shelf));
        Assert.Equal([EvidenceInventoryResult.Found, EvidenceInventoryResult.Found],
            (await Send(new RecordInventoryScansCommand(count.Id, shelf, [coat.Tag, knife.Tag]))).Tags.Select(t => t.Result));
        await Send(new CompleteEvidenceInventoryCommand(count.Id));
        var read = (await Send(new GetEvidenceInventoryQuery(count.Id, EvidenceInventoryShow.All)))!;
        Assert.Equal((3, 2, 1), (read.ExpectedCount, read.Totals.Found, read.Totals.Missing));
        foreach (var held in new[] { coat, scarf })
        {
            var line = read.Lines.Items.Single(l => l.TagNumber == held.Tag);
            Assert.Equal(["Id", "LocationIdNow", "LocationPathNow", "TagOnly"], Told(line.Item!));
            Assert.Equal((held.Item, (Guid?)shelf), (line.Item!.Id, line.Item.LocationIdNow));
        }
        Assert.Equal("GeneralEvidence", read.Lines.Items.Single(l => l.TagNumber == knife.Tag).Item!.CategoryCode);

        AsRoomBoss();
        var missing = RowsOf(await Send(new PrintEvidenceInventoryCommand(count.Id)), "missing").Single();
        Assert.Equal([scarf.Tag, "Legal hold", "Not on this paper", (await ItemAsync(scarf)).LocationPath], missing);
        // Whoever may not be told of it has its tag on the count, as of any item they may not see.
        AsRoomBoss(Permissions.EvidenceCustody);
        Assert.Null((await Send(new GetEvidenceInventoryQuery(count.Id, EvidenceInventoryShow.All)))!.Lines.Items.Single(l => l.TagNumber == scarf.Tag).Item);
    }

    [Fact]
    public async Task The_papers_of_a_sealed_reports_item_say_its_tag_its_shelf_and_legal_hold_or_are_not_printed()
    {
        var drop = await RoomAsync();
        var (coat, knife) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCustodian();
        InDirectory(Reader, RoleNames.Officer);
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item], UserId: Reader, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)));
        var handOff = (await ItemAsync(coat)).PendingHandOffEventId!.Value;
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Withdrawn, [coat.Item]));
        var asked = (await AskAsync(coat, knife)).Id;
        await SealAsync(coat.Incident);
        var shelf = (await ItemAsync(coat)).LocationPath!;

        AsRoomBoss();
        Assert.Equal(LegalHoldCode, await CodeAsync(() => PrintAsync(coat)));
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(new PrintEvidenceReceiptCommand([new EvidenceHandOffInput(coat.Item, handOff)]))));
        var labels = (await Send(new PrintEvidenceLabelsCommand(Tags: [coat.Tag, knife.Tag]))).Labels;
        Assert.Equal((coat.Tag, coat.Tag, 0), (labels[0].Text, labels[0].Barcode, labels[0].Lines.Count));
        Assert.NotEmpty(labels[1].Lines);
        var export = Encoding.UTF8.GetString((await Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery()))).Content);
        Assert.Equal($"{coat.Tag},Legal hold,,,{shelf},,", export.Split(["\r\n", "\n"], StringSplitOptions.None).Single(l => l.StartsWith(coat.Tag, StringComparison.Ordinal)));
        // A disposal's record may leave the agency: it does not name the item at all.
        var record = Words(await PrintRequestAsync(asked));
        Assert.Contains(knife.Tag, record, StringComparison.Ordinal);
        Assert.DoesNotContain(coat.Tag, record, StringComparison.Ordinal);

        AsRoomBoss(Permissions.EvidenceCustody);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrintAsync(coat));
        // A chain of custody is read in court and at a laboratory: of a sealed report's item none is made, for the custodian of records neither (3.3 B9).
        AsCommander();
        Assert.Equal(SealedMarking.OutwardCode, await CodeAsync(() => PrintAsync(coat)));
        Assert.NotNull(await Send(new GetEvidenceChainQuery(coat.Item)));
    }

    /// <summary>
    /// A file and a label are read by others once they are made, so of a sealed report's item they say to a custodian of records what they say to the property room: the
    /// list's own rows, order and filters, the label and the discrepancy report are the same (roadmap 1.20 PR 10d). The screen still shows the custodian the item.
    /// </summary>
    [Fact]
    public async Task A_custodian_of_records_prints_of_a_sealed_reports_item_what_the_property_room_prints()
    {
        var drop = await RoomAsync();
        var (coat, scarf, knife, lamp) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var shelf = await LocationAsync("MAIN-GEN");
        AsCustodian();
        InDirectory(Reader, RoleNames.Officer);
        // With a due date, by which its place in the list would tell the day it comes back.
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item, knife.Item], UserId: Reader, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)));
        await SealAsync(coat.Incident);
        await SealAsync(scarf.Incident);
        AsCustodian();
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, shelf));
        await Send(new RecordInventoryScansCommand(count.Id, shelf, [coat.Tag, lamp.Tag]));
        await Send(new CompleteEvidenceInventoryCommand(count.Id));

        async Task<List<string>> PapersAsync()
        {
            var papers = new List<string>();
            foreach (var query in new GetEvidenceItemsPageQuery[]
                     {
                         new(), new(SortDescending: false), new(SortField: EvidenceListSortFields.Due), new(SortField: EvidenceListSortFields.Due, SortDescending: false),
                         new(SortField: EvidenceListSortFields.Tag), new(LocationId: shelf), new(OnHold: true), new(HeldByMe: true),
                         // What each of these would tell of a sealed report's item is more than its tag: it is in none of them.
                         new(Status: EvidenceStatus.InStorage), new(CustodyReason: EvidenceCustodyReason.Evidence), new(Eligible: true),
                         new(OwnerType: InvolvementOwnerTypes.Incident), new(OwnerType: InvolvementOwnerTypes.Incident, OwnerId: scarf.Incident),
                     })
            {
                var file = Encoding.UTF8.GetString((await Send(new ExportEvidenceListCommand(query))).Content);
                papers.Add(string.Join('\n', file.Split(["\r\n", "\n"], StringSplitOptions.None).Where(l => !l.Contains("Output ", StringComparison.Ordinal))));
            }
            papers.Add(JsonSerializer.Serialize((await Send(new PrintEvidenceLabelsCommand([coat.Item, scarf.Item, knife.Item]))).Labels));
            var report = await Send(new PrintEvidenceInventoryCommand(count.Id));
            papers.Add(JsonSerializer.Serialize(report.Sections.Select(s => new { s.Code, Blocks = s.Blocks.Select(b => (object)b) })));
            papers.Add(JsonSerializer.Serialize(report.NotIncluded));
            return papers;
        }
        AsRoomBoss();
        var room = await PapersAsync();
        AsCommander();
        Assert.Equal(room, await PapersAsync());

        // Which are the words for such an item, on every paper it is on, and the screen shows its custodian the rest.
        Assert.All(room.Take(6), file => Assert.Contains($"{scarf.Tag},Legal hold,,,", file, StringComparison.Ordinal));
        Assert.All(room.Skip(8).Take(5), file => Assert.DoesNotContain(scarf.Tag, file, StringComparison.Ordinal));
        Assert.Contains(knife.Tag, room[9], StringComparison.Ordinal);
        Assert.False((await Send(new GetEvidenceItemsPageQuery(PageSize: 100))).Items.Single(i => i.Id == scarf.Item).TagOnly);
        Assert.False((await Send(new GetEvidenceInventoryQuery(count.Id, EvidenceInventoryShow.All)))!.Lines.Items.Single(l => l.TagNumber == scarf.Tag).Item!.TagOnly);
    }

    /// <summary>Who handed an item over prints its receipt though they see the item no more: not once its report is sealed.</summary>
    [Fact]
    public async Task Having_handed_a_sealed_reports_item_over_prints_no_receipt_of_it()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        InDirectory(Reader, RoleNames.Officer);
        AsCustodian();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [coat.Item], UserId: Reader, PurposeCode: "Court", DueOn: new DateOnly(2099, 1, 15)));
        var byCustodian = new PrintEvidenceReceiptCommand([new EvidenceHandOffInput(coat.Item, (await ItemAsync(coat)).PendingHandOffEventId!.Value)]);
        As(Reader, RoleNames.Officer);
        await Send(new ConfirmEvidenceActCommand(coat.Item, byCustodian.HandOffs[0].EventId));
        var toLab = Assert.Single((await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.HandedOver, [coat.Item],
            Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Lab Clerk", null), PurposeCode: "LaboratoryAnalysis", DueOn: new DateOnly(2099, 1, 15)))).Items);
        var byOfficer = new PrintEvidenceReceiptCommand([new EvidenceHandOffInput(coat.Item, toLab.EventId)]);
        await Send(byOfficer);
        AsCustodian();
        await Send(byCustodian);
        await SealAsync(coat.Incident);

        AsCustodian();
        Assert.Equal(LegalHoldCode, await CodeAsync(() => Send(byCustodian)));
        As(Reader, RoleNames.Officer);
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(byOfficer))).Message);
        // A receipt is handed to its receiver: the custodian of records is told why none is made (3.3 B9).
        AsCommander();
        Assert.Equal(SealedMarking.OutwardCode, await CodeAsync(() => Send(byOfficer)));
    }
}

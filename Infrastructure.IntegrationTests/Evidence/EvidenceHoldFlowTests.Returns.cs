using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

/// <summary>
/// The return of evidence to its owner (roadmap 1.11 PR 5b-2, D17 and D18) through the real pipeline: whom it goes back to, by default the owner
/// the reports record; what the agency's records and its state's law ask; what the act keeps and the receipt prints; and who is shown the
/// recipient. The rules one by one are <c>EvidenceReturnRulesTests</c>'.
/// </summary>
public sealed partial class EvidenceHoldFlowTests
{
    private const EvidenceDispositionKind Return = EvidenceDispositionKind.ReturnToOwner;
    private static readonly EvidenceDispositionTerms GiveBack = new("Zebra: the case is over.");
    private static readonly EvidenceAttestation[] StolenCheck = [EvidenceAttestation.StolenCheckMade];

    // ---- Arrangement ----

    /// <summary>The owner the item's report records for it.</summary>
    private async Task OwnedByAsync(Held held, Guid? owner)
    {
        await using var db = CreateDb();
        Assert.Equal(1, await db.PropertyInvolvements.Where(p => p.OwnerId == held.Incident && p.PropertyItemId == held.Property)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.OwnerNameId, owner)));
    }

    /// <summary>The item's report lists it as <paramref name="role"/>, not as seized.</summary>
    private async Task RecordedAsync(Held held, string role)
    {
        AsCommander();
        var roleId = await RoleAsync(PicklistTypes.PropertyInvolvementRole, role);
        await using var db = CreateDb();
        await db.PropertyInvolvements.Where(p => p.OwnerId == held.Incident && p.PropertyItemId == held.Property)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.RoleId, roleId));
    }

    private Task<EvidenceDispositionActed> GiveBackAsync(Guid request, IReadOnlyList<EvidenceAttestation>? attestations, EvidencePartyReceipt? receipt = null,
        EvidenceIdentification? shown = EvidenceIdentification.DriverLicense, int version = 1, params Held[] items)
    {
        AsCustodian();
        return Send(new CarryOutEvidenceDispositionCommand(request, version, items.Select(i => i.Item).ToList(), Receipt: receipt, Attestations: attestations, Identification: shown));
    }

    private async Task<EvidenceCustodyEvent> ReleaseOfAsync(Held held)
    {
        await using var db = CreateDb();
        return await db.EvidenceCustodyEvents.AsNoTracking().SingleAsync(e => e.EvidenceItemId == held.Item && e.Kind == EvidenceCustodyKind.ReleasedToOwner);
    }

    private static string? FieldOf(RecordReport receipt, string label) =>
        receipt.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>().SelectMany(f => f.Fields).SingleOrDefault(f => f.Label == label)?.Value;

    /// <summary>The owner the item's report records, who is a victim with a pseudonym: on another incident of a Texas agency, or on
    /// that report of one elsewhere.</summary>
    private async Task<Guid> PseudonymousVictimAsync(Held held, string last, bool onTheReport = false)
    {
        AsCommander();
        var victim = await CreateNameAsync(last, "Alma", new DateTime(1980, 6, 1));
        var incident = onTheReport ? held.Incident : await CreateIncidentAsync();
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(onTheReport
            ? new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.StateLaw, "Okla. Stat. tit. 21, sec. 142A-3", new DateOnly(2026, 11, 20))
            : new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await OwnedByAsync(held, victim);
        return victim;
    }

    // ---- The whole way ----

    [Fact]
    public async Task An_item_goes_back_to_the_owner_its_report_records_who_shows_identification_and_signs_a_receipt()
    {
        var drop = await RoomAsync();
        var (coat, bag) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        await OwnedByAsync(coat, owner);
        await OwnedByAsync(bag, owner);

        var asked = await AskAsync(Return, GiveBack, coat.Item, bag.Item);
        var read = await ReadAsync(asked.Id);
        Assert.Equal((owner, "Brooks, Hannah", false, false), (read.Terms.RecipientNameId!.Value, read.Terms.RecipientName, read.Terms.RecipientNotShown, read.PartNotShown));
        Assert.All(read.Items, i =>
        {
            Assert.Equal(EvidenceDispositionSignOffs.Default, i.SignOffsNeeded);
            Assert.Equal(StolenCheck, i.AttestationsNeeded);
            Assert.Empty(i.Blockers);
        });
        await BothSignAsync(asked.Id, coat, bag);
        AsApprover();
        await ApproveAsync(asked.Id, coat, bag);

        // The check, the identification, and no more than the name of who took it.
        Assert.Equal([EvidenceDispositionCodes.AttestationRequired], (await RefusedAsync(() => GiveBackAsync(asked.Id, null, items: [coat, bag]))).Values.Distinct());
        Assert.Equal(nameof(CarryOutEvidenceDispositionCommand.Attestations), await FieldAsync(() =>
            GiveBackAsync(asked.Id, [.. StolenCheck, EvidenceAttestation.RecipientMayPossessWeapon], items: [coat, bag])));
        Assert.Equal(nameof(CarryOutEvidenceDispositionCommand.Identification), await FieldAsync(() => GiveBackAsync(asked.Id, StolenCheck, shown: null, items: [coat, bag])));
        foreach (var number in new[] { new EvidencePartyReceipt("Theo Brooks", "TX 00000001"), new EvidencePartyReceipt("Theo Brooks", Reference: "Counter 2") })
            Assert.Equal(nameof(CarryOutEvidenceDispositionCommand.Receipt), await FieldAsync(() => GiveBackAsync(asked.Id, StolenCheck, number, items: [coat, bag])));
        Assert.Equal(EvidenceDispositionStatus.Completed,
            (await GiveBackAsync(asked.Id, StolenCheck, new EvidencePartyReceipt("Theo Brooks"), EvidenceIdentification.Passport, items: [coat, bag])).Status);

        var item = await ItemAsync(coat);
        Assert.Equal((EvidenceStatus.Disposed, nameof(EvidenceCustodyKind.ReleasedToOwner), (Guid?)null), (item.Status, item.DisposedKind, item.LocationId));
        var release = Assert.Single((await Send(new GetEvidenceChainQuery(coat.Item)))!.Events, e => e.Kind == EvidenceCustodyKind.ReleasedToOwner);
        Assert.Equal(("Brooks, Hannah", "Theo Brooks", EvidenceIdentification.Passport, false),
            (release.RecipientName, release.ReceivedByName, release.IdentificationSeen!.Value, release.RecipientNotShown));
        Assert.Equal(StolenCheck, release.Attestations);

        // One receipt for the two items, that names who took them and for whom.
        var receipt = await Send(new PrintEvidenceReceiptCommand([new(coat.Item, release.Id), new(bag.Item, (await ReleaseOfAsync(bag)).Id)]));
        Assert.Equal("Evidence return receipt", receipt.Title);
        Assert.Equal(("2", "Brooks, Hannah", "Theo Brooks", "Passport", (string?)null),
            (FieldOf(receipt, "Items"), FieldOf(receipt, "Returned to"), FieldOf(receipt, "Taken by"), FieldOf(receipt, "Identification shown"), FieldOf(receipt, "Court order")));

        // The trail names the items and what was done, and the person and what anyone typed only among the values, which take opening the record.
        await using var db = CreateDb();
        var trail = (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.RecordType != "Name").ToListAsync())
            .Where(r => r.Category == AuditCategories.Change && r.RecordType is AuditSubjects.EvidenceDisposition or AuditSubjects.EvidenceItem).ToList();
        Assert.NotEmpty(trail);
        foreach (var word in new[] { "Brooks", "Hannah", "Theo", "Zebra", "Passport", owner.ToString() })
            Assert.All(trail, r => Assert.DoesNotContain(word, r.Message + AuditLogValues.WithoutValues(r.Payload), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Nobody named, and no one owner to go by: the custodian names whom it goes back to.</summary>
    [Fact]
    public async Task Whom_it_goes_back_to_is_named_where_the_reports_record_no_one_owner_and_an_organization_has_someone_take_it()
    {
        var drop = await RoomAsync();
        var (coat, bag) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        var (owner, other) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Lone Star Freight", null, nameType: NameTypes.Business));
        const string field = "Terms.RecipientNameId";
        Assert.Equal(field, await FieldAsync(() => AskAsync(Return, GiveBack, coat.Item)));
        await OwnedByAsync(coat, owner);
        Assert.Equal(field, await FieldAsync(() => AskAsync(Return, GiveBack, coat.Item, bag.Item)));
        await OwnedByAsync(bag, other);
        Assert.Equal(field, await FieldAsync(() => AskAsync(Return, GiveBack, coat.Item, bag.Item)));
        // Nor does somebody who may not read the name index find anyone in it.
        ActAs(Custodian, AgencyA);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.NameRead]).ToHashSet());
        Assert.Equal(field, await FieldAsync(() => Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = owner }, [coat.Item]))));
        // Someone who is not there reads as someone who may not be seen; and only a return names anyone.
        Assert.Equal(field, await FieldAsync(() => AskAsync(Return, GiveBack with { RecipientNameId = Guid.NewGuid() }, coat.Item)));
        Assert.Equal(field, await FieldAsync(() => AskAsync(Destroy, Incinerate with { RecipientNameId = owner }, coat.Item)));

        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = other }, coat.Item, bag.Item);
        // A change that names nobody is no change to the owner on the report: it says who.
        Assert.Equal(field, await FieldAsync(() => Send(new ChangeDispositionRequestCommand(asked.Id, 1, GiveBack))));
        await BothSignAsync(asked.Id, coat, bag);
        AsApprover();
        await ApproveAsync(asked.Id, coat, bag);
        Assert.Equal("Receipt.PersonName", await FieldAsync(() => GiveBackAsync(asked.Id, StolenCheck, items: [coat, bag])));
        await GiveBackAsync(asked.Id, StolenCheck, new EvidencePartyReceipt("Rosa Vidal"), EvidenceIdentification.OtherPhotoIdentification, items: [coat, bag]);
        var release = await ReleaseOfAsync(coat);
        Assert.Equal(("Lone Star Freight", "Rosa Vidal", EvidenceIdentification.OtherPhotoIdentification), (release.RecipientName, release.ReceivedByName, release.IdentificationSeen!.Value));
        await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item));
    }

    /// <summary>A custodian sees the item of a restricted report and not the report: its owner is not told by asking for a return with nobody named.</summary>
    [Fact]
    public async Task The_owner_of_a_report_the_custodian_may_not_see_is_not_named_for_them()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        await OwnedByAsync(coat, owner);
        await RestrictAsync(coat.Incident);
        Assert.Equal("Terms.RecipientNameId", await FieldAsync(() => AskAsync(Return, GiveBack, coat.Item)));
        // Who knows whom it belongs to says so.
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item);
        Assert.Equal(owner, (await ReadAsync(asked.Id)).Terms.RecipientNameId);
    }

    /// <summary>
    /// The owner's ruling of 22 December 2026: evidence staff see whom an item of a report they cannot open went back to, though the name index does not
    /// show them somebody who is on closed reports alone (3.3, D18). His ruling of 23 December takes a sealed report out of it.
    /// </summary>
    [Fact]
    public async Task Evidence_staff_see_whom_an_item_of_an_internal_report_went_back_to_and_not_of_a_sealed_one()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        await OwnedByAsync(coat, owner);
        await GiveBackAsync(await ApprovedAsync(Return, GiveBack with { RecipientNameId = owner }, coat), StolenCheck, new EvidencePartyReceipt("Theo Brooks"), items: [coat]);
        await RestrictAsync(coat.Incident);

        async Task<(string?, string?, bool)> WentToAsync()
        {
            var release = Assert.Single((await Send(new GetEvidenceChainQuery(coat.Item)))!.Events, e => e.Kind == EvidenceCustodyKind.ReleasedToOwner);
            return (release.RecipientName, release.ReceivedByName, release.RecipientNotShown);
        }
        async Task<bool> IndexedAsync() => (await Send(new SearchNamesQuery(NameContains: "Brooks"))).Any(n => n.Id == owner);

        AsCustodian();
        Assert.False(await IndexedAsync());
        Assert.Equal(("Brooks, Hannah", "Theo Brooks", false), await WentToAsync());

        // Nor does it matter that the name is closed by a mark of its own, once a sensitive field contact was disposed of (1.17, D20).
        await SaveAsync(db => db.Set<RestrictedRecord>().Add(RestrictedRecord.NameStillClosed(owner, JurisdictionId, AgencyA, RecordRestrictions.Sensitive, Now)));
        await SaveAsync(db => db.Set<JuvenileOnlyNameRecord>().Add(
            new JuvenileOnlyNameRecord(owner, owner, CourtOrders.NameRecord, JurisdictionId, AgencyA, recordDeleted: true, Now)));
        AsCustodian();
        Assert.False(await IndexedAsync());
        Assert.Equal(("Brooks, Hannah", "Theo Brooks", false), await WentToAsync());

        foreach (var mark in new[] { RecordRestrictions.Sealed, RecordRestrictions.Internal | RecordRestrictions.Sealed })
        {
            await using (var db = CreateDb())
            {
                (await db.Set<RestrictedRecord>().SingleAsync(r => r.RecordId == coat.Incident)).Set(mark, Now);
                await db.SaveChangesAsync();
            }
            // Of a sealed one, not its chain at all.
            AsCustodian();
            Assert.False(await IndexedAsync());
            Assert.Null(await Send(new GetEvidenceChainQuery(coat.Item)));
            Assert.True((await Send(new GetEvidenceItemQuery(coat.Item)))!.TagOnly);
        }
        AsCommander();
        Assert.Equal(("Brooks, Hannah", "Theo Brooks", false), await WentToAsync());
    }

    /// <summary>Leaves somebody only a juvenile on another agency's report, whom the name index hides.</summary>
    private async Task OnlyAJuvenileElsewhereAsync(Guid nameId)
    {
        var report = Guid.NewGuid();
        await SaveAsync(db => db.Set<RestrictedRecord>().Add(
            new RestrictedRecord(report, JurisdictionId, AgencyB, RestrictableRecordTypes.Incident, RecordRestrictions.Juvenile, Now)));
        // In a save of its own: the one that marks a record works its names out, and this report is not there to read them from.
        await SaveAsync(db => db.Set<JuvenileOnlyNameRecord>().Add(
            new JuvenileOnlyNameRecord(nameId, report, RestrictableRecordTypes.Incident, JurisdictionId, AgencyB, recordDeleted: false, Now)));
    }

    [Fact]
    public async Task Another_person_named_is_signed_off_and_approved_again_and_whoever_took_nothing_back_is_not_asked_for_identification()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var (owner, sister) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Brooks", "Theodora"));
        await OwnedByAsync(coat, owner);
        var asked = await ApprovedAsync(Return, GiveBack, coat);

        AsCustodian();
        Assert.Equal(2, (await Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with { RecipientNameId = sister }))).TermsVersion);
        var read = await ReadAsync(asked);
        Assert.Equal((EvidenceDispositionStatus.Requested, "Brooks, Theodora", "Brooks, Hannah"), (read.Status, read.Terms.RecipientName, Assert.Single(read.EarlierTerms).RecipientName));
        Assert.Equal(EvidenceDispositionSignOffs.Default, read.Items.Single().SignOffsNeeded);
        Assert.Equal([EvidenceDispositionCodes.SignOffRequired], (await RefusedAsync(() => GiveBackAsync(asked, StolenCheck, version: 2, items: [coat]))).Values.Distinct());

        // Identification is of a return only.
        var knife = await ShelvedItemAsync(drop);
        var destroy = await ApprovedAsync(knife);
        InDirectory(Reader, RoleNames.Officer);
        AsCustodian();
        Assert.Equal(nameof(CarryOutEvidenceDispositionCommand.Identification), await FieldAsync(() => Send(new CarryOutEvidenceDispositionCommand(destroy, 1, [knife.Item],
            WitnessUserId: Reader, Identification: EvidenceIdentification.Passport))));
    }

    // ---- What goes back to nobody, or not yet ----

    [Fact]
    public async Task In_any_state_contraband_goes_back_to_nobody_and_drugs_and_weapons_on_what_is_said_of_whoever_has_them()
    {
        var drop = await RoomAsync();
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var back = GiveBack with { RecipientNameId = owner };
        var (contraband, pills, gun) = (await ShelvedAsync(drop, EvidenceRetentionClasses.Contraband), await ShelvedAsync(drop, EvidenceRetentionClasses.Drugs),
            await ShelvedAsync(drop, EvidenceRetentionClasses.Firearm));
        var never = await RefusalAsync(() => AskAsync(Return, back, contraband.Item));
        Assert.Contains("ontraband", never.Message, StringComparison.Ordinal);
        // No order changes that.
        Assert.Equal(never.Code, (await RefusalAsync(() => AskAsync(Return, back with { OrderCourt = "County Court", OrderNumber = "CC-1" }, contraband.Item))).Code);

        // The prosecutor's document says who may have the drugs: a ground an agency elsewhere takes for nothing else.
        var coat = await ShelvedItemAsync(drop);
        var plain = await AskAsync(Return, back, coat.Item);
        Assert.Equal($"{nameof(RecordProsecutorSignOffCommand.Prosecutor)}.{nameof(EvidenceProsecutorSignOff.AttestsGround)}",
            await FieldAsync(() => ProsecutorSignsAsync(plain.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, coat)));
        var asked = await AskAsync(Return, back, pills.Item);
        Assert.Equal(EvidenceDispositionRules.MayPossessDrugs, (await ReadAsync(asked.Id)).Items.Single().ProsecutorMustAttest);
        await BothSignAsync(asked.Id, pills);
        AsApprover();
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, (await RefusalAsync(() => ApproveAsync(asked.Id, pills))).Code);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, pills);
        AsApprover();
        await ApproveAsync(asked.Id, pills);
        await GiveBackAsync(asked.Id, StolenCheck, items: [pills]);

        var armed = await ApprovedAsync(Return, back, gun);
        Assert.Equal(EvidenceDispositionCodes.AttestationRequired, (await RefusalAsync(() => GiveBackAsync(armed, StolenCheck, items: [gun]))).Code);
        await GiveBackAsync(armed, [EvidenceAttestation.StolenCheckMade, EvidenceAttestation.RecipientMayPossessWeapon], items: [gun]);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(gun)).Status);
    }

    /// <summary>Texas: biological evidence on an order that directs it alone, weapons and stolen property by their own articles (D18; rulings of 22 December 2026).</summary>
    [Fact]
    public async Task In_Texas_an_order_that_directs_it_gives_biological_evidence_back_and_a_court_decides_what_is_contested()
    {
        var drop = await TexasRoomAsync();
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var back = GiveBack with { RecipientNameId = owner };
        var (swab, gun, stolen, coat) = (await ShelvedAsync(drop, EvidenceRetentionClasses.Biological),
            await ShelvedAsync(drop, EvidenceRetentionClasses.Firearm, basis: EvidenceSeizureBasis.WeaponOffense),
            await ShelvedAsync(drop, EvidenceRetentionClasses.General), await ShelvedAsync(drop, EvidenceRetentionClasses.General));

        // An order somebody typed is not enough, nor one of the register that does not say so.
        var typed = back with { OrderCourt = "296th District Court", OrderNumber = "296-114" };
        foreach (var terms in new[] { back, typed })
            Assert.Equal((EvidenceDispositionCodes.State, true), await StateAsync(() => AskAsync(Return, terms, swab.Item), "court order register"));
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, swab.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var byRegister = back with { CourtOrderId = order };
        await Assert.ThrowsAsync<EvidenceBatchRefusedException>(() => Send(new RequestEvidenceDispositionCommand(Return, byRegister, [swab.Item])));
        await Send(new RequestEvidenceDispositionCommand(Return, byRegister with { OrderDirectsDisposition = true }, [swab.Item]));

        // A weapon of an offense goes back on a court's order (art. 18.19), and one is enough.
        Assert.Equal((EvidenceDispositionCodes.State, true), await StateAsync(() => AskAsync(Return, back, gun.Item), "art. 18.19"));
        await AskAsync(Return, typed with { OrderCondition = "Kept for the trial." }, gun.Item);

        // Stolen property: whether anyone contests whose it is (art. 47.01), and whether it came from a pawnshop.
        // What the agency only recovered was stolen too, from a victim whose report another agency has.
        foreach (var role in new[] { NibrsCodes.LossRecovered, NibrsCodes.LossStolen })
        {
            await RecordedAsync(stolen, role);
            Assert.Equal((EvidenceDispositionCodes.State, true), await StateAsync(() => AskAsync(Return, back, stolen.Item), "Reclassify the item"));
        }
        await AlterItemAsync(stolen.Item, s => s.SetProperty(i => i.IsFromPawnshop, false));
        Assert.Equal((EvidenceDispositionCodes.State, true), await StateAsync(() => AskAsync(Return, back, stolen.Item), "Say whether anyone contests"));
        Assert.Equal((EvidenceDispositionCodes.State, true),
            await StateAsync(() => AskAsync(Return, back with { State = new EvidenceStateTerms(OwnershipContested: true) }, stolen.Item), "art. 47.01"));
        var asked = await AskAsync(Return, back with { State = new EvidenceStateTerms(OwnershipContested: false) }, stolen.Item);
        Assert.Equal(false, (await ReadAsync(asked.Id)).Terms.State!.OwnershipContested);

        await AskAsync(Return, back, coat.Item);

        static async Task<(string, bool)> StateAsync(Func<Task> act, string says)
        {
            var (code, message) = await RefusalAsync(act);
            return (code, message.Contains(says, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_conditional_return_prints_the_court_the_order_and_its_condition()
    {
        var drop = await TexasRoomAsync();
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var coat = await ShelvedItemAsync(drop);
        var asked = await ApprovedAsync(Return, GiveBack with
        {
            RecipientNameId = owner, OrderCourt = "296th District Court", OrderNumber = "296-114", OrderCondition = "Kept available for the trial.",
        }, coat);
        await GiveBackAsync(asked, StolenCheck, items: [coat]);
        var receipt = await Send(new PrintEvidenceReceiptCommand([new(coat.Item, (await ReleaseOfAsync(coat)).Id)]));
        Assert.Equal(("296th District Court, 296-114", "Kept available for the trial.", "Driver license"),
            (FieldOf(receipt, "Court order"), FieldOf(receipt, "Condition of the order"), FieldOf(receipt, "Identification shown")));
    }

    /// <summary>The ground of the owner's ruling of 22 December 2026: what the law does not have kept, on the prosecutor's word.</summary>
    [Fact]
    public async Task In_Texas_biological_evidence_the_law_does_not_keep_is_destroyed_once_the_prosecutor_says_so()
    {
        var drop = await TexasRoomAsync();
        var (swab, kit) = (await ShelvedAsync(drop, EvidenceRetentionClasses.Biological), await ShelvedAsync(drop, EvidenceRetentionClasses.SexualAssaultKit));
        var notKept = Incinerate with { State = new EvidenceStateTerms(EvidenceReleaseGround.NotKept) };
        // Never a kit, which waits its own years.
        Assert.Equal(EvidenceDispositionCodes.NotEligible, (await RefusalAsync(() => AskAsync(Destroy, notKept, kit.Item))).Code);
        var asked = await AskAsync(Destroy, notKept, swab.Item);
        var item = Assert.Single((await ReadAsync(asked.Id)).Items);
        Assert.Contains("the law does not have the item kept", item.ProsecutorMustAttest, StringComparison.Ordinal);
        Assert.Empty(item.AttestationsNeeded);
        await BothSignAsync(asked.Id, swab);
        AsApprover();
        Assert.Equal(EvidenceDispositionCodes.SignOffRequired, (await RefusalAsync(() => ApproveAsync(asked.Id, swab))).Code);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, swab);
        AsApprover();
        await ApproveAsync(asked.Id, swab);
        await DestroyAttestingAsync(asked.Id, null, swab);
        await ConfirmsAsync(swab);
        Assert.Equal(EvidenceStatus.Disposed, (await ItemAsync(swab)).Status);
    }

    // ---- Who is shown whom ----

    /// <summary>A victim the screens show by a pseudonym (1.27): not found by who sees only that, and never named to them after.</summary>
    [Fact]
    public async Task A_victim_with_a_pseudonym_is_named_only_to_who_may_see_their_name_and_never_on_the_receipt()
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var coat = await ShelvedItemAsync(drop);
        var victim = await PseudonymousVictimAsync(coat, "Pseudovictim");

        // The technician sees no names of such victims by default: not the owner on the report, and not found by their id.
        Assert.Equal("Terms.RecipientNameId", await FieldAsync(() => AskAsync(Return, GiveBack, coat.Item)));
        Assert.Equal("Terms.RecipientNameId", await FieldAsync(() => AskAsync(Return, GiveBack with { RecipientNameId = victim }, coat.Item)));

        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var telling = GiveBack with { Reason = "Alma Pseudovictim asked for it.", OrderCourt = "296th District Court", OrderNumber = "296-114", OrderCondition = "Kept for the trial by Alma Pseudovictim." };
        var asked = await Send(new RequestEvidenceDispositionCommand(Return, telling, [coat.Item]));
        Assert.Equal(("Pseudovictim, Alma", telling.Reason, false), ((await ReadAsync(asked.Id)).Terms.RecipientName, (await ReadAsync(asked.Id)).Terms.Reason, (await ReadAsync(asked.Id)).WordsWithheld));
        // The trail says whose protected name the request showed them, and the chain below.
        var shown = AuditSubject.ById(AuditSubjects.VictimPseudonym, await PseudonymAsync(victim));
        Assert.Contains(shown, LastRowNames(nameof(GetEvidenceDispositionQuery)));

        AsCustodian(Custodian2);
        var read = await ReadAsync(asked.Id);
        Assert.Equal(((Guid?)null, (string?)null, true, true), (read.Terms.RecipientNameId, read.Terms.RecipientName, read.Terms.RecipientNotShown, read.PartNotShown));
        // Nor anything typed on it, which may say who it is.
        Assert.True(read.WordsWithheld);
        Assert.DoesNotContain("Pseudovictim", System.Text.Json.JsonSerializer.Serialize(read), StringComparison.OrdinalIgnoreCase);
        // Whoever finds the person in the name index is not told there either that it is they.
        AsCommander(Permissions.RecordsPseudonym);
        var links = await Send(new GetNameLinksQuery(victim));
        Assert.DoesNotContain(links, l => l.RecordType == NameLinkRecordTypes.EvidenceRecipient || l.RecordId == asked.Id);
        var other = await CreateNameAsync("Okafor", "Chidi");
        var (victimNumber, otherNumber) = (await NameNumberAsync(victim), await NameNumberAsync(other));
        Assert.Equal("name.merge.pseudonym", await CodeAsync(() => Send(new GetNameMergePreviewQuery(victimNumber, otherNumber))));
        AsCustodian(Custodian2);
        // They change nothing of it, and may still take it back.
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new ChangeDispositionRequestCommand(asked.Id, 1, GiveBack with { RecipientNameId = victim }))));

        await BothSignAsync(asked.Id, coat);
        AsApprover();
        await ApproveAsync(asked.Id, coat);
        AsCustodian();
        var command = new CarryOutEvidenceDispositionCommand(asked.Id, 1, [coat.Item], Receipt: new EvidencePartyReceipt("Theo Pseudovictim"), Attestations: StolenCheck,
            Identification: EvidenceIdentification.DriverLicense);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(command)));
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        await Send(command);

        AsCustodian(Custodian2);
        var release = Assert.Single((await Send(new GetEvidenceChainQuery(coat.Item)))!.Events, e => e.Kind == EvidenceCustodyKind.ReleasedToOwner);
        Assert.Equal(((string?)null, (string?)null, true, true), (release.RecipientName, release.ReceivedByName, release.RecipientNotShown, release.WordsWithheld));
        Assert.DoesNotContain(shown, LastRowNames(nameof(GetEvidenceChainQuery)));
        // Someone who reads no names at all prints no receipt, unless it is by the pseudonym.
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.NameRead]).ToHashSet());
        await Send(new PrintEvidenceReceiptCommand([new(coat.Item, release.Id)]));
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        Assert.Equal("Pseudovictim, Alma", (await Send(new GetEvidenceChainQuery(coat.Item)))!.Events.Single(e => e.Id == release.Id).RecipientName);
        Assert.Contains(shown, LastRowNames(nameof(GetEvidenceChainQuery)));
        // Whoever prints it: a copy leaves by the pseudonym, and names nobody who could give them away.
        foreach (var more in new[] { Array.Empty<string>(), [Permissions.RecordsPseudonym] })
        {
            As(Custodian, RoleNames.EvidenceTechnician, more);
            var receipt = await Send(new PrintEvidenceReceiptCommand([new(coat.Item, release.Id)]));
            var printed = System.Text.Json.JsonSerializer.Serialize(receipt.Sections.SelectMany(s => s.Blocks).Select(b => (object)b));
            Assert.Contains("A.B.", printed, StringComparison.Ordinal);
            Assert.StartsWith("Kept for the trial by ", FieldOf(receipt, "Condition of the order"), StringComparison.Ordinal);
            Assert.DoesNotContain("Pseudovictim", printed, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task<Guid> PseudonymAsync(Guid victim)
    {
        await using var db = CreateDb();
        var involvements = db.NameInvolvements.IgnoreQueryFilters().Where(i => i.NameId == victim).Select(i => i.Id);
        return await db.VictimPseudonyms.IgnoreQueryFilters().Where(p => involvements.Contains(p.InvolvementId)).Select(p => p.Id).SingleAsync();
    }

    /// <summary>A victim with a pseudonym it was to go back to, before the request was changed: what was typed may still name them.</summary>
    [Fact]
    public async Task What_was_typed_may_name_a_recipient_before_so_it_is_withheld_with_them_and_printed_by_the_pseudonym()
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var coat = await ShelvedItemAsync(drop);
        var victim = await PseudonymousVictimAsync(coat, "Pseudovictim");
        AsCommander();
        var mother = await CreateNameAsync("Vance", "Ruth");

        void AsWhoMaySee() => As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        AsWhoMaySee();
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = victim }, [coat.Item]))).Id;
        await Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with
        {
            RecipientNameId = mother, Reason = "Alma Pseudovictim asked her to.", OrderCourt = "Court of Alma Pseudovictim", OrderNumber = "114", OrderCondition = "Kept by Alma Pseudovictim.",
        }));
        await ProsecutorSignsAsync(asked, 2, coat);

        // Whom it goes back to now is shown; the words are not, nor whom it was to go back to, and who may not read it all changes nothing.
        AsCustodian(Custodian2);
        var read = await ReadAsync(asked);
        Assert.Equal((mother, "Vance, Ruth", false, true, true),
            (read.Terms.RecipientNameId!.Value, read.Terms.RecipientName, read.Terms.RecipientNotShown, read.WordsWithheld, read.PartNotShown));
        Assert.Equal(((string?)null, true), (read.EarlierTerms.Single().RecipientName, read.EarlierTerms.Single().RecipientNotShown));
        Assert.DoesNotContain("Pseudovictim", System.Text.Json.JsonSerializer.Serialize(read), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new ChangeDispositionRequestCommand(asked, 2, GiveBack with { RecipientNameId = mother }))));

        AsCommander();
        await Send(new SignOffAsCaseOfficerCommand(asked, 2, [coat.Item]));
        AsApprover();
        await Send(new DecideEvidenceDispositionCommand(asked, 2, true, [coat.Item]));
        AsWhoMaySee();
        await Send(new CarryOutEvidenceDispositionCommand(asked, 2, [coat.Item], Receipt: new EvidencePartyReceipt("Alma Pseudovictim"), Reason: "Alma Pseudovictim came with her.",
            Attestations: StolenCheck, Identification: EvidenceIdentification.Passport));

        async Task<EvidenceCustodyEventDto> ReleaseAsync() =>
            Assert.Single((await Send(new GetEvidenceChainQuery(coat.Item)))!.Events, e => e.Kind == EvidenceCustodyKind.ReleasedToOwner);
        var release = await ReleaseAsync();
        Assert.Equal(("Vance, Ruth", "Alma Pseudovictim", "Alma Pseudovictim came with her.", false), (release.RecipientName, release.ReceivedByName, release.Reason, release.WordsWithheld));
        AsCustodian(Custodian2);
        release = await ReleaseAsync();
        Assert.Equal(("Vance, Ruth", (string?)null, (string?)null, false, true), (release.RecipientName, release.ReceivedByName, release.Reason, release.RecipientNotShown, release.WordsWithheld));

        foreach (var more in new[] { Array.Empty<string>(), [Permissions.RecordsPseudonym] })
        {
            As(Custodian, RoleNames.EvidenceTechnician, more);
            var receipt = await Send(new PrintEvidenceReceiptCommand([new(coat.Item, release.Id)]));
            Assert.Equal("Vance, Ruth", FieldOf(receipt, "Returned to"));
            foreach (var label in new[] { "Taken by", "Court order", "Condition of the order" })
            {
                Assert.Contains("A.B.", FieldOf(receipt, label), StringComparison.Ordinal);
                Assert.DoesNotContain("Pseudovictim", FieldOf(receipt, label), StringComparison.OrdinalIgnoreCase);
            }
            Assert.Contains(receipt.Sections.SelectMany(b => b.Blocks).OfType<ReportNote>(), n => n.Text.StartsWith(ConfigurationKeys.PseudonymPrintLine, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A record merged into another says nothing of its own: whoever is hidden now is the person the words may name, by a pseudonym or as someone
    /// who is only a juvenile on another agency's report.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_was_typed_stays_withheld_where_the_record_of_a_recipient_before_was_merged_into_one_out_of_sight(bool byPseudonym)
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var (survivor, mother) = (await CreateNameAsync("Brooks", "Alma"), await CreateNameAsync("Vance", "Ruth"));
        var earlier = byPseudonym ? await PseudonymousVictimAsync(coat, "Brooks") : await CreateNameAsync("Brooks", "Almah");
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = earlier }, [coat.Item]))).Id;
        await Send(new ChangeDispositionRequestCommand(asked, 1, GiveBack with { RecipientNameId = mother, Reason = "Alma Brooks asked her to." }));
        AsCommander();
        await Send(new MergeNamesCommand(survivor, earlier, [], SamePerson));
        if (!byPseudonym)
            await OnlyAJuvenileElsewhereAsync(survivor);

        AsCustodian(Custodian2);
        var read = await ReadAsync(asked);
        Assert.Equal(("Vance, Ruth", true, true), (read.Terms.RecipientName, read.WordsWithheld, read.PartNotShown));
        Assert.DoesNotContain("Brooks", System.Text.Json.JsonSerializer.Serialize(read), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(new ChangeDispositionRequestCommand(asked, 2, GiveBack with { RecipientNameId = mother }))));
    }

    /// <summary>Each thing somebody typed along the way may name whom the items were to go back to: why they were relinked, denied and cancelled.</summary>
    [Fact]
    public async Task Why_a_return_was_relinked_denied_or_cancelled_is_told_only_to_who_may_see_everyone_it_named()
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var (coat, bag) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var victim = await PseudonymousVictimAsync(coat, "Pseudovictim");
        AsCommander();
        var mother = await CreateNameAsync("Vance", "Ruth");
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = (await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = victim }, [coat.Item, bag.Item]))).Id;
        AsCommander();
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.EvidenceRecipient, asked, victim, mother, "Relinked: Alma Pseudovictim is the daughter."));
        As(Approver, RoleNames.Supervisor, Permissions.RecordsPseudonym);
        await Send(new DecideEvidenceDispositionCommand(asked, 2, false, [coat.Item], "Denied: Alma Pseudovictim wants it herself."));
        AsCommander();
        await Send(new CancelEvidenceDispositionCommand(asked, "Cancelled: Alma Pseudovictim comes for both."));

        async Task<(string?, string?, string?, bool)> TypedAsync()
        {
            var read = await ReadAsync(asked);
            return (read.Terms.RelinkReason, read.Items.Single(i => i.ItemId == coat.Item).Decisions.Single().Note, read.CancelReason, read.WordsWithheld);
        }
        AsCommander();
        Assert.Equal(("Relinked: Alma Pseudovictim is the daughter.", "Denied: Alma Pseudovictim wants it herself.", "Cancelled: Alma Pseudovictim comes for both.", false), await TypedAsync());
        AsCustodian(Custodian2);
        Assert.Equal((null, null, null, true), await TypedAsync());
        Assert.DoesNotContain("Pseudovictim", System.Text.Json.JsonSerializer.Serialize(await ReadAsync(asked)), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A request that did not follow a merge, committed as it was made, still names who the record stands for now.</summary>
    [Fact]
    public async Task The_chain_hides_a_recipient_whose_record_was_merged_into_one_out_of_sight()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (survivor, retired) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Brooks", "Hanna"));
        var coat = await ShelvedItemAsync(drop);
        var closed = await ApprovedAsync(Return, GiveBack with { RecipientNameId = retired }, coat);
        await GiveBackAsync(closed, StolenCheck, new EvidencePartyReceipt("Theo Brooks"), items: [coat]);
        AsCommander();
        await Send(new MergeNamesCommand(survivor, retired, [], SamePerson));
        await OnlyAJuvenileElsewhereAsync(survivor);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.EvidenceDispositionRequests.Where(r => r.Id == closed).ExecuteUpdateAsync(s => s.SetProperty(r => r.RecipientNameId, retired)));

        AsCustodian();
        var release = Assert.Single((await Send(new GetEvidenceChainQuery(coat.Item)))!.Events, e => e.Kind == EvidenceCustodyKind.ReleasedToOwner);
        Assert.Equal(((string?)null, (string?)null, true, true), (release.RecipientName, release.ReceivedByName, release.RecipientNotShown, release.WordsWithheld));
    }

    /// <summary>The page is marked by the age the recipient had the day they were given the item (1.7), and an unknown age marks nothing.</summary>
    [Fact]
    public async Task A_receipt_marks_a_juvenile_the_items_went_back_to()
    {
        var drop = await RoomAsync();
        AsCommander();
        var today = Today().ToDateTime(TimeOnly.MinValue);
        foreach (var (born, juvenile) in new (DateTime?, bool)[] { (today.AddYears(-12), true), (today.AddYears(-40), false), (null, false) })
        {
            AsCommander();
            var owner = await CreateNameAsync("Brooks", "Hannah", born);
            var coat = await ShelvedItemAsync(drop);
            await GiveBackAsync(await ApprovedAsync(Return, GiveBack with { RecipientNameId = owner }, coat), StolenCheck, items: [coat]);
            var receipt = await Send(new PrintEvidenceReceiptCommand([new(coat.Item, (await ReleaseOfAsync(coat)).Id)]));
            Assert.Equal((juvenile, juvenile ? "Brooks, Hannah (JUVENILE)" : "Brooks, Hannah"),
                (receipt.Header.Marking.EndsWith("Contains juvenile information.", StringComparison.Ordinal), FieldOf(receipt, "Returned to")));
        }
    }

    /// <summary>Whoever may not see whom an item went back to prints no receipt of it, where they have no pseudonym to print it by.</summary>
    [Fact]
    public async Task A_receipt_is_printed_only_by_who_may_see_whom_it_names()
    {
        var drop = await RoomAsync();
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var coat = await ShelvedItemAsync(drop);
        await GiveBackAsync(await ApprovedAsync(Return, GiveBack with { RecipientNameId = owner }, coat), StolenCheck, items: [coat]);
        var print = new PrintEvidenceReceiptCommand([new(coat.Item, (await ReleaseOfAsync(coat)).Id)]);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.NameRead]).ToHashSet());
        Assert.Equal("evidence.disposition.unseen", await CodeAsync(() => Send(print)));
        // Whoever gave it back signs its receipt, though they work with evidence no more; nobody else does without that.
        var reader = RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.EvidenceCustody]).ToHashSet();
        ActWith(reader);
        Assert.Equal("Brooks, Hannah", FieldOf(await Send(print), "Returned to"));
        ActAs(Custodian2, AgencyA);
        ActWith(reader);
        Assert.NotNull(await Record.ExceptionAsync(() => Send(print)));
        AsCustodian();
        Assert.DoesNotContain((await Send(print)).Sections.SelectMany(b => b.Blocks).OfType<ReportNote>(), n => n.Text.StartsWith(ConfigurationKeys.PseudonymPrintLine, StringComparison.Ordinal));
    }

    /// <summary>
    /// Why an earlier request was denied may name whom it was to go back to. Whom its first terms named counts too, once it went back to somebody else, and
    /// a court order that removed that other person's name record has emptied the request's own pointer (roadmap 1.20 PR 4d-2).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_denial_of_an_earlier_return_says_why_only_to_who_may_see_whom_it_was_to_go_back_to(bool toSomebodyRemovedSince)
    {
        var drop = await RoomAsync();
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var coat = await ShelvedItemAsync(drop);
        var victim = await PseudonymousVictimAsync(coat, "Pseudovictim");
        AsCommander();
        var mother = await CreateNameAsync("Vance", "Ruth");
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var denied = await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { RecipientNameId = victim }, [coat.Item]));
        if (toSomebodyRemovedSince)
        {
            AsCommander();
            var father = await CreateNameAsync("Vance", "Orson");
            As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
            await Send(new ChangeDispositionRequestCommand(denied.Id, 1, GiveBack with { RecipientNameId = father }));
            AsApprover();
            await Send(new DecideEvidenceDispositionCommand(denied.Id, 2, Approve: false, [coat.Item], "Xylophone: not yet."));
            await using var db = CreateDb();
            await db.EvidenceDispositionRequests.Where(r => r.Id == denied.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.RecipientNameId, (Guid?)null));
            await db.Set<EvidenceDispositionTermsVersion>().Where(t => t.RecipientNameId == father).ExecuteUpdateAsync(s => s.SetProperty(t => t.RecipientNameId, (Guid?)null));
        }
        else
        {
            AsApprover();
            await DenyAsync(denied.Id, coat);
        }
        AsCustodian();
        Assert.True((await ReadAsync(denied.Id)).WordsWithheld);
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = mother }, coat.Item);

        var item = Assert.Single((await ReadAsync(asked.Id)).Items);
        Assert.Equal((denied.Id, (string?)null), (Assert.Single(item.EarlierDenials).RequestId, item.EarlierDenials[0].Note));
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        Assert.Equal("Xylophone: not yet.", (await ReadAsync(asked.Id)).Items.Single().EarlierDenials.Single().Note);
    }

    /// <summary>The screens of an agency elsewhere may show true names (1.27); what is printed beside the report's number may not.</summary>
    [Fact]
    public async Task A_receipt_names_a_victim_of_the_items_report_by_the_pseudonym_whatever_the_screens_show()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        await PseudonymousVictimAsync(coat, "Pseudovictim", onTheReport: true);
        var asked = await ApprovedAsync(Return, GiveBack with { OrderCourt = "Court of Alma Pseudovictim", OrderNumber = "114", OrderCondition = "Kept by Alma Pseudovictim." }, coat);
        Assert.Equal(("Pseudovictim, Alma", false), ((await ReadAsync(asked)).Terms.RecipientName, (await ReadAsync(asked)).WordsWithheld));
        await GiveBackAsync(asked, StolenCheck, new EvidencePartyReceipt("Theo Pseudovictim"), items: [coat]);

        var receipt = await Send(new PrintEvidenceReceiptCommand([new(coat.Item, (await ReleaseOfAsync(coat)).Id)]));
        var printed = System.Text.Json.JsonSerializer.Serialize(receipt.Sections.SelectMany(s => s.Blocks).Select(b => (object)b));
        Assert.Contains("A.B.", FieldOf(receipt, "Returned to"), StringComparison.Ordinal);
        Assert.Contains(receipt.Sections.SelectMany(b => b.Blocks).OfType<ReportNote>(), n => n.Text.StartsWith(ConfigurationKeys.PseudonymPrintLine, StringComparison.Ordinal));
        Assert.Null(FieldOf(receipt, "Taken by"));
        Assert.DoesNotContain("Pseudovictim", printed, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_recipient_deleted_from_the_index_stops_the_return_until_someone_is_named()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (owner, sister) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Brooks", "Theodora"));
        var (coat, bag) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await OwnedByAsync(coat, null);
        var approved = await ApprovedAsync(Return, GiveBack with { RecipientNameId = owner }, bag);
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = owner }, coat.Item);
        await BothSignAsync(asked.Id, coat);
        AsCustodian();
        Assert.Equal((true, 0), ((await ReadAsync(approved)).Items.Single().CallerMayCarryOut, (await ReadAsync(approved)).Items.Single().Blockers.Count));
        AsCommander();
        await SaveAsync(db => db.Names.Single(n => n.Id == owner).SoftDelete(Commander));

        // Their name is the request's to say, and nobody approves it or gives it back.
        AsApprover();
        Assert.Equal(("Brooks, Hannah", false), ((await ReadAsync(asked.Id)).Terms.RecipientName, (await ReadAsync(asked.Id)).PartNotShown));
        Assert.Equal(EvidenceDispositionRequest.RecipientCode, await CodeAsync(() => ApproveAsync(asked.Id, coat)));
        // Said before anyone tries; a denial is still theirs to give.
        var waiting = (await ReadAsync(asked.Id)).Items.Single();
        Assert.Equal((EvidenceDispositionRequest.RecipientCode, true), (Assert.Single(waiting.Blockers), waiting.CallerMayDecide));
        AsCustodian();
        var ready = (await ReadAsync(approved)).Items.Single();
        Assert.Equal((EvidenceDispositionRequest.RecipientCode, false), (Assert.Single(ready.Blockers), ready.CallerMayCarryOut));
        Assert.Equal(EvidenceDispositionRequest.RecipientCode, await CodeAsync(() => GiveBackAsync(approved, StolenCheck, items: [bag])));
        Assert.Equal("Terms.RecipientNameId", await FieldAsync(() => Send(new ChangeDispositionRequestCommand(asked.Id, 1, GiveBack with { Reason = "Said better now.", RecipientNameId = owner }))));
        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, GiveBack with { RecipientNameId = sister }));
        Assert.Equal("Brooks, Theodora", (await ReadAsync(asked.Id)).Terms.RecipientName);
    }
}

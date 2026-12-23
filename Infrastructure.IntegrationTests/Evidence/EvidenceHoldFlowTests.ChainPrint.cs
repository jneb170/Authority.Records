using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

// What a chain of custody for court says of holds, disposals and returns (roadmap 1.11 PR 7b-1, D21), and to whom. The acts before them, and what
// its check against the audit trail finds, are EvidenceCustodyFlowTests'.
public sealed partial class EvidenceHoldFlowTests
{
    private Task<RecordReport> PrintAsync(Held held) => Send(new PrintEvidenceChainCommand(held.Item));

    private static void AssertVerified(RecordReport chain) =>
        Assert.Equal("Verified against the audit trail", Assert.IsType<ReportText>(Assert.Single(chain.Sections[0].Blocks)).Heading);

    private static IReadOnlyList<IReadOnlyList<string?>> RowsOf(RecordReport chain, string section) =>
        chain.Sections.Single(s => s.Code == section).Blocks.OfType<ReportTable>().First().Rows;

    /// <summary>Every word a print says, header and all.</summary>
    private static string Words(RecordReport chain) => JsonSerializer.Serialize(chain.Sections.SelectMany(s => s.Blocks).Select(b => (object)b)
        .Append(chain.Header).Append(chain.NotIncluded));

    [Theory]
    [InlineData(EvidenceDispositionKind.Sale, "Sold")]
    [InlineData(EvidenceDispositionKind.ConvertToAgencyUse, "Converted to agency use")]
    [InlineData(EvidenceDispositionKind.TransferPermanently, "Transferred for good")]
    [InlineData(EvidenceDispositionKind.DeliverForDisposition, "Delivered for disposition")]
    [InlineData(EvidenceDispositionKind.KeptByParty, "Kept by an outside party")]
    [InlineData(EvidenceDispositionKind.WriteOff, "Written off")]
    [InlineData(EvidenceDispositionKind.Retain, "Kept until a later day")]
    public async Task Each_way_an_item_leaves_is_printed_with_its_request_its_sign_offs_and_its_approval(EvidenceDispositionKind kind, string act)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        if (kind == EvidenceDispositionKind.KeptByParty)
        {
            AsCustodian(Custodian2);
            await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [held.Item], Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst Kim", "L-55"),
                PurposeCode: "LaboratoryAnalysis", DueOn: Today().AddDays(30)));
        }
        if (kind == EvidenceDispositionKind.WriteOff)
            await MissingAsync(held);
        var party = kind is EvidenceDispositionKind.TransferPermanently or EvidenceDispositionKind.DeliverForDisposition;
        var terms = new EvidenceDispositionTerms("No longer needed.", party ? "OtherAgency" : kind == EvidenceDispositionKind.KeptByParty ? "CrimeLaboratory" : null,
            kind == EvidenceDispositionKind.KeptByParty ? "LAB 26-9" : null, ReviewOn: kind == EvidenceDispositionKind.Retain ? Today().AddDays(400) : null);
        var request = await ApprovedAsync(kind, terms, held);
        AsCustodian();
        await Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], Receipt: party ? new EvidencePartyReceipt("Dana Fox", "P-12", "PO 26-771") : null, Reason: "Done at noon."));

        AsCommander();
        var chain = await PrintAsync(held);
        AssertVerified(chain);
        var last = RowsOf(chain, "chain")[^1];
        Assert.StartsWith(act + "\n", last[2], StringComparison.Ordinal);
        Assert.Contains($"On disposition request {(await ReadAsync(request)).RecordNumber}\n", last[2]);
        Assert.Contains("Reason: Done at noon.", last[2]);
        if (party)
            Assert.Equal("Other agency: Dana Fox (P-12)", last[4]);
        Assert.StartsWith(kind == EvidenceDispositionKind.Retain ? "In storage" : $"No longer in custody: {char.ToLowerInvariant(act[0])}{act[1..]}", FieldOf(chain, "Status when printed"), StringComparison.Ordinal);
        Assert.Equal(("Carried out", "No longer needed."), (FieldOf(chain, "The item on it"), FieldOf(chain, "Reason")));
        Assert.EndsWith($", entry {RowsOf(chain, "chain").Count}", FieldOf(chain, "Carried out"), StringComparison.Ordinal);
        var decided = RowsOf(chain, "disposition");
        Assert.Equal(kind == EvidenceDispositionKind.Retain ? ["Approved"] : ["Case officer's sign-off", "Prosecutor's sign-off", "Approved"], decided.Select(r => r[0]));
        Assert.All(decided, r => Assert.Equal("Yes", r[^1]));
        if (kind != EvidenceDispositionKind.Retain)
            Assert.Contains("Zebra letter 26-114", decided[1][3]);
        Assert.Contains(request, chain.AlsoNames.Select(s => s.RecordId!.Value));
    }

    [Fact]
    public async Task A_destruction_reads_as_waiting_until_its_witness_confirms_it()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await DestroyAsync(await ApprovedAsync(held), held);

        AsCommander();
        var chain = await PrintAsync(held);
        AssertVerified(chain);
        Assert.Contains("RECORDED, NOT CONFIRMED: it waits for its witness, and the item is not disposed of", RowsOf(chain, "chain")[^1][2]);
        Assert.Contains("Method: Incineration", RowsOf(chain, "chain")[^1][2]);
        Assert.Contains("NOT CONFIRMED by its witness", FieldOf(chain, "Carried out"));
        Assert.Equal("In storage; a destruction is recorded and waits for its witness", FieldOf(chain, "Status when printed"));

        await ConfirmsAsync(held);
        AsCommander();
        chain = await PrintAsync(held);
        AssertVerified(chain);
        var rows = RowsOf(chain, "chain");
        Assert.DoesNotContain("NOT CONFIRMED", Words(chain), StringComparison.Ordinal);
        Assert.Contains($"Witness: Someone, confirmed by entry {rows.Count}", rows[^2][2]);
        Assert.Equal(("No longer in custody: destroyed", null), (FieldOf(chain, "Status when printed"), FieldOf(chain, "Where it was")));
    }

    [Fact]
    public async Task Holds_are_printed_as_the_printer_may_know_them_and_an_order_of_the_register_as_a_legal_hold()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        AsCommander();
        await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        var hold = await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, held.Item, Note: "Xylophone: wait for the appeal."));
        await Send(new LiftEvidenceHoldCommand(hold, "The appeal is over."));
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.LegalHold, held.Item, Note: "Quokka: the civil suit."));
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.CourtOrder, held.Item, Court: "County Court 2", OrderNumber: "PR-26-7"));

        // Whoever prints it, as it is read outside the agency: neither that one is an order's, which a legal hold with no more than that beside one
        // with particulars would tell, nor that the paper could be leaving one out.
        RecordReport chain;
        foreach (var without in new string[][] { [], [Permissions.CourtOrderRead] })
        {
            AsCommander(without);
            chain = await PrintAsync(held);
            AssertVerified(chain);
            // Nor by its place: the order's own reason comes before the one it is printed with.
            Assert.Equal(["Court order", "Legal hold", "Prosecutor's hold"], RowsOf(chain, "holds").Select(r => r[0]));
            // One somebody placed for an order they name is no secret of the register's.
            Assert.Equal("County Court 2\nPR-26-7", RowsOf(chain, "holds").Single(r => r[0] == "Court order")[3]);
            var lifted = RowsOf(chain, "holds").Single(r => r[0] == "Prosecutor's hold");
            Assert.Contains("Commander Osei", lifted[2]);
            Assert.Contains("wait for the appeal", lifted[3]);
            Assert.Contains("The appeal is over.", lifted[4]);
            var bare = RowsOf(chain, "holds").Single(r => r[0] == "Legal hold");
            Assert.All(bare.Skip(1), Assert.Null);
            Assert.DoesNotContain("Quokka", Words(chain), StringComparison.Ordinal);
            Assert.Contains("Particulars of legal holds in force, and of any hold on a report that is not in the printing person's sight, one since lifted included", chain.NotIncluded);
            foreach (var word in new[] { "Quill", $"CR-{_orders}", CourtOrders.FormatNumber(2026, _orders), "register" })
                Assert.DoesNotContain(word, Words(chain), StringComparison.OrdinalIgnoreCase);
        }

        // Without evidence.hold: why, and no more; what was lifted is named as left out.
        AsCommander(Permissions.CourtOrderRead, Permissions.EvidenceHold);
        chain = await PrintAsync(held);
        Assert.Equal(["Court order", "Legal hold"], RowsOf(chain, "holds").Select(r => r[0]));
        Assert.DoesNotContain("PR-26-7", Words(chain), StringComparison.Ordinal);
        Assert.Contains(chain.NotIncluded, n => n.StartsWith("Particulars of holds", StringComparison.Ordinal));
    }

    /// <summary>
    /// What was typed on a paper about one item may name a victim of another report: one reason is typed for every item of a request or of an act, and a
    /// hold on another report that lists the item is printed with its note.
    /// </summary>
    [Fact]
    public async Task A_victim_of_another_report_that_shares_a_request_an_act_or_the_item_is_named_by_the_pseudonym()
    {
        var drop = await RoomAsync();
        var (asked, moved, listed) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var hers = await ShelvedItemAsync(drop);
        await PseudonymousVictimAsync(hers, "Pseudovictim", onTheReport: true);
        const string said = "Alma Pseudovictim agreed.";

        await AskAsync(EvidenceDispositionKind.Destroy, Incinerate with { Reason = said }, asked.Item, hers.Item);
        var shelf = await LocationAsync("MAIN-BULK");
        AsCustodian();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, [moved.Item, hers.Item], LocationId: shelf, Reason: said));
        AsCommander();
        await EntryAsync(InvolvementOwnerTypes.Incident, hers.Incident, listed.Property);
        await Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, OwnerType: InvolvementOwnerTypes.Incident, OwnerId: hers.Incident, Note: said));

        foreach (var item in new[] { asked, moved, listed })
        {
            AsCommander();
            var chain = await PrintAsync(item);
            AssertVerified(chain);
            Assert.Contains("A.B. agreed.", Words(chain).Replace("[A.B.]", "A.B.", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.DoesNotContain("Pseudovictim", Words(chain), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(chain.Sections.Single(s => s.Code == "item").Blocks.OfType<ReportNote>(), n => n.Text.StartsWith(ConfigurationKeys.PseudonymPrintLine, StringComparison.Ordinal));
        }

        // A paper that names nobody by one does not say that somebody has one.
        var plain = await ShelvedItemAsync(drop);
        AsCustodian();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, [plain.Item], LocationId: shelf));
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.Moved, [plain.Item, hers.Item], LocationId: await LocationAsync("MAIN-GEN"), Reason: "Shelf cleared."));
        AsCommander();
        Assert.Empty((await PrintAsync(plain)).Sections.Single(s => s.Code == "item").Blocks.OfType<ReportNote>());
    }

    [Fact]
    public async Task Of_an_order_of_the_register_that_a_disposal_rests_on_the_paper_tells_nobody()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order }, [held.Item]));

        // Not to whoever may open the register either: who reads the paper may not.
        AsCommander();
        var chain = await PrintAsync(held);
        AssertVerified(chain);
        Assert.StartsWith("90000: destroy", FieldOf(chain, "Request"), StringComparison.Ordinal);
        foreach (var word in new[] { "Quill", $"CR-{_orders}", CourtOrders.FormatNumber(2026, _orders), "register" })
            Assert.DoesNotContain(word, Words(chain), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["Legal hold"], RowsOf(chain, "holds").Select(r => r[0]));
    }

    [Fact]
    public async Task A_request_that_was_changed_and_cancelled_says_what_was_asked_before_who_cancelled_it_and_why()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        AsCustodian();
        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { DestructionMethodCode = "Smelting", Reason = "Said better now." }));
        await Send(new CancelEvidenceDispositionCommand(asked.Id, "Wombat: the case was opened again."));

        AsCommander();
        var chain = await PrintAsync(held);
        AssertVerified(chain);
        Assert.Equal(("Said better now.", "Smelting", "Wombat: the case was opened again."), (FieldOf(chain, "Reason"), FieldOf(chain, "Method"), FieldOf(chain, "Why it was cancelled")));
        Assert.EndsWith(", Tech Cole", FieldOf(chain, "Cancelled"), StringComparison.Ordinal);
        Assert.EndsWith(", Tech Cole", FieldOf(chain, "Terms changed"), StringComparison.Ordinal);
        var before = Assert.Single(chain.Sections.Single(s => s.Code == "disposition").Blocks.OfType<ReportTable>().Last().Rows);
        Assert.Equal($"Reason: {Incinerate.Reason}\nMethod: Incineration", before[^1]);

        // What was typed is for whoever works on it.
        ActAs(Reader, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint });
        chain = await PrintAsync(held);
        Assert.Equal("Not shown to the person who printed this", FieldOf(chain, "Why it was cancelled"));
        Assert.DoesNotContain("Wombat", Words(chain), StringComparison.Ordinal);
        Assert.DoesNotContain(Incinerate.Reason!, Words(chain), StringComparison.Ordinal);
    }

    /// <summary>An item written off is found and taken in again under a new tag: each paper says that there is the other.</summary>
    [Fact]
    public async Task An_item_that_left_says_what_its_holds_do_not_and_the_tag_the_same_property_came_back_under()
    {
        var drop = await RoomAsync();
        var held = await ShelvedItemAsync(drop);
        await SetStatusAsync<Incident>(held.Incident, RecordStatus.Open);
        await MissingAsync(held);
        AsCommander();
        const string mayHaveLeft = "may have left while one was in force";
        var chain = await PrintAsync(held);
        Assert.Equal(["Its report is open"], RowsOf(chain, "holds").Select(r => r[0]));
        Assert.DoesNotContain(mayHaveLeft, Words(chain), StringComparison.Ordinal);

        // A report that is open does not keep a missing item from being written off.
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
        AsCustodian();
        await Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item]));
        AsCommander();
        chain = await PrintAsync(held);
        AssertVerified(chain);
        Assert.Empty(RowsOf(chain, "holds"));
        Assert.Contains(mayHaveLeft, Assert.Single(chain.Sections.Single(s => s.Code == "holds").Blocks.OfType<ReportNote>()).Text, StringComparison.Ordinal);
        Assert.Null(FieldOf(chain, "Same property under another tag"));

        var incident = await CreateIncidentAsync();
        var again = await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, await EntryAsync(InvolvementOwnerTypes.Incident, incident, held.Property), EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-2"), DropOffLocationId: drop));
        chain = await PrintAsync(held);
        Assert.Equal($"{again.TagNumber} (in custody)", FieldOf(chain, "Same property under another tag"));
        Assert.Contains(again.Id, chain.AlsoNames.Select(s => s.RecordId!.Value));
        chain = await PrintAsync(held with { Item = again.Id });
        Assert.Equal($"{held.Tag} (no longer in custody)", FieldOf(chain, "Same property under another tag"));

        // Out of the printing person's sight it is not named, and the paper says that there could be one.
        await using (var db = CreateDb())
            await db.EvidenceItems.Where(i => i.Id == again.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.AgencyId, AgencyB));
        chain = await PrintAsync(held);
        Assert.Null(FieldOf(chain, "Same property under another tag"));
        Assert.Contains("Any custody of the same property under a tag that is not in the printing person's sight", chain.NotIncluded);
    }

    /// <summary>As many requests as a page holds: the page after the last answers with the last again.</summary>
    [Fact]
    public async Task Every_disposition_request_is_printed_once_when_they_fill_the_last_page()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        AsCustodian();
        // Saved at once: a command for each would take most of a minute.
        await using (var db = CreateDb())
        {
            var (by, now) = (new EvidencePerson(Custodian, "Someone", null), DateTime.UtcNow);
            for (var i = 0; i < ListPaging.MaxPageSize; i++)
            {
                var request = EvidenceDispositionRequest.Open(JurisdictionId, AgencyA, EvidenceDispositionKind.Sale, [held.Item], new EvidenceDispositionTerms("No longer needed."), by, now, Today());
                request.Cancel("Asked too early.", by, now);
                db.EvidenceDispositionRequests.Add(request);
            }
            await db.SaveChangesAsync();
        }

        var chain = await PrintAsync(held);
        Assert.Equal(ListPaging.MaxPageSize, chain.Sections.Single(s => s.Code == "disposition").Blocks.OfType<ReportTable>().Count());
    }

    [Fact]
    public async Task A_return_says_whom_it_went_back_to_only_to_who_may_see_them_and_a_victim_by_the_pseudonym()
    {
        var drop = await RoomAsync();
        var coat = await ShelvedItemAsync(drop);
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah", new DateTime(Today().Year - 12, 1, 1));
        await GiveBackAsync(await ApprovedAsync(Return, GiveBack with { RecipientNameId = owner }, coat), StolenCheck, new EvidencePartyReceipt("Theo Brooks"), items: [coat]);

        AsCustodian();
        var chain = await PrintAsync(coat);
        AssertVerified(chain);
        var release = RowsOf(chain, "chain")[^1][2]!;
        foreach (var line in new[] { "Returned to: Brooks, Hannah (JUVENILE)", "Taken by: Theo Brooks", "Identification shown: Driver license", "Attested: it was checked against stolen property records" })
            Assert.Contains(line, release);
        Assert.EndsWith("Contains juvenile information.", chain.Header.Marking, StringComparison.Ordinal);

        // Someone who reads no names prints the chain, and it names nobody.
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.NameRead]).ToHashSet());
        chain = await PrintAsync(coat);
        AssertVerified(chain);
        Assert.Contains("Returned to: Not shown", RowsOf(chain, "chain")[^1][2]);
        Assert.DoesNotContain("Brooks", Words(chain), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Zebra: the case", Words(chain), StringComparison.Ordinal);

        // A victim with a pseudonym: by it to everyone, whoever prints, and nobody who could give them away.
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var hat = await ShelvedItemAsync(drop);
        await PseudonymousVictimAsync(hat, "Pseudovictim");
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        var asked = await Send(new RequestEvidenceDispositionCommand(Return, GiveBack with { Reason = "Alma Pseudovictim asked for it." }, [hat.Item]));
        await BothSignAsync(asked.Id, hat);
        AsApprover();
        await ApproveAsync(asked.Id, hat);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.RecordsPseudonym);
        await Send(new CarryOutEvidenceDispositionCommand(asked.Id, 1, [hat.Item], Receipt: new EvidencePartyReceipt("Theo Pseudovictim"), Attestations: StolenCheck,
            Identification: EvidenceIdentification.DriverLicense));
        foreach (var more in new[] { Array.Empty<string>(), [Permissions.RecordsPseudonym] })
        {
            As(Custodian, RoleNames.EvidenceTechnician, more);
            chain = await PrintAsync(hat);
            AssertVerified(chain);
            Assert.Contains("Returned to: A.B.", RowsOf(chain, "chain")[^1][2]);
            Assert.Contains("Taken by: Not shown", RowsOf(chain, "chain")[^1][2]);
            Assert.DoesNotContain("Pseudovictim", Words(chain), StringComparison.OrdinalIgnoreCase);
        }
    }
}

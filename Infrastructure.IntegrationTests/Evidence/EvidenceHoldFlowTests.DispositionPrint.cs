using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

// The record of a disposition request (roadmap 1.11 PR 7b-2, D14 to D18): what it says of each way an item leaves, and what it leaves out, for whom.
public sealed partial class EvidenceHoldFlowTests
{
    private const string Unseen = "Not shown to the person who printed this";

    private Task<RecordReport> PrintRequestAsync(Guid request, string? recipient = null) => Send(new PrintEvidenceDispositionCommand(request, recipient));

    [Fact]
    public async Task A_disposition_record_says_what_was_asked_how_each_way_was_carried_out_and_who_signed_and_decided()
    {
        var drop = await RoomAsync();
        foreach (var (kind, act) in new[]
                 {
                     (EvidenceDispositionKind.Sale, "Sold"), (EvidenceDispositionKind.ConvertToAgencyUse, "Converted to agency use"),
                     (EvidenceDispositionKind.TransferPermanently, "Transferred for good"), (EvidenceDispositionKind.DeliverForDisposition, "Delivered for disposition"),
                     (EvidenceDispositionKind.KeptByParty, "Kept by an outside party"), (EvidenceDispositionKind.Retain, "Kept until a later day"),
                 })
        {
            var held = await ShelvedItemAsync(drop);
            if (kind == EvidenceDispositionKind.KeptByParty)
            {
                AsCustodian(Custodian2);
                await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.CheckedOut, [held.Item], Party: new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst Kim", "L-55"),
                    PurposeCode: "LaboratoryAnalysis", DueOn: Today().AddDays(30)));
            }
            var party = kind is EvidenceDispositionKind.TransferPermanently or EvidenceDispositionKind.DeliverForDisposition;
            var terms = new EvidenceDispositionTerms("No longer needed.", party ? "OtherAgency" : kind == EvidenceDispositionKind.KeptByParty ? "CrimeLaboratory" : null,
                kind == EvidenceDispositionKind.KeptByParty ? "LAB 26-9" : null, ReviewOn: kind == EvidenceDispositionKind.Retain ? Today().AddDays(400) : null);
            var request = await ApprovedAsync(kind, terms, held);

            AsCommander();
            var before = await PrintRequestAsync(request);
            Assert.Equal("Approved, and not yet carried out for every item", FieldOf(before, "Status when printed"));
            Assert.Empty(RowsOf(before, "carried-out"));
            Assert.Equal("Open", RowsOf(before, "items").Single()[5]);

            AsCustodian();
            await Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item], Receipt: party ? new EvidencePartyReceipt("Dana Fox", "P-12", "PO 26-771") : null, Reason: "Done at noon."));

            AsCommander();
            var paper = await PrintRequestAsync(request, "The city council");
            var number = (await ReadAsync(request)).RecordNumber;
            Assert.Equal(("Evidence disposition record", $"Evidence disposition {number}", "The city council"), (paper.Title, paper.RecordLabel, paper.Header.Recipient));
            Assert.StartsWith($"{number}: ", FieldOf(paper, "Request"), StringComparison.Ordinal);
            Assert.Equal(("Closed: nothing is left to carry out", "No longer needed."), (FieldOf(paper, "Status when printed"), FieldOf(paper, "Reason")));
            Assert.EndsWith(", Tech Cole", FieldOf(paper, "Asked for"), StringComparison.Ordinal);

            var item = RowsOf(paper, "items").Single();
            Assert.Equal(held.Tag, item[0]);
            Assert.Contains("Serial number: ", item[1]);
            Assert.EndsWith(", item 1", item[2], StringComparison.Ordinal);
            Assert.Equal("Evidence\nGeneral evidence\nRetention class: General evidence", item[3]);
            Assert.StartsWith("Carried out\nEntry ", item[5], StringComparison.Ordinal);

            var done = RowsOf(paper, "carried-out").Single();
            Assert.Equal((held.Tag, "Tech Cole"), (done[0], done[4]));
            Assert.StartsWith(act, done[2], StringComparison.Ordinal);
            Assert.Contains("Reason: Done at noon.", done[2]);
            if (party)
            {
                Assert.Equal("Other agency: Dana Fox (P-12)", done[3]);
                Assert.Contains("Reference: PO 26-771", done[2]);
                Assert.Equal("Other agency", FieldOf(paper, "To"));
            }
            if (kind == EvidenceDispositionKind.KeptByParty)
                Assert.Equal(("Crime laboratory", "LAB 26-9"), (FieldOf(paper, "To"), FieldOf(paper, "Reference")));
            if (kind == EvidenceDispositionKind.Retain)
                Assert.Equal(Today().AddDays(400).ToString("MM/dd/yyyy", System.Globalization.CultureInfo.InvariantCulture), FieldOf(paper, "To be looked at again"));

            var signed = RowsOf(paper, "sign-offs");
            Assert.Equal(kind == EvidenceDispositionKind.Retain ? ["Approved"] : ["Case officer's sign-off", "Prosecutor's sign-off", "Approved"], signed.Select(r => r[1]));
            Assert.All(signed, r => Assert.Equal((held.Tag, "Yes"), (r[0], r[^1])));

            // Logged under its number with whom it is for, and the trail finds it under the request, its item and their report.
            await using var db = CreateDb();
            var output = await db.RecordOutputs.AsNoTracking().OrderByDescending(o => o.Number).FirstAsync();
            Assert.Equal((paper.Header.OutputNumber, RecordOutputs.EvidenceDisposition, RecordOutputs.Pdf, "The city council"), (output.DisplayNumber, output.OutputType, output.Format, output.Recipient));
            Assert.Equal((AuditSubjects.EvidenceDisposition, (Guid?)request, (long?)number), (output.SubjectRecordType, output.SubjectId, output.SubjectRecordNumber));
            Assert.Equal(new HashSet<Guid?> { request, held.Item, held.Incident }, LastRowNames(nameof(PrintEvidenceDispositionCommand)).Select(s => s.RecordId).ToHashSet());
        }
    }

    [Fact]
    public async Task A_disposition_record_never_reads_a_destruction_as_done_before_its_witness_confirmed_it_and_shows_one_set_aside()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var request = await ApprovedAsync(held);
        await DestroyAsync(request, held);

        AsCommander();
        var paper = await PrintRequestAsync(request);
        Assert.Contains("NOT CONFIRMED by its witness: the item is not disposed of", RowsOf(paper, "items").Single()[5]);
        Assert.Contains("RECORDED, NOT CONFIRMED: it waits for its witness, and the item is not disposed of\nWitness: Someone, who did NOT CONFIRM it\nMethod: Incineration", RowsOf(paper, "carried-out").Single()[2]);
        Assert.Equal("Approved, and not yet carried out for every item", FieldOf(paper, "Status when printed"));

        AsCustodian();
        await Send(new CorrectCustodyEventCommand(held.Item, (await ItemAsync(held)).PendingWitnessEventId!.Value, "The burn was called off."));
        AsCommander();
        paper = await PrintRequestAsync(request);
        Assert.Equal("Open", RowsOf(paper, "items").Single()[5]);
        var setAside = RowsOf(paper, "carried-out").Single()[2]!;
        Assert.Contains("SET ASIDE by a correction, ", setAside);
        Assert.Contains(", Tech Cole: it did not take effect", setAside);
        Assert.DoesNotContain("it waits for its witness", setAside, StringComparison.Ordinal);

        await DestroyAsync(request, held);
        await ConfirmsAsync(held);
        AsCommander();
        paper = await PrintRequestAsync(request);
        Assert.StartsWith("Carried out\nEntry ", RowsOf(paper, "items").Single()[5], StringComparison.Ordinal);
        var acts = RowsOf(paper, "carried-out");
        Assert.Equal(2, acts.Count);
        Assert.Contains("SET ASIDE", acts[0][2]);
        Assert.Contains("Witness: Someone, who confirmed it ", acts[1][2]);
        Assert.DoesNotContain("NOT CONFIRM", acts[1][2], StringComparison.Ordinal);
    }

    /// <summary>The witness confirms it as the paper's facts are read: in the middle of the request, and between the acts on it and what answered them.</summary>
    [Theory]
    [InlineData("FROM \"EvidenceDispositionOutcomes\"")]
    [InlineData("\"DispositionRequestId\" = ")]
    public async Task A_disposition_record_does_not_say_both_that_a_destruction_waits_for_its_witness_and_that_they_confirmed_it(string read)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var request = await ApprovedAsync(held);
        await DestroyAsync(request, held);

        AsCommander();
        _ownContexts = true;
        _atRead.Once(read, async () =>
        {
            await ConfirmsAsync(held);
            AsCommander();
        });
        var paper = await PrintRequestAsync(request);
        Assert.True(_atRead.Ran);
        Assert.StartsWith("Carried out\nEntry ", RowsOf(paper, "items").Single()[5], StringComparison.Ordinal);
        Assert.Contains("who confirmed it ", RowsOf(paper, "carried-out").Single()[2]);
        Assert.DoesNotContain("NOT CONFIRM", Words(paper), StringComparison.Ordinal);
    }

    /// <summary>The item is found as the paper's facts are read, which changes nothing of the request that wrote it off: it is in custody, and has not left it again.</summary>
    [Fact]
    public async Task A_disposition_record_does_not_say_that_an_item_found_as_it_is_printed_has_left_custody_again()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await MissingAsync(held);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
        AsCustodian();
        await Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item]));

        AsCommander();
        _ownContexts = true;
        _atRead.Once("\"DispositionRequestId\" = ", async () =>
        {
            await FindAsync(held);
            AsCommander();
        });
        var paper = await PrintRequestAsync(request);
        Assert.True(_atRead.Ran);
        Assert.EndsWith("FOUND SINCE, and in custody again", RowsOf(paper, "items").Single()[5], StringComparison.Ordinal);
    }

    /// <summary>A paper whose facts change every time they are read is refused, to be asked for again, and is not logged as one that went out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_paper_whose_facts_keep_changing_as_they_are_read_is_refused_and_not_logged(bool isChain)
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        AsCommander();
        var printed = await PrintedAsync();
        _ownContexts = true;
        var changes = 0;
        void Again() => _atRead.Once("FROM \"EvidenceDispositionOutcomes\"", async () =>
        {
            changes++;
            await AlterItemAsync(held.Item, s => s.SetProperty(i => i.LastSequence, i => i.LastSequence + 1));
            Again();
        });
        Again();

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => isChain ? Send(new PrintEvidenceChainCommand(held.Item)) : PrintRequestAsync(asked.Id));
        Assert.Equal(3, changes);
        Assert.Equal(printed, await PrintedAsync());

        async Task<int> PrintedAsync()
        {
            await using var db = CreateDb();
            return await db.RecordOutputs.CountAsync();
        }
    }

    /// <summary>What is burned and not confirmed yet is not to be looked for on its shelf: neither a count's report nor the incident's says that it is there.</summary>
    [Fact]
    public async Task The_other_papers_do_not_say_that_an_item_whose_destruction_waits_for_its_witness_is_in_storage()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await DestroyAsync(await ApprovedAsync(held), held);
        AsCustodian();
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, await LocationAsync("MAIN-GEN")));
        await Send(new CompleteEvidenceInventoryCommand(count.Id));

        AsCommander();
        var shelf = (await ItemAsync(held)).LocationPath;
        Assert.Equal([held.Tag, "General evidence", shelf, $"Recorded as destroyed from {shelf}, not confirmed by the witness yet"],
            RowsOf(await Send(new PrintEvidenceInventoryCommand(count.Id)), "missing").Single());
        async Task<string?> OnTheIncidentAsync() => RowsOf(await Send(new PrintIncidentReportCommand(held.Incident)), PrintSections.Property).Single()[^1];
        Assert.Equal($"{held.Tag}, recorded as destroyed, not confirmed by the witness yet", await OnTheIncidentAsync());
        var export = await Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery()));
        Assert.Contains($"Recorded as destroyed from {shelf}, not confirmed by the witness yet", System.Text.Encoding.UTF8.GetString(export.Content), StringComparison.Ordinal);

        await ConfirmsAsync(held);
        AsCommander();
        Assert.Equal("No longer in custody", RowsOf(await Send(new PrintEvidenceInventoryCommand(count.Id)), "missing").Single()[^1]);
        Assert.Equal($"{held.Tag}, no longer in custody", await OnTheIncidentAsync());
    }

    /// <summary>One person's report that an item is missing moves it nowhere until a second confirms it: no paper says that it is on its shelf without saying so.</summary>
    [Fact]
    public async Task The_other_papers_say_that_an_item_is_reported_missing_before_a_second_person_confirms_it()
    {
        const string reported = "; reported missing, not confirmed yet";
        var held = await ShelvedItemAsync(await RoomAsync());
        AsCustodian();
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, await LocationAsync("MAIN-GEN")));
        await Send(new CompleteEvidenceInventoryCommand(count.Id));
        AsCommander();
        var shelf = (await ItemAsync(held)).LocationPath;
        var missing = (await Send(new PrintEvidenceInventoryCommand(count.Id))).Sections.Single(s => s.Code == "missing").Blocks.OfType<ReportTable>().Single();
        // Nobody has acted on the count: the paper says where the system has it, not that it is there.
        Assert.Equal(["Tag", "Category", "Where the system had it at completion", "Where the system has it now"], missing.Headers);
        Assert.Equal([held.Tag, "General evidence", shelf, shelf], missing.Rows.Single());

        AsCustodian();
        await Send(new RecordCustodyEventsCommand(EvidenceCustodyKind.ReportedMissing, [held.Item], Reason: "Not on the shelf at the count"));
        AsCommander();
        Assert.Equal(shelf + reported, RowsOf(await Send(new PrintEvidenceInventoryCommand(count.Id)), "missing").Single()[^1]);
        Assert.Equal($"{held.Tag}, in storage{reported}", RowsOf(await Send(new PrintIncidentReportCommand(held.Incident)), PrintSections.Property).Single()[^1]);
        var export = await Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery()));
        Assert.Contains($"{shelf}{reported}", System.Text.Encoding.UTF8.GetString(export.Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_disposition_record_says_that_an_item_written_off_was_found_since()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await MissingAsync(held);
        var request = await ApprovedAsync(EvidenceDispositionKind.WriteOff, GivenUp, held);
        AsCustodian();
        await Send(new CarryOutEvidenceDispositionCommand(request, 1, [held.Item]));
        AsCommander();
        Assert.DoesNotContain("FOUND SINCE", Words(await PrintRequestAsync(request)), StringComparison.Ordinal);
        await FindAsync(held);
        AsCommander();
        var paper = await PrintRequestAsync(request);
        Assert.StartsWith("Carried out\n", RowsOf(paper, "items").Single()[5], StringComparison.Ordinal);
        Assert.EndsWith("FOUND SINCE, and in custody again", RowsOf(paper, "items").Single()[5], StringComparison.Ordinal);
        Assert.StartsWith("Written off", RowsOf(paper, "carried-out").Single()[2], StringComparison.Ordinal);

        // Burned on a request of its own since: that it was found stays on the paper of the first.
        var second = await ApprovedAsync(held);
        await DestroyAsync(second, held);
        await ConfirmsAsync(held);
        AsCommander();
        Assert.EndsWith("FOUND SINCE, and has left custody again: its own chain of custody says how", RowsOf(await PrintRequestAsync(request), "items").Single()[5], StringComparison.Ordinal);
        Assert.DoesNotContain("FOUND SINCE", Words(await PrintRequestAsync(second)), StringComparison.Ordinal);
    }

    /// <summary>A row that says the same of every item names them all; nothing is said to be of all of them that is not.</summary>
    [Fact]
    public async Task A_disposition_record_says_once_what_is_the_same_of_several_items_and_names_what_left_the_request()
    {
        var drop = await RoomAsync();
        var (burned, too, denied, off) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var asked = await AskAsync(burned, too, denied, off);
        AsCustodian();
        await Send(new RemoveDispositionItemsCommand(asked.Id, [off.Item]));
        await BothSignAsync(asked.Id, burned, too, denied);
        AsApprover();
        await ApproveAsync(asked.Id, burned, too);
        await DenyAsync(asked.Id, denied);
        await DestroyAsync(asked.Id, burned, too);

        AsCommander();
        var paper = await PrintRequestAsync(asked.Id);
        var items = RowsOf(paper, "items").ToDictionary(r => r[0]!, r => r[5]!);
        Assert.StartsWith("Denied ", items[denied.Tag], StringComparison.Ordinal);
        Assert.EndsWith(", Lt. Price", items[denied.Tag], StringComparison.Ordinal);
        Assert.StartsWith("Taken off ", items[off.Tag], StringComparison.Ordinal);
        Assert.Equal($"{burned.Tag}, {too.Tag}", RowsOf(paper, "carried-out").Single()[0]);
        var signed = RowsOf(paper, "sign-offs");
        Assert.Equal(new[] { $"{burned.Tag}, {too.Tag}, {denied.Tag}", $"{burned.Tag}, {too.Tag}, {denied.Tag}", $"{burned.Tag}, {too.Tag}", denied.Tag }, signed.Select(r => r[0]));
        Assert.Equal("Xylophone: not yet.", signed.Single(r => r[1] == "Denied")[4]);

        var both = await ApprovedAsync(await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        AsCommander();
        Assert.All(RowsOf(await PrintRequestAsync(both), "sign-offs"), r => Assert.Equal("All 2 items above", r[0]));
    }

    /// <summary>Of a request whose other item, out of the reader's sight, was burned: the paper speaks of the items it lists, never of the whole request.</summary>
    [Fact]
    public async Task A_disposition_record_says_that_nothing_was_carried_out_only_of_the_items_it_lists()
    {
        var drop = await RoomAsync();
        var (open, secret) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        var asked = await AskAsync(open, secret);
        await BothSignAsync(asked.Id, secret);
        AsApprover();
        await ApproveAsync(asked.Id, secret);
        await DestroyAsync(asked.Id, secret);
        await ConfirmsAsync(secret);
        await RestrictAsync(secret.Incident);

        ActAs(Reader, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint });
        var paper = await PrintRequestAsync(asked.Id);
        Assert.Equal(open.Tag, RowsOf(paper, "items").Single()[0]);
        foreach (var (section, empty) in new[] { ("carried-out", "Nothing was carried out for the items above."), ("sign-offs", "No sign-off and no decision on the items above.") })
        {
            var table = paper.Sections.Single(s => s.Code == section).Blocks.OfType<ReportTable>().First();
            Assert.Equal((0, empty), (table.Rows.Count, table.Empty));
        }
        Assert.Contains("Items of the request that are not in the printing person's sight", paper.NotIncluded);
        Assert.DoesNotContain(secret.Tag, Words(paper), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_disposition_record_shows_what_was_asked_before_and_that_a_sign_off_on_it_counts_no_more()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        AsCommander();
        await OfficerSignsAsync(asked.Id, held);
        AsCustodian();
        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { DestructionMethodCode = "Smelting", Reason = "Said better now." }));
        await Send(new CancelEvidenceDispositionCommand(asked.Id, "Wombat: the case was opened again."));

        AsCommander();
        var paper = await PrintRequestAsync(asked.Id);
        Assert.Equal(("Cancelled", "Wombat: the case was opened again."), (FieldOf(paper, "Status when printed"), FieldOf(paper, "Why it was cancelled")));
        Assert.Equal(("Said better now.", "Smelting"), (FieldOf(paper, "Reason"), FieldOf(paper, "Method")));
        var before = Assert.Single(paper.Sections.Single(s => s.Code == "basis").Blocks.OfType<ReportTable>().Single().Rows);
        Assert.Equal(("Tech Cole", $"Reason: {Incinerate.Reason}\nMethod: Incineration"), (before[1], before[2]));
        Assert.Equal("No, set aside since", RowsOf(paper, "sign-offs").Single()[^1]);
        Assert.StartsWith("Cancelled ", RowsOf(paper, "items").Single()[5], StringComparison.Ordinal);
    }

    /// <summary>What the state's law asked for is said in words that name no statute, whatever the state.</summary>
    [Fact]
    public async Task In_Texas_a_disposition_record_says_the_ground_the_notices_and_what_was_attested_and_cites_no_statute()
    {
        var drop = await TexasRoomAsync();
        var swab = await ShelvedAsync(drop, EvidenceRetentionClasses.Biological);
        var asked = await AskAsync(Destroy, Incinerate with { State = AfterSentence(100) }, swab.Item);
        AsCommander();
        await OfficerSignsAsync(asked.Id, swab);
        await ProsecutorSignsAsync(asked.Id, Reyes with { SignedOn = Today(), AttestsGround = true }, swab);
        AsApprover();
        await ApproveAsync(asked.Id, swab);
        await DestroyAttestingAsync(asked.Id, [EvidenceAttestation.NoObjectionReceived], swab);
        await ConfirmsAsync(swab);

        AsCommander();
        var paper = await PrintRequestAsync(asked.Id);
        string On(int daysAgo) => Today().AddDays(-daysAgo).ToString("MM/dd/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("Every sentence, supervision or commitment is over, and nobody is still sought", FieldOf(paper, "Ground"));
        Assert.Equal((($"proof came on {On(100)}"), $"mailed on {On(103)}", $"mailed on {On(103)}"),
            (FieldOf(paper, "Notice to the defendant"), FieldOf(paper, "Notice to their last attorney"), FieldOf(paper, "Notice to the convicting court")));
        Assert.Contains("Attested: no written objection was received", RowsOf(paper, "carried-out").Single()[2]);
        Assert.EndsWith("It says what the state's law asks of it", RowsOf(paper, "sign-offs").Single(r => r[1] == "Prosecutor's sign-off")[4], StringComparison.Ordinal);
        foreach (var word in new[] { "art.", "Code of Criminal", "38.43", "Texas" })
            Assert.DoesNotContain(word, Words(paper), StringComparison.OrdinalIgnoreCase);

        // Whoever works on no disposal is told none of it, and that it is left out.
        As(Reader, RoleNames.Officer);
        paper = await PrintRequestAsync(asked.Id);
        Assert.Null(FieldOf(paper, "Ground"));
        Assert.Equal(Unseen, FieldOf(paper, "Reason"));
        Assert.DoesNotContain("Zebra letter", Words(paper), StringComparison.Ordinal);
        Assert.Contains("Part of what was written on the request, and what it gives under the law of the state (no permission)", paper.NotIncluded);
    }

    [Fact]
    public async Task Of_an_order_of_the_register_a_disposition_record_tells_nobody_and_one_named_by_court_and_number_it_prints()
    {
        var drop = await RoomAsync();
        var held = await ShelvedItemAsync(drop);
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var asked = await Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.Destroy, Incinerate with { CourtOrderId = order, OrderDirectsDisposition = true }, [held.Item]));

        const string mayHaveMore = "Any order or other basis of the request that this paper does not name, and any change of the request that was only about one";
        foreach (var without in new string[][] { [], [Permissions.CourtOrderRead] })
        {
            AsCommander(without);
            var paper = await PrintRequestAsync(asked.Id);
            Assert.Equal((Incinerate.Reason, null), (FieldOf(paper, "Reason"), FieldOf(paper, "Court order")));
            foreach (var word in new[] { "Quill", $"CR-{_orders}", CourtOrders.FormatNumber(2026, _orders), "register", order.ToString() })
                Assert.DoesNotContain(word, Words(paper), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(mayHaveMore, paper.NotIncluded);
        }

        // A request with no such order says no less, so that what the paper leaves out tells nobody of one.
        AsCommander();
        var owner = await CreateNameAsync("Brooks", "Hannah");
        var coat = await ShelvedItemAsync(drop);
        var named = await AskAsync(Return, GiveBack with
        {
            RecipientNameId = owner, OrderCourt = "296th District Court", OrderNumber = "296-114", OrderCondition = "Kept available for the trial.",
        }, coat.Item);
        AsCommander();
        var typed = await PrintRequestAsync(named.Id);
        Assert.Equal(("296th District Court, 296-114", "Kept available for the trial."), (FieldOf(typed, "Court order"), FieldOf(typed, "Condition of the order")));
        Assert.Contains(mayHaveMore, typed.NotIncluded);
    }

    /// <summary>
    /// The item's report is under an order of nondisclosure (1.20): the papers about evidence are read outside the agency, so they do not
    /// carry the line that an internal print of the report does.
    /// </summary>
    [Fact]
    public async Task The_papers_about_evidence_of_a_report_under_an_order_of_nondisclosure_tell_nobody_of_the_order()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var asked = await AskAsync(EvidenceDispositionKind.Destroy, Incinerate, held.Item);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, held.Incident);

        AsCommander();
        foreach (var paper in new[] { await PrintAsync(held), await PrintRequestAsync(asked.Id) })
            foreach (var word in new[] { "restricting disclosure", "nondisclosure", "Not for release" })
                Assert.DoesNotContain(word, paper.Header.Marking + Words(paper), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An order arrives about an item already on a request, which is changed to rest on it: neither paper shows a change that changed nothing.</summary>
    [Fact]
    public async Task A_change_of_a_request_that_was_only_about_an_order_of_the_register_is_on_neither_paper()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        await ProsecutorSignsAsync(asked.Id, 1, held);
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, held.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        Assert.Equal(2, (await Send(new ChangeDispositionRequestCommand(asked.Id, 1, Incinerate with { CourtOrderId = order, OrderDirectsDisposition = true }))).TermsVersion);

        async Task BothAsync(Action<RecordReport, string> check)
        {
            AsCommander(Permissions.CourtOrderRead);
            check(await PrintRequestAsync(asked.Id), "basis");
            check(await PrintAsync(held), "disposition");
        }
        await BothAsync((paper, section) =>
        {
            Assert.Null(FieldOf(paper, "Terms changed"));
            Assert.DoesNotContain(paper.Sections.Single(s => s.Code == section).Blocks.OfType<ReportTable>(), t => t.Headers[0] == "Asked for before");
            // The sign-off it set aside reads as one that a hold set aside.
            Assert.Contains("No, set aside since", Words(paper), StringComparison.Ordinal);
            Assert.Contains("This paper does not say which it was.", Words(paper), StringComparison.Ordinal);
            Assert.Contains(paper.NotIncluded, n => n.EndsWith("that was only about one", StringComparison.Ordinal));
        });

        // A change of what is printed is shown, and what it replaced as asked for since the request was opened.
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        await Send(new ChangeDispositionRequestCommand(asked.Id, 2, Incinerate with { CourtOrderId = order, OrderDirectsDisposition = true, Reason = "Said better now." }));
        await BothAsync((paper, section) =>
        {
            Assert.Equal("Said better now.", FieldOf(paper, "Reason"));
            Assert.NotNull(FieldOf(paper, "Terms changed"));
            var before = Assert.Single(paper.Sections.Single(s => s.Code == section).Blocks.OfType<ReportTable>().Single(t => t.Headers[0] == "Asked for before").Rows);
            Assert.StartsWith(before[0]!, FieldOf(paper, "Asked for"), StringComparison.Ordinal);
            Assert.Contains(Incinerate.Reason!, before[^1], StringComparison.Ordinal);
        });

        // Two changes about the order in a row, the second back to what was told before the first, are on neither paper; then one that is.
        var better = Incinerate with { CourtOrderId = order, OrderDirectsDisposition = true, Reason = "Said better now." };
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        await Send(new ChangeDispositionRequestCommand(asked.Id, 3, better with { OrderDirectsDisposition = false }));
        await Send(new ChangeDispositionRequestCommand(asked.Id, 4, better));
        Assert.Equal(6, (await Send(new ChangeDispositionRequestCommand(asked.Id, 5, better with { DestructionMethodCode = "Smelting" }))).TermsVersion);
        await BothAsync((paper, section) =>
        {
            Assert.Equal("Smelting", FieldOf(paper, "Method"));
            // The first asked for first.
            Assert.Equal([$"Reason: {Incinerate.Reason}\nMethod: Incineration", "Reason: Said better now.\nMethod: Incineration"],
                paper.Sections.Single(s => s.Code == section).Blocks.OfType<ReportTable>().Single(t => t.Headers[0] == "Asked for before").Rows.Select(r => r[^1]));
        });
    }

    /// <summary>The name of whom it goes back to was put right between the request and a change that was only about an order: the first asking is not told with the later name.</summary>
    [Fact]
    public async Task Terms_told_as_first_asked_for_name_whom_it_goes_back_to_as_they_were_named_then()
    {
        var coat = await ShelvedItemAsync(await RoomAsync());
        AsCommander();
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = await CreateNameAsync("Brooks", "Hannah") }, coat.Item);
        var (order, _) = await OrderAsync(CourtOrders.IncidentRecord, coat.Incident, CourtOrders.Remove);
        As(Custodian, RoleNames.EvidenceTechnician, Permissions.CourtOrderRead);
        var named = (await Send(new GetEvidenceDispositionQuery(asked.Id)))!.Terms.RecipientNameId;
        await Send(new ChangeDispositionRequestCommand(asked.Id, 1, GiveBack with { RecipientNameId = named, CourtOrderId = order, OrderDirectsDisposition = true }));
        await using (var db = CreateDb())
            await db.Set<EvidenceDispositionTermsVersion>().Where(t => t.EvidenceDispositionRequestId == asked.Id && t.Version == 2)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RecipientName, "Brooks-Lane, Hannah"));

        AsCommander();
        var paper = await PrintRequestAsync(asked.Id);
        Assert.Null(FieldOf(paper, "Terms changed"));
        Assert.Equal("Brooks, Hannah", FieldOf(paper, "Back to"));
    }

    [Fact]
    public async Task A_disposition_record_says_whom_an_item_went_back_to_and_whom_it_was_to_go_back_to_before_only_to_who_may_see_them()
    {
        var drop = await RoomAsync();
        AsCommander();
        var (named, meant) = (await CreateNameAsync("Brooks", "Hannah"), await CreateNameAsync("Okafor", "Chidi", new DateTime(Today().Year - 12, 1, 1)));
        var coat = await ShelvedItemAsync(drop);
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = named }, coat.Item);
        AsCommander();
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.EvidenceRecipient, asked.Id, named, meant, "Zebra: the owner was the neighbour"));
        await ProsecutorSignsAsync(asked.Id, 2, coat);
        AsCommander();
        await Send(new SignOffAsCaseOfficerCommand(asked.Id, 2, [coat.Item]));
        AsApprover();
        await Send(new DecideEvidenceDispositionCommand(asked.Id, 2, true, [coat.Item]));
        await GiveBackAsync(asked.Id, StolenCheck, new EvidencePartyReceipt("Theo Okafor"), version: 2, items: [coat]);

        AsCustodian();
        var paper = await PrintRequestAsync(asked.Id);
        Assert.Equal(("Okafor, Chidi (JUVENILE)", "Zebra: the owner was the neighbour"), (FieldOf(paper, "Back to"), FieldOf(paper, "Why whom it goes back to was corrected")));
        Assert.Contains("Back to: Brooks, Hannah", paper.Sections.Single(s => s.Code == "basis").Blocks.OfType<ReportTable>().Single().Rows.Single()[2]);
        var done = RowsOf(paper, "carried-out").Single()[2]!;
        foreach (var line in new[] { "Returned to: Okafor, Chidi (JUVENILE)", "Taken by: Theo Okafor", "Identification shown: Driver license", "Attested: it was checked against stolen property records" })
            Assert.Contains(line, done);
        Assert.EndsWith("Contains juvenile information.", paper.Header.Marking, StringComparison.Ordinal);

        // Someone who reads no names, and someone with no part in disposals: nobody is named, nor is any of what was typed told.
        foreach (var reader in new[] { RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.NameRead]).ToHashSet(), [Permissions.EvidenceRead, Permissions.RecordsPrint] })
        {
            ActAs(Reader, AgencyA);
            ActWith(reader);
            paper = await PrintRequestAsync(asked.Id);
            Assert.Equal(Unseen, FieldOf(paper, "Back to"));
            Assert.Contains($"Returned to: {Unseen}", RowsOf(paper, "carried-out").Single()[2]);
            foreach (var word in new[] { "Brooks", "Okafor", "Zebra" })
                Assert.DoesNotContain(word, Words(paper), StringComparison.OrdinalIgnoreCase);
            // Nor that there is somebody whose name is not told, for their age.
            Assert.False(paper.Header.ContainsJuvenile);
            Assert.DoesNotContain("juvenile", paper.Header.Marking, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A return that never happened is marked for whom it was to go to as they were when it was asked for, however long ago that is.</summary>
    [Fact]
    public async Task A_return_that_was_called_off_still_marks_a_juvenile_who_has_come_of_age_since()
    {
        var drop = await RoomAsync();
        AsCommander();
        var named = await CreateNameAsync("Okafor", "Chidi", new DateTime(Today().Year - 20, 1, 1));
        var asked = await AskAsync(Return, GiveBack with { RecipientNameId = named }, (await ShelvedItemAsync(drop)).Item);
        AsCommander();
        Assert.Equal("Okafor, Chidi", FieldOf(await PrintRequestAsync(asked.Id), "Back to"));

        await using (var db = CreateDb())
            await db.EvidenceDispositionRequests.Where(r => r.Id == asked.Id).SelectMany(r => r.TermsVersions).ExecuteUpdateAsync(s => s.SetProperty(t => t.RecordedAtUtc, DaysAgo(5 * 365)));
        await Send(new CancelEvidenceDispositionCommand(asked.Id, "Never came for it."));
        var paper = await PrintRequestAsync(asked.Id);
        Assert.Equal("Okafor, Chidi (JUVENILE)", FieldOf(paper, "Back to"));
        Assert.True(paper.Header.ContainsJuvenile);
    }

    [Fact]
    public async Task A_disposition_record_names_a_victim_by_the_pseudonym_to_everyone_wherever_the_name_was_typed()
    {
        var drop = await RoomAsync();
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
            var paper = await PrintRequestAsync(asked.Id);
            Assert.Equal("A.B. (pseudonym)", FieldOf(paper, "Back to"));
            Assert.Contains("Returned to: A.B. (pseudonym)", RowsOf(paper, "carried-out").Single()[2]);
            Assert.Contains($"Taken by: {Unseen}", RowsOf(paper, "carried-out").Single()[2]);
            Assert.DoesNotContain("Pseudovictim", Words(paper), StringComparison.OrdinalIgnoreCase);
            // Nor does the trail say that the paper showed the true name, whoever may see it on the page.
            await Send(new PrintEvidenceChainCommand(hat.Item));
            foreach (var print in new[] { nameof(PrintEvidenceDispositionCommand), nameof(PrintEvidenceChainCommand) })
                Assert.DoesNotContain(LastRowNames(print), s => s.RecordType == AuditSubjects.VictimPseudonym);
            Assert.Contains(paper.Sections[0].Blocks.OfType<ReportNote>(), n => n.Text.StartsWith(ConfigurationKeys.PseudonymPrintLine, StringComparison.Ordinal));
        }
    }

    /// <summary>One reason is typed for every item, so it may name a victim of the report of an item that the printing person is not told is there.</summary>
    [Fact]
    public async Task A_disposition_record_reads_what_was_typed_for_every_item_through_the_pseudonyms_of_all_their_reports()
    {
        var drop = await RoomAsync();
        var (seen, hers) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await PseudonymousVictimAsync(hers, "Pseudovictim", onTheReport: true);
        var asked = await AskAsync(EvidenceDispositionKind.Destroy, Incinerate with { Reason = "Alma Pseudovictim agreed." }, seen.Item, hers.Item);
        await RestrictAsync(hers.Incident);

        // The case officer of the one: the words are theirs to read, and the other item is not theirs to know of.
        await AnswersForAsync(seen.Incident, Detective);
        As(Detective, RoleNames.Officer);
        var paper = await PrintRequestAsync(asked.Id);
        Assert.Equal(seen.Tag, RowsOf(paper, "items").Single()[0]);
        // Not even by the pseudonym: there is nothing else to say that a report they may not see has such a victim.
        Assert.Equal("[Name withheld] agreed.", FieldOf(paper, "Reason"));
        foreach (var word in new[] { "Pseudovictim", "A.B.", hers.Tag, "All 2 items" })
            Assert.DoesNotContain(word, Words(paper), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Items of the request that are not in the printing person's sight", paper.NotIncluded);
        Assert.DoesNotContain(hers.Item, paper.AlsoNames.Select(s => s.RecordId!.Value));

        // To who may see her report, by the pseudonym.
        AsCommander();
        Assert.Equal("[A.B.] agreed.", FieldOf(await PrintRequestAsync(asked.Id), "Reason"));

        // A paper that names nobody by one does not say that somebody has one.
        var plain = await AskAsync(await ShelvedItemAsync(drop));
        AsCommander();
        Assert.Empty((await PrintRequestAsync(plain.Id)).Sections[0].Blocks.OfType<ReportNote>());
    }

    /// <summary>A citation's own screens show the true name, but no paper does: what lists the property may be a citation that a victim's report is linked to.</summary>
    [Fact]
    public async Task What_was_typed_of_an_item_on_a_citation_is_read_through_the_pseudonyms_of_the_incidents_it_is_linked_to()
    {
        var drop = await RoomAsync();
        var (listed, hers) = (await ShelvedItemAsync(drop), await ShelvedItemAsync(drop));
        await PseudonymousVictimAsync(hers, "Pseudovictim", onTheReport: true);
        var asked = await AskAsync(EvidenceDispositionKind.Destroy, Incinerate with { Reason = "Alma Pseudovictim agreed." }, listed.Item);
        AsCommander();
        await EntryAsync(InvolvementOwnerTypes.Citation, await CitationAsync(hers.Incident), listed.Property);

        Assert.Equal("[A.B.] agreed.", FieldOf(await PrintRequestAsync(asked.Id), "Reason"));
        Assert.DoesNotContain("Pseudovictim", Words(await Send(new PrintEvidenceChainCommand(listed.Item))), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An item its case officer signs for and may not see is on the paper as on the request's page: its tag and class, and not what it is.</summary>
    [Fact]
    public async Task A_case_officer_prints_an_item_they_only_sign_for_by_its_tag_with_when_it_went_and_not_how()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await AnswersForAsync(held.Incident, Detective);
        var asked = await AskAsync(held);
        As(Detective, RoleNames.Officer);
        await OfficerSignsAsync(asked.Id, held);
        await ProsecutorSignsAsync(asked.Id, held);
        AsApprover();
        await ApproveAsync(asked.Id, held);
        await DestroyAsync(asked.Id, held);

        // Their own evidence is all they see, and this is not.
        ActAs(Detective, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint }, new Dictionary<string, PermissionScope> { [Permissions.EvidenceRead] = PermissionScope.Own });
        Assert.Null(await Send(new GetEvidenceItemQuery(held.Item)));
        var paper = await PrintRequestAsync(asked.Id);
        var item = RowsOf(paper, "items").Single();
        Assert.Equal((held.Tag, Unseen, Unseen, "General evidence\nRetention class: General evidence", Unseen), (item[0], item[1], item[2], item[3], item[4]));
        Assert.EndsWith("NOT CONFIRMED by its witness: the item is not disposed of", item[5], StringComparison.Ordinal);
        var done = RowsOf(paper, "carried-out").Single();
        Assert.StartsWith("RECORDED, NOT CONFIRMED", done[2], StringComparison.Ordinal);
        Assert.EndsWith($"Particulars: {Unseen}", done[2], StringComparison.Ordinal);
        Assert.Equal("Tech Cole", done[4]);
    }

    [Fact]
    public async Task A_disposition_record_is_printed_only_by_who_may_print_and_read_it_and_nothing_is_logged_when_it_is_not()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        var asked = await AskAsync(held);
        async Task<int> OutputsAsync()
        {
            await using var db = CreateDb();
            return await db.RecordOutputs.CountAsync();
        }
        var before = await OutputsAsync();

        ActAs(UserB, AgencyB);
        ActWith(Everything);
        await AssertNotFoundAsync(() => PrintRequestAsync(asked.Id));
        AsCommander();
        await AssertNotFoundAsync(() => PrintRequestAsync(Guid.NewGuid()));
        foreach (var permission in new[] { Permissions.RecordsPrint, Permissions.EvidenceRead })
        {
            AsCommander(permission);
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => PrintRequestAsync(asked.Id));
        }
        // They may read it all, and print only what is their own.
        ActAs(Reader, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint }, new Dictionary<string, PermissionScope> { [Permissions.RecordsPrint] = PermissionScope.Own });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => PrintRequestAsync(asked.Id));
        AsCommander();
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => PrintRequestAsync(asked.Id, new string('x', RecordOutputs.RecipientMaxLength + 1)));
        Assert.Equal(before, await OutputsAsync());
        await PrintRequestAsync(asked.Id);
        Assert.Equal(before + 1, await OutputsAsync());
    }

    [Fact]
    public async Task A_disposition_record_withholds_a_vehicles_numbers_from_who_reads_no_vehicles()
    {
        var held = await ShelvedItemAsync(await RoomAsync());
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.IntakeCopy.TakenFromVehicle, true).SetProperty(i => i.IntakeCopy.Make, "Zorbo").SetProperty(i => i.IntakeCopy.Model, "Quicksilver")
            .SetProperty(i => i.IntakeCopy.SerialNumberState, PropertySerialStates.Known).SetProperty(i => i.IntakeCopy.SerialNumberAsMarked, "1ZVFT80N475211367"));
        var asked = await AskAsync(held);
        foreach (var reads in new[] { true, false })
        {
            AsCommander(reads ? [] : [Permissions.VehicleRead]);
            var paper = await PrintRequestAsync(asked.Id);
            foreach (var word in new[] { "Zorbo", "Quicksilver", "1ZVFT80N475211367" })
                Assert.Equal(reads, Words(paper).Contains(word, StringComparison.Ordinal));
            Assert.Equal(!reads, paper.NotIncluded.Contains("The make, model and numbers of a vehicle (no permission)"));
        }
    }

    [Fact]
    public async Task A_victims_vehicle_is_identified_on_no_paper_and_on_the_screen_only_to_who_may_see_the_name()
    {
        // The owner's ruling of 23 December 2026 (1.17): the vehicle's own page says whose it is.
        const string vin = "1ZVFT80N475211367";
        var held = await ShelvedItemAsync(await RoomAsync());
        await PseudonymousVictimAsync(held, "Pseudovictim", onTheReport: true);
        await SetAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On);
        await using (var db = CreateDb())
        {
            var vehicle = new Vehicle(JurisdictionId, AgencyA, new VehicleDetails { VinState = VehicleVinStates.Known, Vin = vin, ModelYear = 2007, MakeCode = "FORD", Model = "Mustang" }, DateTime.UtcNow.Date);
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync();
            await db.PropertyItems.Where(p => p.Id == held.Property).ExecuteUpdateAsync(s => s.SetProperty(p => p.VehicleId, vehicle.Id));
        }
        await AlterItemAsync(held.Item, s => s.SetProperty(i => i.IntakeCopy.TakenFromVehicle, true).SetProperty(i => i.IntakeCopy.Make, "Zorbo")
            .SetProperty(i => i.IntakeCopy.SerialNumberState, PropertySerialStates.Known).SetProperty(i => i.IntakeCopy.SerialNumberAsMarked, vin));
        AsCommander();
        var asked = await AskAsync(held);
        foreach (var holds in new[] { false, true })
        {
            AsCommander(holds ? [] : [Permissions.RecordsPseudonym]);
            var item = (await Send(new GetEvidenceItemQuery(held.Item)))!;
            Assert.Equal((!holds, holds ? held.Property : null, holds ? vin : null, "Zorbo"),
                (item.IntakeCopy.VictimVehicleWithheld, item.PropertyItemId, item.IntakeCopy.SerialNumberAsMarked, item.IntakeCopy.Make));
            Assert.Equal(!holds, item.IntakeCopy.SourceRecordNumber == 0);
            foreach (var paper in new[] { await PrintAsync(held), await PrintRequestAsync(asked.Id) })
            {
                Assert.DoesNotContain(vin, Words(paper), StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Zorbo", Words(paper));
                Assert.Contains(EvidencePrintRules.VictimVehicleNotIncluded, paper.NotIncluded);
            }
        }
    }

    [Fact]
    public async Task Neither_a_hold_nor_another_tag_ties_a_victims_vehicle_to_the_report_that_hides_it()
    {
        // Listed on two reports, only one of which hides it: whoever read both would know whose it is.
        const string vin = "1ZVFT80N475211367";
        var room = await RoomAsync();
        var (held, earlier) = (await ShelvedItemAsync(room), await ShelvedItemAsync(room));
        await PseudonymousVictimAsync(held, "Pseudovictim", onTheReport: true);
        await SetAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On);
        var elsewhere = await SecondReportAsync(held);
        async Task<EvidenceHoldDto> OpenAsync(Guid report)
        {
            await SetStatusAsync<Incident>(report, RecordStatus.Open);
            var hold = Assert.Single((await Send(new GetEvidenceHoldsQuery(held.Item)))!.Holds);
            await SetStatusAsync<Incident>(report, RecordStatus.Closed);
            return hold;
        }
        AsCommander([Permissions.RecordsPseudonym]);
        // Property like any other is told of whole.
        Assert.Equal((elsewhere, false), ((await OpenAsync(elsewhere)).OwnerId!.Value, (await OpenAsync(elsewhere)).OnUnseenReport));

        await using (var db = CreateDb())
        {
            var vehicle = new Vehicle(JurisdictionId, AgencyA, new VehicleDetails { VinState = VehicleVinStates.Known, Vin = vin, ModelYear = 2007, MakeCode = "FORD", Model = "Mustang" }, DateTime.UtcNow.Date);
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync();
            await db.PropertyItems.Where(p => p.Id == held.Property).ExecuteUpdateAsync(s => s.SetProperty(p => p.VehicleId, vehicle.Id));
        }
        await AlterItemAsync(earlier.Item, s => s.SetProperty(i => i.PropertyItemId, held.Property).SetProperty(i => i.Status, EvidenceStatus.Disposed));

        // Taken in from the report that hides it, then from the other one.
        foreach (var (own, other) in new[] { (held.Incident, elsewhere), (elsewhere, held.Incident) })
        {
            await AlterItemAsync(held.Item, s => s.SetProperty(i => i.OwnerId, own));
            AsCommander([Permissions.RecordsPseudonym]);
            var untold = await OpenAsync(other);
            Assert.Equal((EvidenceHoldReason.ReportOpen, null, null, true), (untold.Reason, untold.OwnerType, untold.OwnerId, untold.OnUnseenReport));
            Assert.Equal((Guid?)own, (await OpenAsync(own)).OwnerId);
            AsCommander();
            Assert.Equal((Guid?)other, (await OpenAsync(other)).OwnerId);
            var paper = await PrintAsync(held);
            Assert.Null(FieldOf(paper, "Same property under another tag"));
            Assert.DoesNotContain(earlier.Tag, Words(paper), StringComparison.Ordinal);
            Assert.DoesNotContain(earlier.Item, paper.AlsoNames.Select(s => s.RecordId!.Value));
            Assert.Contains("Any custody of the same property under another tag", paper.NotIncluded);
        }
    }
}

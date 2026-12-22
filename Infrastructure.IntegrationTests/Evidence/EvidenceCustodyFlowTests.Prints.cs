using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

// Labels and receipts (roadmap 1.11 PR 7a, D20 and D7): what each prints and to whom, one output of the log naming every item,
// location or hand-off, and a storage location's code fixed once a label, a custody event or a count names it.
public sealed partial class EvidenceCustodyFlowTests
{
    private async Task<List<RecordOutput>> OutputsAsync()
    {
        await using var db = CreateDb();
        return await db.RecordOutputs.AsNoTracking().Include(o => o.Subjects).OrderBy(o => o.Number).ToListAsync();
    }

    private async Task<string> IncidentNumberAsync(Guid item)
    {
        await using var db = CreateDb();
        var owner = await db.EvidenceItems.Where(i => i.Id == item).Select(i => i.OwnerId).SingleAsync();
        return (await db.Incidents.Where(i => i.Id == owner).Select(i => i.IncidentNum).SingleAsync())!;
    }

    private async Task<EvidenceLabelPrint> PrintLabelsAsync(Guid by, PrintEvidenceLabelsCommand command)
    {
        As(by);
        return await Send(command);
    }

    private async Task<Guid> HandedOffAsync(Guid by, RecordCustodyEventsCommand command) => (await ActAsync(by, command)).Items[0].EventId;

    private async Task<RecordReport> ReceiptAsync(Guid by, params (Guid Item, Guid Event)[] handOffs)
    {
        As(by);
        return await Send(new PrintEvidenceReceiptCommand(handOffs.Select(h => new EvidenceHandOffInput(h.Item, h.Event)).ToList()));
    }

    private static string? Field(RecordReport receipt, string label) =>
        receipt.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>().SelectMany(f => f.Fields).SingleOrDefault(f => f.Label == label)?.Value;

    private static IReadOnlyList<IReadOnlyList<string?>> Rows(RecordReport receipt) =>
        Assert.Single(receipt.Sections.SelectMany(s => s.Blocks).OfType<ReportTable>()).Rows;

    private static RecordCustodyEventsCommand ToLab(params Guid[] items) => On(EvidenceCustodyKind.CheckedOut, items) with
    {
        Party = new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst Kim", "L-55"), PurposeCode = "LaboratoryAnalysis", DueOn = DueOn,
        ExternalReference = "LAB-26-0042",
    };

    [Fact]
    public async Task Item_labels_print_once_each_in_the_order_named_as_one_output_that_names_them()
    {
        var locations = await SeedAsync();
        var first = await InStorageAsync(locations);
        var second = await InStorageAsync(locations);
        var secondTag = (await ItemOfAsync(second)).TagNumber;
        var firstTag = (await ItemOfAsync(first)).TagNumber;

        // By id and by a tag typed in lower case, the first item named twice.
        var print = await PrintLabelsAsync(Investigator, new PrintEvidenceLabelsCommand([second, first], [firstTag.ToLowerInvariant()]));

        Assert.Equal([secondTag, firstTag], print.Labels.Select(l => l.Text));
        Assert.Equal([secondTag, firstTag], print.Labels.Select(l => l.Barcode));
        Assert.Equal((EvidenceLabelSizes.Medium, EvidenceBarcodeSymbologies.Code128), (print.Size, print.Symbology));
        Assert.Equal([$"Incident {await IncidentNumberAsync(second)}, item 1", "General evidence"], print.Labels[0].Lines.Take(2));
        Assert.Matches(@"^Taken in \d{2}/\d{2}/\d{4}$", Assert.Single(print.Labels[0].Lines.Skip(2)));
        Assert.False(string.IsNullOrWhiteSpace(print.Labels[0].Agency));
        // The access row names the items and the reports the labels name.
        Assert.Equal([second, first, (await ItemOfAsync(second)).OwnerId, (await ItemOfAsync(first)).OwnerId], print.GetAuditSubjects().Select(s => s.RecordId!.Value));

        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.EvidenceLabels, 2, (Guid?)null, Investigator, print.OutputNumber),
            (output.OutputType, output.RowCount, output.SubjectId, output.ByUserId, output.DisplayNumber));
        Assert.Equal(new[] { first, second }.Order(), output.Subjects.Select(s => s.RecordId).Order());
        Assert.All(output.Subjects, s => Assert.Equal(RecordOutputSubject.EvidenceItem, s.RecordType));

        // The agency's stock and barcode.
        await SetAsync(ConfigurationKeys.EvidenceLabelSize, EvidenceLabelSizes.Sheet);
        await SetAsync(ConfigurationKeys.EvidenceBarcodeSymbology, EvidenceBarcodeSymbologies.QrCode);
        print = await PrintLabelsAsync(Tech, new PrintEvidenceLabelsCommand([first]));
        Assert.Equal((EvidenceLabelSizes.Sheet, EvidenceBarcodeSymbologies.QrCode), (print.Size, print.Symbology));
        Assert.Equal(first, (await OutputsAsync())[^1].SubjectId);
    }

    [Fact]
    public async Task A_label_names_the_report_only_to_a_printer_who_may_see_it_and_an_unseen_item_is_not_found()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var number = await IncidentNumberAsync(item);
        await RestrictAsync((await ItemOfAsync(item)).OwnerId);

        // The property room holds the item, not the report (D24): the label identifies the bag without it.
        var label = Assert.Single((await PrintLabelsAsync(Tech, new PrintEvidenceLabelsCommand([item]))).Labels);
        Assert.Equal(2, label.Lines.Count);
        Assert.Equal(item, Assert.Single((await PrintLabelsAsync(Tech, new PrintEvidenceLabelsCommand([item]))).GetAuditSubjects()).RecordId);
        Assert.DoesNotContain(number, string.Join(' ', label.Lines));

        // A detective neither on the report nor in the property room, an unknown tag and another agency's item read alike; nothing prints.
        var otherTag = await OtherAgencyItemTagAsync();
        foreach (var command in (PrintEvidenceLabelsCommand[])[new([item]), new([Guid.NewGuid()]), new(Tags: ["EV-2026-999999"]), new(Tags: [otherTag])])
            Assert.Equal(EvidenceItemRules.NotFoundMessage,
                (await Assert.ThrowsAsync<InvalidOperationException>(() => PrintLabelsAsync(Detective, command))).Message);
        Assert.Equal(2, (await OutputsAsync()).Count);
    }

    [Fact]
    public async Task A_label_says_the_day_the_item_was_taken_in_not_the_day_it_was_entered()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        var item = (await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]) with
        {
            OccurredAtUtc = new DateTime(2026, 11, 2, 3, 30, 0, DateTimeKind.Utc), Reason = "Entered from the paper form",
        }, Investigator)).Id;

        var label = Assert.Single((await PrintLabelsAsync(Tech, new PrintEvidenceLabelsCommand([item]))).Labels);
        Assert.Equal("Taken in 11/01/2026", label.Lines[^1]); // the evening before, in the agency's zone
    }

    [Fact]
    public async Task Labels_need_the_evidence_permission_and_print_no_further_than_the_print_permissions_scope()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);

        // Dispatch prints records, and holds nothing of evidence.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintLabelsAsync(Dispatcher, new PrintEvidenceLabelsCommand([item])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
        {
            As(Investigator);
            await Send(new PrintEvidenceLocationLabelsCommand([locations["MAIN-GEN"]]));
        });

        // records.print over one's own records only: a detective sees the item, and may print their own.
        var mine = (await TakeInAsync(Intake((await IncidentItemAsync()) is var (incident, entry) ? incident : default, entry, locations["MAIN-DROP"]), Detective)).Id;
        ActAs(Detective, AgencyA);
        ActWith(RolePermissions.For(RoleNames.Investigator), new Dictionary<string, PermissionScope> { [Permissions.RecordsPrint] = PermissionScope.Own });
        var tag = (await ItemOfAsync(item)).TagNumber;
        Assert.NotNull(await Send(new GetEvidenceItemQuery(item)));
        // The refusal's audit row names the items, though the request named one by its tag, which the row does not hold.
        var beyond = await Assert.ThrowsAsync<EvidencePrintScopeException>(() => Send(new PrintEvidenceLabelsCommand([mine], [tag])));
        Assert.Equal(new[] { mine, item }.Order(), beyond.GetAuditSubjects().Select(s => s.RecordId!.Value).Order());
        Assert.Empty(await OutputsAsync());
        Assert.Single((await Send(new PrintEvidenceLabelsCommand([mine]))).Labels);
    }

    // ---- Storage locations ----

    private async Task<string?> RecodeAsync(Guid location, string code)
    {
        AsAdmin();
        EvidenceStorageLocation now;
        await using (var db = CreateDb())
            now = await db.EvidenceStorageLocations.AsNoTracking().SingleAsync(l => l.Id == location);
        try
        {
            await Send(new UpdateEvidenceLocationCommand(location, code, now.Name, now.Kind, now.IsTemporary, now.Address, now.SortOrder, now.Version));
            return null;
        }
        catch (DomainException refused)
        {
            return refused.Code;
        }
    }

    [Fact]
    public async Task A_location_label_says_the_code_and_name_and_fixes_the_code()
    {
        var locations = await SeedAsync();
        // Unused, a code can still be put right.
        Assert.Null(await RecodeAsync(locations["MAIN-BULK"], "MAIN-BLK"));

        As(Tech);
        var print = await Send(new PrintEvidenceLocationLabelsCommand([locations["MAIN-BULK"], locations["MAIN-GEN"], locations["MAIN-BULK"]]));

        Assert.Equal([("MAIN-BLK", "LOC:MAIN-BLK"), ("MAIN-GEN", "LOC:MAIN-GEN")], print.Labels.Select(l => (l.Text, l.Barcode)));
        Assert.All(print.Labels, l => Assert.Single(l.Lines));
        Assert.All(print.Labels, l => Assert.Null(l.Agency));
        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.EvidenceLocationLabels, 2), (output.OutputType, output.RowCount));
        Assert.All(output.Subjects, s => Assert.Equal(RecordOutputSubject.EvidenceLocation, s.RecordType));

        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RecodeAsync(locations["MAIN-BULK"], "MAIN-BULK"));
        // The rest still changes, and its label still prints once it is inactive no more.
        Assert.Null(await RecodeAsync(locations["MAIN-BULK"], "main-blk"));
        AsAdmin();
        await Send(new DeactivateEvidenceLocationCommand(locations["MAIN-BULK"]));
        As(Tech);
        Assert.Equal("evidence-location.inactive", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new PrintEvidenceLocationLabelsCommand([locations["MAIN-GEN"], locations["MAIN-BULK"]])))).Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintEvidenceLocationLabelsCommand([locations["MAIN-GEN"], Guid.NewGuid()])));
        Assert.Single(await OutputsAsync());
    }

    [Fact]
    public async Task A_code_a_custody_event_or_a_count_recorded_is_fixed_and_so_is_every_code_above_it()
    {
        var locations = await SeedAsync();
        var main = await ParentOfAsync(locations["MAIN-GEN"]);
        await InStorageAsync(locations);

        // The item went through the drop locker onto the shelving, both beneath the main room.
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RecodeAsync(locations["MAIN-DROP"], "DROP-2"));
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RecodeAsync(locations["MAIN-GEN"], "GEN-2"));
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RecodeAsync(main, "MAIN-2"));
        // A code that only starts like a used one is not that one.
        Assert.Null(await RecodeAsync(locations["MAIN-BULK"], "MAIN-GE"));
        Assert.Null(await RecodeAsync(locations["MAIN-BULK"], "MAIN-BULK"));

        // A count names the location it counts, before anything is ever stored there.
        As(Tech);
        await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, locations["MAIN-BULK"]));
        Assert.Equal(EvidenceStorageLocation.CodeUsedCode, await RecodeAsync(locations["MAIN-BULK"], "BULK"));
    }

    private async Task<Guid> ParentOfAsync(Guid location)
    {
        await using var db = CreateDb();
        return (await db.EvidenceStorageLocations.Where(l => l.Id == location).Select(l => l.ParentId).SingleAsync())!.Value;
    }

    // ---- Receipts ----

    [Fact]
    public async Task A_receipt_prints_one_hand_off_of_a_batch_and_its_output_names_the_events()
    {
        var locations = await SeedAsync();
        var first = await InStorageAsync(locations);
        var second = await InStorageAsync(locations);
        var recorded = await ActAsync(Tech, ToLab(first, second));

        var handOffs = recorded.Items.Select(i => (i.ItemId, i.EventId)).ToArray();
        var receipt = await ReceiptAsync(Tech, handOffs);

        Assert.Equal(("Tech Cole, ", "Laboratory analysis", "01/15/2099", "LAB-26-0042", "2"),
            (Field(receipt, "From")![..11], Field(receipt, "Purpose"), Field(receipt, "Due back"), Field(receipt, "Receiver's reference"), Field(receipt, "Items")));
        Assert.Equal("Analyst Kim (L-55), Crime laboratory", Field(receipt, "To"));
        // Nothing tells the other side where in the property room it was kept.
        Assert.DoesNotContain("MAIN", string.Join(' ', receipt.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>().SelectMany(f => f.Fields).Select(f => f.Value)));
        var tags = new[] { (await ItemOfAsync(first)).TagNumber, (await ItemOfAsync(second)).TagNumber };
        Assert.Equal(tags, Rows(receipt).Select(r => r[0]));
        Assert.Equal([$"Incident {await IncidentNumberAsync(first)}, item 1", "General evidence", "1", "Paper bag", "S-100", null], Rows(receipt)[0].Skip(1));
        Assert.Equal(["Tech Cole", "Analyst Kim (L-55)"],
            Assert.Single(receipt.Sections.SelectMany(s => s.Blocks).OfType<ReportSignatures>()).Signatures.Select(s => s.Name));

        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.EvidenceReceipt, 2, receipt.Header.OutputNumber), (output.OutputType, output.RowCount, output.DisplayNumber));
        Assert.Equal(handOffs.Select(h => h.EventId).Order(), output.Subjects.Select(s => s.RecordId).Order());
        Assert.All(output.Subjects, s => Assert.Equal(RecordOutputSubject.EvidenceCustodyEvent, s.RecordType));

        // Another act, though the same day to the same laboratory, is another receipt.
        var third = await InStorageAsync(locations);
        var later = await HandedOffAsync(Tech2, ToLab(third));
        Assert.Equal("evidence.receipt.several", (await Assert.ThrowsAsync<DomainException>(() => ReceiptAsync(Tech, handOffs[0], (third, later)))).Code);
        Assert.Single(await OutputsAsync());
    }

    [Fact]
    public async Task A_typed_name_or_reference_writes_no_line_of_its_own_on_a_receipt()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var handOff = await HandedOffAsync(Tech, ToLab(item) with
        {
            Party = new EvidenceOutsidePartyInput("CrimeLaboratory", "Analyst\nKim\u202E\r\n\tSeal intact: yes", "L\n55"),
            ExternalReference = "LAB\u2028-1",
        });

        var receipt = await ReceiptAsync(Tech, (item, handOff));
        Assert.Equal("Analyst Kim Seal intact: yes (L 55), Crime laboratory", Field(receipt, "To"));
        Assert.Equal("LAB -1", Field(receipt, "Receiver's reference"));
        Assert.Equal("Analyst Kim Seal intact: yes (L 55)",
            Assert.Single(receipt.Sections.SelectMany(s => s.Blocks).OfType<ReportSignatures>()).Signatures[1].Name);
    }

    [Fact]
    public async Task Whoever_handed_an_item_over_prints_its_receipt_though_they_hold_it_no_more_and_a_colleague_does_not()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var toOfficer = await HandedOffAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with { UserId = Officer, PurposeCode = "InvestigationOrInterview", DueOn = DueOn });
        // Its receiver, before and after they confirm it: they are named in it, but only its holder prints.
        As(Officer);
        await Send(new ConfirmEvidenceActCommand(item, toOfficer));
        Assert.Equal("Officer Ortiz", Assert.Single((await ReceiptAsync(Officer, (item, toOfficer))).Sections.SelectMany(s => s.Blocks).OfType<ReportSignatures>()).Signatures[1].Name);

        var toClerk = await HandedOffAsync(Officer, On(EvidenceCustodyKind.HandedOver, item) with { Party = new EvidenceOutsidePartyInput("Court", "Clerk Boyd", null), DueOn = DueOn });
        // The officer reads their own evidence only, and this is no longer theirs.
        As(Officer);
        Assert.Null(await Send(new GetEvidenceItemQuery(item)));
        var receipt = await ReceiptAsync(Officer, (item, toClerk));
        Assert.StartsWith("Officer Ortiz", Field(receipt, "From"));
        Assert.Equal("Clerk Boyd, Court", Field(receipt, "To"));
        // The officer gave no purpose: the paper says none, not the checkout's.
        Assert.Null(Field(receipt, "Purpose"));
        // Only for the hand-off they recorded: not the one before it, now that they do not have the item.
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReceiptAsync(Officer, (item, toOfficer)));

        // A detective reads the item and neither gave it nor has it.
        As(Detective);
        Assert.NotNull(await Send(new GetEvidenceItemQuery(item)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ReceiptAsync(Detective, (item, toClerk)));

        // The report restricted since: the giver who may not see it now gets no receipt either (D24).
        await RestrictAsync((await ItemOfAsync(item)).OwnerId);
        Assert.Equal(EvidenceItemRules.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => ReceiptAsync(Officer, (item, toClerk)))).Message);
        // Custody prints it, without the report.
        Assert.Null(Rows(await ReceiptAsync(Tech, (item, toClerk)))[0][1]);
    }

    [Fact]
    public async Task A_receipt_prints_no_further_than_the_print_permissions_scope_save_for_whoever_handed_it_over()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var toLab = await HandedOffAsync(Tech, ToLab(item));
        async Task<RecordReport> WithOwnPrintsAsync(Guid by)
        {
            ActAs(by, AgencyA);
            ActWith(RolePermissions.For(RoleNames.EvidenceTechnician), new Dictionary<string, PermissionScope> { [Permissions.RecordsPrint] = PermissionScope.Own });
            return await Send(new PrintEvidenceReceiptCommand([new EvidenceHandOffInput(item, toLab)]));
        }

        // Another custodian reads the item, and prints their own records only.
        await Assert.ThrowsAsync<EvidencePrintScopeException>(() => WithOwnPrintsAsync(Tech2));
        Assert.Empty(await OutputsAsync());
        Assert.Equal("Analyst Kim (L-55), Crime laboratory", Field(await WithOwnPrintsAsync(Tech), "To"));
    }

    [Fact]
    public async Task A_withdrawn_hand_off_an_act_that_hands_nothing_over_and_another_items_event_have_no_receipt()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var other = await InStorageAsync(locations);
        var withdrawn = await HandedOffAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with { UserId = Investigator, PurposeCode = "InvestigationOrInterview", DueOn = DueOn });
        await ActAsync(Tech, On(EvidenceCustodyKind.Withdrawn, item));
        var moved = await HandedOffAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-BULK"] });

        async Task<string?> RefusalAsync(Guid of, Guid handOff) => (await Assert.ThrowsAsync<DomainException>(() => ReceiptAsync(Tech, (of, handOff)))).Code;
        Assert.Equal("evidence.receipt.withdrawn", await RefusalAsync(item, withdrawn));
        Assert.Equal("evidence.receipt.not-a-hand-off", await RefusalAsync(item, moved));
        Assert.Equal("evidence.event.unknown", await RefusalAsync(other, moved));
        Assert.Empty(await OutputsAsync());
    }
}

using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Evidence;

// What a completed count found on paper, the evidence list as a file, and the tags on an incident's own report (roadmap 1.11 PR 7b-2, D19 and
// "Prints, labels and receipts"). The disposition record is EvidenceHoldFlowTests'.
public sealed partial class EvidenceCustodyFlowTests
{
    private const string Unseen = "Not shown to the person who printed this";

    private async Task<string> TagAsync(Guid item) => (await ItemOfAsync(item)).TagNumber;

    private async Task<Guid> ReportOfAsync(Guid item) => (await ItemOfAsync(item)).OwnerId;

    /// <summary>A completed inventory of the whole room by the technician, who scanned each of these tags in a location.</summary>
    private async Task<Guid> CountedAsync(Dictionary<string, Guid> locations, params (string Tag, string In)[] scanned)
    {
        var room = await ParentOfAsync(locations["MAIN-GEN"]);
        As(Tech);
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, room));
        foreach (var (tag, code) in scanned)
            await Send(new RecordInventoryScansCommand(count.Id, locations[code], [tag]));
        await Send(new CompleteEvidenceInventoryCommand(count.Id));
        return count.Id;
    }

    // ---- The discrepancy report ----

    [Fact]
    public async Task A_discrepancy_report_lists_each_tag_by_what_the_count_found_and_where_the_system_had_it_then_and_has_it_now()
    {
        var locations = await SeedAsync();
        var (found, elsewhere, missing, unexpected, moved) = (await InStorageAsync(locations), await InStorageAsync(locations), await InStorageAsync(locations),
            await InStorageAsync(locations), await InStorageAsync(locations));
        await ActAsync(Tech, ToLab(unexpected));

        As(Tech);
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, await ParentOfAsync(locations["MAIN-GEN"]), WitnessUserId: Tech2));
        await Send(new RecordInventoryScansCommand(count.Id, locations["MAIN-GEN"], [await TagAsync(found), await TagAsync(unexpected), "NOT-OURS-7"]));
        await Send(new RecordInventoryScansCommand(count.Id, locations["MAIN-BULK"], [await TagAsync(elsewhere)]));
        await ActAsync(Tech, ToLab(moved));
        As(Tech);
        const string notYet = "evidence-inventory.not-completed";
        Assert.Equal(notYet, (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintEvidenceInventoryCommand(count.Id)))).Code);
        await Send(new CompleteEvidenceInventoryCommand(count.Id));
        // What was missing is looked for after the count, and the paper tells both.
        await ActAsync(Tech, On(EvidenceCustodyKind.ReportedMissing, missing) with { Reason = "Not on the shelf at the count" });
        await ActAsync(Sergeant, On(EvidenceCustodyKind.MissingConfirmed, missing));

        As(Tech);
        var paper = await Send(new PrintEvidenceInventoryCommand(count.Id, "The city auditor"));
        Assert.Equal(("Evidence discrepancy report", $"Evidence inventory {count.RecordNumber}", "The city auditor"), (paper.Title, paper.RecordLabel, paper.Header.Recipient));
        Assert.Equal(("Tech Cole", "Tech Diaz, as named when it was opened"), (Field(paper, "Conducted by"), Field(paper, "Witness")));
        Assert.Equal(["4", "1", "4", "1", "1", "1", "1", "1"], new[]
        {
            "Items the system had there", "Found in their place", "Discrepancies", "Not found", "Found elsewhere", "Found unexpectedly", "Tags not the agency's", "Moved during the count",
        }.Select(l => Field(paper, l)));
        var (shelf, bulk) = (RowsOf(paper, "found").Single()[0]!, RowsOf(paper, "elsewhere").Single()[3]!);
        Assert.EndsWith("General shelving", shelf, StringComparison.Ordinal);
        Assert.NotEqual(shelf, bulk);

        Assert.Equal([await TagAsync(missing), "General evidence", shelf, "Missing"], RowsOf(paper, "missing").Single());
        var other = RowsOf(paper, "elsewhere").Single();
        Assert.Equal((await TagAsync(elsewhere), shelf, shelf), (other[0], other[2], other[5]));
        Assert.EndsWith(", Tech Cole", other[4], StringComparison.Ordinal);
        var surprise = RowsOf(paper, "unexpected").Single();
        Assert.Equal((await TagAsync(unexpected), "Checked out", shelf, "Checked out"), (surprise[0], surprise[2], surprise[3], surprise[5]));
        Assert.Equal(("NOT-OURS-7", shelf), (RowsOf(paper, "unknown").Single()[0], RowsOf(paper, "unknown").Single()[1]));
        Assert.Equal([await TagAsync(moved), "General evidence", "Checked out", "Checked out"], RowsOf(paper, "moved").Single());
        Assert.Equal([shelf, "1", await TagAsync(found)], RowsOf(paper, "found").Single());

        // The trail finds it under the count and every item on it, as it finds the count's page.
        Assert.Equal(new[] { elsewhere, missing, unexpected, moved, found }.ToHashSet(), paper.AlsoNames.Select(s => s.RecordId!.Value).ToHashSet());
        var output = (await OutputsAsync())[^1];
        Assert.Equal((RecordOutputs.EvidenceDiscrepancies, (Guid?)count.Id, (long?)count.RecordNumber, "The city auditor"), (output.OutputType, output.SubjectId, output.SubjectRecordNumber, output.Recipient));

        // One called off found nothing, and is not printed as if it had.
        As(Tech);
        var cancelled = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, locations["MAIN-GEN"]));
        await Send(new CancelEvidenceInventoryCommand(cancelled.Id, "Opened by mistake"));
        var printed = (await OutputsAsync()).Count;
        Assert.Equal(notYet, (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintEvidenceInventoryCommand(cancelled.Id)))).Code);
        Assert.Equal(printed, (await OutputsAsync()).Count);
    }

    [Fact]
    public async Task A_discrepancy_report_shows_an_item_out_of_sight_by_its_tag_and_an_audit_only_to_an_auditor()
    {
        var locations = await SeedAsync();
        var (open, secret) = (await InStorageAsync(locations), await InStorageAsync(locations));
        var count = await CountedAsync(locations);
        await RestrictAsync(await ReportOfAsync(secret));

        // Whoever reads the whole agency's evidence reads its inventories; an item of a restricted report is a tag to them, as on the count's page.
        ActAs(Officer, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint });
        var paper = await Send(new PrintEvidenceInventoryCommand(count));
        var rows = RowsOf(paper, "missing").ToDictionary(r => r[0]!, r => r);
        Assert.Equal([await TagAsync(secret), Unseen, Unseen, Unseen], rows[await TagAsync(secret)]);
        Assert.Equal("General evidence", rows[await TagAsync(open)][1]);
        Assert.Equal([open], paper.AlsoNames.Select(s => s.RecordId!.Value));

        // They print only what is their own: this is not.
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint }, new Dictionary<string, PermissionScope> { [Permissions.RecordsPrint] = PermissionScope.Own });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new PrintEvidenceInventoryCommand(count)));

        // An audit, by somebody with no part in the room.
        var auditor = new HashSet<string> { Permissions.EvidenceRead, Permissions.EvidenceAudit, Permissions.RecordsPrint };
        ActAs(Dispatcher, AgencyA);
        ActWith(auditor);
        var audit = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Audit, locations["MAIN-GEN"]));
        await Send(new CompleteEvidenceInventoryCommand(audit.Id));
        Assert.Equal($"Evidence audit {audit.RecordNumber}", (await Send(new PrintEvidenceInventoryCommand(audit.Id))).RecordLabel);
        var printed = (await OutputsAsync()).Count;
        As(Tech);
        Assert.EndsWith(" not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintEvidenceInventoryCommand(audit.Id)))).Message, StringComparison.Ordinal);
        ActAs(UserB, AgencyB);
        ActWith(auditor);
        Assert.EndsWith(" not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintEvidenceInventoryCommand(audit.Id)))).Message, StringComparison.Ordinal);
        foreach (var permission in auditor.Except([Permissions.EvidenceAudit]))
        {
            ActAs(Dispatcher, AgencyA);
            ActWith(auditor.Except([permission]).ToHashSet());
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new PrintEvidenceInventoryCommand(audit.Id)));
        }
        Assert.Equal(printed, (await OutputsAsync()).Count);
    }

    /// <summary>A count of more tags than are read at once, in a location with more than a row holds: each is printed once.</summary>
    [Fact]
    public async Task A_discrepancy_report_prints_every_tag_of_a_large_count_once()
    {
        var locations = await SeedAsync();
        var tags = Enumerable.Range(1, 2_100).Select(n => $"FULL-{n:D5}").ToList();
        As(Tech);
        var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, await ParentOfAsync(locations["MAIN-GEN"])));
        foreach (var batch in tags.Chunk(200))
            await Send(new RecordInventoryScansCommand(count.Id, locations["MAIN-GEN"], batch));
        await Send(new CompleteEvidenceInventoryCommand(count.Id));
        // As if the first of them were the agency's, found in place: taking each in would be minutes.
        const int found = 1_500;
        await using (var db = CreateDb())
            Assert.Equal(found, await db.EvidenceInventoryLines.Where(l => l.EvidenceInventoryId == count.Id && l.Sequence <= found)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.Result, EvidenceInventoryResult.Found)));

        As(Tech);
        var paper = await Send(new PrintEvidenceInventoryCommand(count.Id));
        var rows = RowsOf(paper, "found");
        Assert.Equal(tags.Take(found), rows.SelectMany(r => r[2]!.Split(", ")));
        Assert.Equal(("1500", null), (rows[0][1], rows[1][1]));
        Assert.All(rows.Skip(1), r => Assert.EndsWith(" (continued)", r[0], StringComparison.Ordinal));
        Assert.Equal(tags.Skip(found), RowsOf(paper, "unknown").Select(r => r[0]!));
        Assert.Equal(("1500", "600"), (Field(paper, "Found in their place"), Field(paper, "Tags not the agency's")));
        Assert.Empty(paper.AlsoNames);
    }

    // ---- The evidence list as a file ----

    private static string[] LinesOf(CsvExport export) => Encoding.UTF8.GetString(export.Content, 3, export.Content.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The technician, with the export permission their role does not hold.</summary>
    private void AsExporter(params string[] without)
    {
        ActAs(Tech, AgencyA);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Append(Permissions.RecordsExport).Except(without).ToHashSet());
    }

    [Fact]
    public async Task The_evidence_list_is_exported_with_the_lists_columns_and_rows_and_names_no_report_and_nobody_outside()
    {
        var locations = await SeedAsync();
        var (shelved, lab, gone) = (await InStorageAsync(locations), await InStorageAsync(locations), await InStorageAsync(locations));
        await ActAsync(Tech, ToLab(lab));
        await ActAsync(Tech, On(EvidenceCustodyKind.ReportedMissing, gone) with { Reason = "Not on the shelf at the count" });
        await ActAsync(Sergeant, On(EvidenceCustodyKind.MissingConfirmed, gone));

        AsExporter();
        var query = new GetEvidenceItemsPageQuery(SortField: EvidenceListSortFields.Tag, SortDescending: false);
        var listed = await Send(query);
        var export = await Send(new ExportEvidenceListCommand(query with { PageSize = 1, PageNumber = 2 }));
        Assert.Equal(listed.Items.Select(i => i.Id), export.Records.Select(r => r.Id));
        var lines = LinesOf(export);
        Assert.Equal("Tag,Status,Category,Held as,Where,Intake recorded,Due back", lines[0]);
        Assert.Matches($@"^{await TagAsync(shelved)},In storage,General evidence,Evidence,[^,]*General shelving,\d{{4}}-\d\d-\d\d \d\d:\d\d,$", lines[1]);
        Assert.Matches($@"^{await TagAsync(lab)},Checked out,General evidence,Evidence,Out to Crime laboratory,\d{{4}}-\d\d-\d\d \d\d:\d\d,\d{{4}}-\d\d-\d\d$", lines[2]);
        Assert.StartsWith($"{await TagAsync(gone)},Missing,General evidence,Evidence,Missing,", lines[3], StringComparison.Ordinal);
        Assert.Contains($"Output {export.OutputNumber}.", lines[^1]);
        Assert.StartsWith("evidence-", export.FileName, StringComparison.Ordinal);
        var text = string.Join("\n", lines);
        foreach (var word in new[] { "Analyst", await IncidentNumberAsync(shelved), (await ReportOfAsync(shelved)).ToString() })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        var output = (await OutputsAsync())[^1];
        Assert.Equal((RecordOutputs.EvidenceList, RecordOutputs.Csv, (int?)3), (output.OutputType, output.Format, output.RowCount));
        Assert.Contains("sorted by", output.FilterDescription, StringComparison.OrdinalIgnoreCase);

        // The filter is the list's, and it is logged in words: what is filtered by a report or a location does not say which.
        AsExporter();
        export = await Send(new ExportEvidenceListCommand(query with { Status = EvidenceStatus.InStorage, LocationId = locations["MAIN-GEN"], OwnerType = InvolvementOwnerTypes.Incident, OwnerId = await ReportOfAsync(shelved) }));
        Assert.Equal([shelved], export.Records.Select(r => r.Id));
        var said = (await OutputsAsync())[^1].FilterDescription!;
        Assert.Contains("In storage", said);
        Assert.DoesNotContain((await ReportOfAsync(shelved)).ToString(), said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(locations["MAIN-GEN"].ToString(), said, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_evidence_list_is_exported_only_as_far_as_the_exporting_person_sees_it()
    {
        var locations = await SeedAsync();
        var (open, secret) = (await InStorageAsync(locations), await InStorageAsync(locations));
        await RestrictAsync(await ReportOfAsync(secret));

        // Custody shows an item without its restricted report; a reader without custody has it on no list and in no file.
        AsExporter();
        Assert.Equal(new[] { open, secret }.ToHashSet(), (await Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery()))).Records.Select(r => r.Id).ToHashSet());
        ActAs(Officer, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsExport });
        Assert.Equal([open], (await Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery()))).Records.Select(r => r.Id));

        var written = (await OutputsAsync()).Count(o => o.OutputType == RecordOutputs.EvidenceList);
        foreach (var permission in new[] { Permissions.RecordsExport, Permissions.EvidenceRead })
        {
            AsExporter(permission);
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery())));
        }
        Assert.Equal(written, (await OutputsAsync()).Count(o => o.OutputType == RecordOutputs.EvidenceList));
    }

    [Fact]
    public async Task An_evidence_export_over_the_agencys_cap_is_refused_and_the_refusal_logged()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        await SetAsync(ConfigurationKeys.ExportMaxRows, "100");
        await using (var db = CreateDb())
        {
            // A hundred copies of an item that left, so that they may be of one property item: an intake for each would take minutes.
            await db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.Disposed));
            var columns = await db.Database.SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('EvidenceItems')").ToListAsync();
            var copied = columns.Select(c => c switch { "Id" => "upper(substr(\"Id\", 1, 24) || printf('%012d', n))", "TagNumber" => "'COPY-' || n", _ => $"\"{c}\"" });
            var sql = $"WITH RECURSIVE copies(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM copies WHERE n < 100) INSERT INTO \"EvidenceItems\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) "
                + $"SELECT {string.Join(", ", copied)} FROM \"EvidenceItems\", copies";
            Assert.Equal(100, await db.Database.ExecuteSqlRawAsync(sql));
        }

        AsExporter();
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Send(new ExportEvidenceListCommand(new GetEvidenceItemsPageQuery())));
        Assert.Contains("more than the 100", refused.Message);
        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.EvidenceList, RecordOutputs.Refused), (output.OutputType, output.Outcome));
    }

    // ---- The tags on the incident's report ----

    private static ReportTable PropertyOf(RecordReport report) => report.Sections.Single(s => s.Code == PrintSections.Property).Blocks.OfType<ReportTable>().Single();

    [Fact]
    public async Task The_incident_print_names_the_tag_and_status_of_each_item_in_evidence_that_the_printing_person_may_see()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var incident = await ReportOfAsync(item);
        await EntryAsync(InvolvementOwnerTypes.Incident, incident, await ItemAsync());

        As(Tech);
        var report = await Send(new PrintIncidentReportCommand(incident));
        var table = PropertyOf(report);
        Assert.Equal(["Item", "Description", "Role", "Serial number", "Quantity", "Value", "Evidence"], table.Headers);
        Assert.Equal([$"{await TagAsync(item)}, in storage", ""], table.Rows.Select(r => r[6] ?? ""));
        var note = Assert.Single(report.Sections.Single(s => s.Code == PrintSections.Property).Blocks.OfType<ReportNote>()).Text;
        Assert.Contains("that the printing person may see", note);
        Assert.Contains(item, report.AlsoNames.Select(s => s.RecordId!.Value));

        // Nothing says that there is evidence to who reads none: neither an empty column nor a line of what is left out.
        void AssertSaysNothing(RecordReport plain)
        {
            Assert.Equal(["Item", "Description", "Role", "Serial number", "Quantity", "Value"], PropertyOf(plain).Headers);
            Assert.Empty(plain.Sections.Single(s => s.Code == PrintSections.Property).Blocks.OfType<ReportNote>());
            Assert.DoesNotContain(plain.NotIncluded, n => n.Contains("vidence", StringComparison.Ordinal));
            Assert.Empty(plain.AlsoNames);
        }
        ActAs(Tech, AgencyA);
        ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.EvidenceRead]).ToHashSet());
        AssertSaysNothing(await Send(new PrintIncidentReportCommand(incident)));
        // Nor to one whose evidence is only what they took in themselves.
        ActAs(Detective, AgencyA);
        var held = RolePermissions.For(RoleNames.Investigator);
        ActWith(held, new Dictionary<string, PermissionScope> { [Permissions.EvidenceRead] = PermissionScope.Own });
        AssertSaysNothing(await Send(new PrintIncidentReportCommand(incident)));
        // Nor of what another agency has.
        await AtTheConsoleAsync(db => db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.AgencyId, AgencyB)));
        As(Tech);
        AssertSaysNothing(await Send(new PrintIncidentReportCommand(incident)));
    }

    /// <summary>An item recorded twice on the report, in two roles, has its tag on both rows; its status is the one it has when the report is printed.</summary>
    [Fact]
    public async Task The_incident_print_says_where_an_item_stands_as_it_is_printed_on_every_row_of_the_item()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var evidence = await ItemOfAsync(item);
        await EntryAsync(InvolvementOwnerTypes.Incident, evidence.OwnerId, evidence.PropertyItemId, Modules.Records.Domain.Common.Nibrs.NibrsCodes.LossRecovered);
        await ActAsync(Tech, ToLab(item));

        As(Tech);
        var table = PropertyOf(await Send(new PrintIncidentReportCommand(evidence.OwnerId, Sections: [PrintSections.Property])));
        Assert.Equal(2, table.Rows.Count);
        Assert.All(table.Rows, r => Assert.Equal($"{evidence.TagNumber}, checked out", r[6]));
    }
}

using System.Net;
using System.Text;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

// Labels, receipts, the chain of custody and the list as CSV over HTTP (roadmap 1.11 PRs 7a and 7b, D7, D20 and D21): each a logged attachment, refused with nothing
// logged. The prints' 401s, the antiforgery token and the module's switch are with every other item route's.
public sealed partial class EvidenceItemApiTests
{
    [Fact]
    public async Task Labels_and_a_receipt_are_logged_pdfs_whose_access_rows_name_what_was_printed()
    {
        using var agency = await NewAgencyAsync();
        var id = await AcceptedAsync(agency);
        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        var (tag, report) = (item.GetProperty("tagNumber").GetString()!, item.GetProperty("ownerId").GetGuid());

        var labels = await PdfAsync(await agency.Tech.PostAsync("/api/v1/evidence/labels", new { tags = new[] { tag } }));
        Assert.Contains(tag, labels);
        Assert.Contains("General evidence", labels);
        // Named by tag alone: the row names the item it printed, and the report its label names.
        Assert.Equal(new HashSet<Guid?> { id, report }, await NamedAsync(agency.TechAccount, "PrintEvidenceLabelsCommand"));

        Assert.Contains("MAIN-GEN", await PdfAsync(await agency.Tech.PostAsync("/api/v1/evidence-locations/labels",
            new { locationIds = new[] { agency.Shelving, agency.DropLocker } })));
        Assert.Equal(new HashSet<Guid?> { agency.Shelving, agency.DropLocker }, await NamedAsync(agency.TechAccount, "PrintEvidenceLocationLabelsCommand"));
        var shelving = (await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
            .Single(l => l.GetProperty("id").GetGuid() == agency.Shelving);
        var recode = await Problem.ReadAsync(await agency.Tech.PutAsync($"/api/v1/evidence-locations/{agency.Shelving}", new
        {
            code = "SHELF-9", name = "Shelving", kind = shelving.GetProperty("kind"), isTemporary = false, sortOrder = 0,
            expectedVersion = shelving.GetProperty("version").GetInt64(),
        }), (HttpStatusCode)422);
        Assert.Equal("evidence-location.code-used", Problem.Code(recode));

        var out1 = await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events", new
        {
            kind = "CheckedOut", itemIds = new[] { id }, party = new { partyCode = "CrimeLaboratory", personName = "Analyst Kim", personNumber = "L-55" },
            purposeCode = "LaboratoryAnalysis", dueOn = DueOn, externalReference = "LAB-26-0042",
        }));
        var eventId = Assert.Single(out1.GetProperty("items").EnumerateArray()).GetProperty("eventId").GetGuid();
        var receipt = await PdfAsync(await agency.Tech.PostAsync("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = id, eventId } } }));
        foreach (var words in (string[])["Evidence hand-off receipt", tag, "Analyst Kim (L-55)", "Crime laboratory", "Laboratory analysis", "LAB-26-0042",
                     "Released by", "Received by", "Page 1 of 1"])
            Assert.Contains(words, receipt);
        Assert.DoesNotContain("MAIN-GEN", receipt);
        Assert.Equal(new HashSet<Guid?> { id, report }, await NamedAsync(agency.TechAccount, "PrintEvidenceReceiptCommand"));

        foreach (var type in (string[])[RecordOutputs.EvidenceLabels, RecordOutputs.EvidenceLocationLabels, RecordOutputs.EvidenceReceipt])
            Assert.Equal(1, await host.RecordOutputCountAsync(agency.Id, type));
    }

    [Fact]
    public async Task A_chain_of_custody_is_a_logged_pdf_checked_against_the_audit_trail_the_host_keeps()
    {
        using var agency = await NewAgencyAsync();
        var id = await AcceptedAsync(agency);
        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        var (tag, report) = (item.GetProperty("tagNumber").GetString()!, item.GetProperty("ownerId").GetGuid());

        // For the prosecutor, and with no body at all.
        var chain = await PdfAsync(await agency.Tech.PostAsync($"/api/v1/evidence/{id}/print", new { recipient = "Example County District Attorney" }));
        foreach (var words in (string[])["Chain of custody", tag, "Verified against the audit trail", "each of the 2 entries below agreed", "Accepted into storage",
                     "Fixed at acceptance", "MAIN-GEN", "Example County District Attorney", "(UTC-0", "Page 1 of"])
            Assert.Contains(words, chain);
        Assert.Equal(new HashSet<Guid?> { id, report }, await NamedAsync(agency.TechAccount, "PrintEvidenceChainCommand"));
        Assert.Contains(tag, await PdfAsync(await agency.Tech.PostAsync($"/api/v1/evidence/{id}/print")));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency.Id, RecordOutputs.EvidenceChain));
    }

    [Fact]
    public async Task A_print_without_its_permissions_is_403_and_of_what_the_caller_cannot_see_404_with_nothing_logged()
    {
        using var agency = await NewAgencyAsync();
        var (id, _, eventId) = await TakeInAsync(agency);
        using var theirs = await NewAgencyAsync();
        var (theirId, _, theirEvent) = await TakeInAsync(theirs);

        // An evidence technician whose role the agency stripped of printing, and a commander, who prints records and reads
        // evidence but neither takes it in nor keeps it.
        await host.SetAgencyRolePermissionsAsync(agency.Id, RoleNames.Records, [Permissions.EvidenceRead, Permissions.EvidenceIntake, Permissions.EvidenceCustody, Permissions.EvidenceManage]);
        using var noPrint = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency.Id));
        using var commander = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Command, agency.Id));
        foreach (var client in new[] { noPrint, commander })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/evidence/labels", new { itemIds = new[] { id } })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/evidence-locations/labels", new { locationIds = new[] { agency.Shelving } })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = id, eventId } } })).StatusCode);
        }
        // The chain is for whoever prints and reads evidence: the commander, and not a dispatcher, who prints records.
        using var dispatcher = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency.Id));
        foreach (var client in new[] { noPrint, dispatcher })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/evidence/{id}/print")).StatusCode);

        foreach (var response in new[]
                 {
                     await agency.Tech.PostAsync("/api/v1/evidence/labels", new { itemIds = new[] { id, theirId } }),
                     await agency.Tech.PostAsync("/api/v1/evidence/labels", new { tags = new[] { "EV-1999-999999" } }),
                     await agency.Tech.PostAsync("/api/v1/evidence-locations/labels", new { locationIds = new[] { agency.Shelving, theirs.Shelving } }),
                     await agency.Tech.PostAsync("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = theirId, eventId = theirEvent } } }),
                     await agency.Tech.PostAsync($"/api/v1/evidence/{theirId}/print"),
                     await agency.Tech.PostAsync($"/api/v1/evidence/{Guid.NewGuid()}/print"),
                 })
            Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(response, HttpStatusCode.NotFound)));

        // Nothing named, too many, or an item named twice is a 400; an act that hands nothing over a 422.
        foreach (var (path, body) in new (string, object)[]
                 {
                     ("/api/v1/evidence/labels", new { }),
                     ("/api/v1/evidence/labels", new { itemIds = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray() }),
                     ("/api/v1/evidence/labels", new { tags = new[] { "not a tag" } }),
                     ("/api/v1/evidence-locations/labels", new { }),
                     ("/api/v1/evidence/receipts", new { }),
                     ("/api/v1/evidence/receipts", new { handOffs = new object?[] { null } }),
                     ("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = id, eventId }, new { itemId = id, eventId = Guid.NewGuid() } } }),
                     ($"/api/v1/evidence/{id}/print", new { recipient = new string('x', RecordOutputs.RecipientMaxLength + 1) }),
                 })
            Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await agency.Tech.PostAsync(path, body), HttpStatusCode.BadRequest)));
        Assert.Equal("evidence.receipt.not-a-hand-off", Problem.Code(await Problem.ReadAsync(
            await agency.Tech.PostAsync("/api/v1/evidence/receipts", new { handOffs = new[] { new { itemId = id, eventId } } }), (HttpStatusCode)422)));

        foreach (var type in (string[])[RecordOutputs.EvidenceLabels, RecordOutputs.EvidenceLocationLabels, RecordOutputs.EvidenceReceipt, RecordOutputs.EvidenceChain])
            Assert.Equal(0, await host.RecordOutputCountAsync(agency.Id, type));
    }

    /// <summary>The list as a file: for a role that exports, which an evidence technician's does not by default.</summary>
    [Fact]
    public async Task The_evidence_list_is_a_logged_csv_of_what_the_body_filters_for_who_may_export()
    {
        const string route = "/api/v1/evidence/export";
        using var agency = await NewAgencyAsync();
        var shelved = (await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{await AcceptedAsync(agency)}"))).GetProperty("tagNumber").GetString()!;
        var (_, submitted, _) = await TakeInAsync(agency);
        var account = await host.CreateUserAsync(RoleNames.Supervisor, agency.Id);
        using var supervisor = await host.SignedInAsync(account);

        async Task<string[]> LinesAsync(object? body)
        {
            var response = await supervisor.PostAsync(route, body);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Assert.Equal(("text/csv", "attachment"), (response.Content.Headers.ContentType?.MediaType, response.Content.Headers.ContentDisposition?.DispositionType));
            Assert.Matches(@"^evidence-.*\.csv$", response.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync()).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        }
        var all = await LinesAsync(null);
        Assert.Equal("Tag,Status,Category,Held as,Where,Intake recorded,Due back", all[0]);
        Assert.Equal([shelved, submitted], all.Skip(1).Take(2).Select(l => l.Split(',')[0]).Order(StringComparer.Ordinal));
        // Its enumerations are strings, as the list's are, and its page is ignored.
        var some = await LinesAsync(new { status = "InStorage", custodyReason = "Evidence", locationId = agency.Shelving, sort = "tag", descending = false, page = 9, pageSize = 1 });
        Assert.StartsWith($"{shelved},In storage,", some[1], StringComparison.Ordinal);
        Assert.DoesNotContain(submitted, string.Join('\n', some), StringComparison.Ordinal);
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "ExportEvidenceListCommand");
        Assert.Equal(2, await host.RecordOutputCountAsync(agency.Id, RecordOutputs.EvidenceList));

        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(await supervisor.PostAsync(route, new { sort = "report" }), HttpStatusCode.BadRequest)));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await supervisor.SendAsync(HttpMethod.Post, route, new { }, withToken: false), HttpStatusCode.BadRequest)));
        using var nobody = host.NewClient();
        Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(await nobody.PostAsync(route), HttpStatusCode.Unauthorized)));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await agency.Tech.PostAsync(route), HttpStatusCode.Forbidden)));
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency.Id));
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Evidence}", new { enabled = false, expectedVersion = 0 })).StatusCode);
        Assert.Equal("module-switched-off", Problem.Code(await Problem.ReadAsync(await supervisor.PostAsync(route), HttpStatusCode.Forbidden)));
        Assert.Equal(2, await host.RecordOutputCountAsync(agency.Id, RecordOutputs.EvidenceList));
    }
}

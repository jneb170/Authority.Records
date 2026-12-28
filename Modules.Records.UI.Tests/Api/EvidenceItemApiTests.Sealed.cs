using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

// An item from a report a court sealed, over HTTP (roadmap 1.20; Documents/rulings/1.20.md, 23 December 2026): what the property room is sent of it, what it may do, and
// what an auditor reads of either.
public sealed partial class EvidenceItemApiTests
{
    private static readonly string[] TagAndShelf = ["id", "locationId", "locationPath", "tagNumber", "tagOnly"];

    /// <summary>The names of the fields that say anything: neither null, false, nor an empty list.</summary>
    private static string[] Told(JsonElement json) => json.EnumerateObject()
        .Where(p => p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False) && !(p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0))
        .Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Of_a_sealed_reports_item_the_property_room_is_sent_the_tag_and_the_shelf_and_an_auditor_reads_that_a_sealed_record_was_touched()
    {
        using var agency = await NewAgencyAsync();
        var id = await AcceptedAsync(agency);
        var whole = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        var (tag, report) = (whole.GetProperty("tagNumber").GetString()!, whole.GetProperty("ownerId").GetGuid());
        Assert.False(whole.GetProperty("tagOnly").GetBoolean());
        await host.RestrictRecordAsync(report, RestrictableRecordTypes.Incident, agency.Id, RecordRestrictions.Sealed, removeGrants: false);

        // Whoever took it in is told nothing of it any more; the property room, that it is on the shelf.
        await Problem.ReadAsync(await agency.Investigator.GetAsync($"/api/v1/evidence/{id}"), HttpStatusCode.NotFound);
        var item = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}"));
        Assert.Equal(TagAndShelf, Told(item));
        Assert.Equal((tag, agency.Shelving), (item.GetProperty("tagNumber").GetString(), item.GetProperty("locationId").GetGuid()));
        Assert.Equal(TagAndShelf, Told(await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/by-tag/{tag}"))));
        Assert.Equal(TagAndShelf, Told(Assert.Single((await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence"))).GetProperty("items").EnumerateArray())));
        Assert.Empty((await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence?status=InStorage"))).GetProperty("items").EnumerateArray());
        var holds = await JsonAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}/holds"));
        Assert.Equal(["reason"], Told(Assert.Single(holds.GetProperty("holds").EnumerateArray())));
        await Problem.ReadAsync(await agency.Tech.GetAsync($"/api/v1/evidence/{id}/chain"), HttpStatusCode.NotFound);

        // It moves; nothing else is done to it, and the refusal says what the page says.
        var vault = (await JsonAsync(await agency.Tech.GetAsync("/api/v1/evidence-locations"))).EnumerateArray()
            .Single(l => l.GetProperty("code").GetString() == "MAIN-CASH").GetProperty("id").GetGuid();
        var moved = Assert.Single((await JsonAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events",
            new { kind = "Moved", itemIds = new[] { id }, locationId = vault }))).GetProperty("items").EnumerateArray());
        Assert.Equal(["eventId", "itemId", "kind", "tagNumber"], Told(moved));
        var refused = await Problem.ReadAsync(await agency.Tech.PostAsync("/api/v1/evidence/custody-events", new
        {
            kind = "CheckedOut", itemIds = new[] { id }, userId = agency.InvestigatorAccount.UserId, purposeCode = "Court", dueOn = DueOn,
        }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("evidence.batch.refused", Problem.Code(refused));
        var refusal = Assert.Single(refused.GetProperty("refusals").EnumerateArray());
        Assert.Equal(("evidence.legal-hold", tag), (refusal.GetProperty("code").GetString(), refusal.GetProperty("item").GetString()));
        Assert.Equal("evidence.legal-hold", Problem.Code(await Problem.ReadAsync(await agency.Tech.PutAsync($"/api/v1/evidence/{id}/notes",
            new { notes = "Moved", expectedVersion = 3 }), HttpStatusCode.UnprocessableEntity)));

        // An auditor reads who, when and the kind of act of what was done with it, before the seal and since; not the item, nor by asking for its rows.
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency.Id));
        async Task<List<JsonElement>> EntriesAsync(object asked) =>
            (await JsonAsync(await auditor.PostAsync("/api/v1/audit/entries/search", asked))).GetProperty("items").EnumerateArray().ToList();
        var rows = await EntriesAsync(new { userId = agency.TechAccount.UserId, pageSize = 200 });
        Assert.Contains(rows, r => r.GetProperty("recordType").GetString() == "Sealed record");
        foreach (var row in rows)
        {
            Assert.DoesNotContain(id.ToString(), row.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(tag, row.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain(await EntriesAsync(new { recordType = AuditSubjects.EvidenceItem, pageSize = 200 }),
            r => r.GetProperty("recordType").GetString() == "Sealed record");
    }
}

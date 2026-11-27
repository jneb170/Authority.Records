using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 12c (slice E): the name index's tools over HTTP. The merge preview, a merge and its undoing, a name's merges
/// and the records that point at it, moving a record to another name, and the possible-duplicate queue, each sending
/// the request the name index pages send.
/// </summary>
public sealed class NameIndexApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task TwoNames_ArePreviewed_Merged_ListedInTheirMerges_AndTheMergeUndone()
    {
        var agency = Guid.NewGuid();
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var last = $"Merge{Guid.NewGuid():N}"[..20];
        var (survivor, survivorNumber) = await CreateLookalikeAsync(reviewer, last);
        var (retired, retiredNumber) = await CreateLookalikeAsync(reviewer, last);

        var preview = await JsonAsync(await reviewer.PostAsync("/api/v1/names/merge-preview",
            new { firstRecordNumber = survivorNumber, secondRecordNumber = retiredNumber }));
        Assert.True(preview.GetProperty("canMerge").GetBoolean(), preview.GetRawText());
        Assert.Equal(survivor, preview.GetProperty("first").GetProperty("nameId").GetGuid());
        await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/merge-preview",
            new { firstRecordNumber = survivorNumber, secondRecordNumber = long.MaxValue }), HttpStatusCode.NotFound);

        // A merge needs its reason, as the page asks.
        Assert.Contains("Reason", (await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/merge",
            new { survivorNameId = survivor, retiredNameId = retired }), HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));

        var merged = await JsonAsync(await reviewer.PostAsync("/api/v1/names/merge",
            new { survivorNameId = survivor, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person, entered twice" }));
        Assert.Equal((survivorNumber, retiredNumber),
            (merged.GetProperty("survivorRecordNumber").GetInt64(), merged.GetProperty("retiredRecordNumber").GetInt64()));
        var mergeId = merged.GetProperty("mergeId").GetGuid();

        // Both names list the merge, which can be undone; the retired name still reads.
        foreach (var name in new[] { survivor, retired })
        {
            var merge = Assert.Single((await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{name}/merges"))).EnumerateArray());
            Assert.Equal(mergeId, merge.GetProperty("mergeId").GetGuid());
            Assert.True(merge.GetProperty("canUndo").GetBoolean());
        }
        await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{retired}"));
        // A retired name takes no merge again.
        await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/merge",
            new { survivorNameId = survivor, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Again" }),
            HttpStatusCode.UnprocessableEntity);

        var undone = await JsonAsync(await reviewer.PostAsync($"/api/v1/name-merges/{mergeId}/unmerge", new { reason = "Two people after all" }));
        Assert.Equal(retiredNumber, undone.GetProperty("restoredRecordNumber").GetInt64());
        var history = Assert.Single((await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{retired}/merges"))).EnumerateArray());
        Assert.False(history.GetProperty("canUndo").GetBoolean());
        Assert.Equal(JsonValueKind.String, history.GetProperty("unmergedAtUtc").ValueKind);

        await Problem.ReadAsync(await reviewer.PostAsync($"/api/v1/name-merges/{mergeId}/unmerge", new { reason = "Again" }),
            HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await reviewer.PostAsync($"/api/v1/name-merges/{Guid.NewGuid()}/unmerge", new { reason = "Which?" }),
            HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnArrest_IsListedOnItsName_AndMovedToAnother()
    {
        var agency = Guid.NewGuid();
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var wrong = await CreatePersonAsync(reviewer);
        var right = await CreatePersonAsync(reviewer);
        var arrestId = await CreateArrestAsync(reviewer, wrong);

        var link = Assert.Single((await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{wrong}/links"))).EnumerateArray());
        Assert.Equal(("Arrest", arrestId), (link.GetProperty("recordType").GetString(), link.GetProperty("recordId").GetGuid()));

        var body = new { recordType = "Arrest", recordId = arrestId, fromNameId = wrong, toNameId = right, reason = "The wrong person was chosen" };
        await JsonAsync(await reviewer.PostAsync("/api/v1/names/relink", body));
        Assert.Equal(right, (await JsonAsync(await reviewer.GetAsync($"/api/v1/arrests/{arrestId}"))).GetProperty("nameId").GetGuid());
        Assert.Empty((await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{wrong}/links"))).EnumerateArray());

        // Not on that name any more; an arrest not there is not moved.
        await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/relink", body), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/relink", body with { recordId = Guid.NewGuid() }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Contains("RecordType", (await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/relink",
            body with { recordType = "Mugshot" }), HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));
    }

    [Fact]
    public async Task ThePossibleDuplicates_AreScanned_Listed_Dismissed_AndReopened()
    {
        // A jurisdiction of its own, so the scan and the queue hold only this test's names.
        var jurisdiction = Guid.NewGuid();
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid(), jurisdictionId: jurisdiction));
        var last = $"Dup{Guid.NewGuid():N}"[..18];
        var (first, _) = await CreateLookalikeAsync(reviewer, last);
        var (second, _) = await CreateLookalikeAsync(reviewer, last);

        var scan = await JsonAsync(await reviewer.PostAsync("/api/v1/names/duplicates/scan"));
        Assert.True(scan.GetProperty("namesScanned").GetInt32() >= 2, scan.GetRawText());

        var queue = await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates"));
        var pair = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { first, second }.Order(),
            new[] { pair.GetProperty("first").GetProperty("nameId").GetGuid(), pair.GetProperty("second").GetProperty("nameId").GetGuid() }.Order());
        var candidate = pair.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.PostAsync($"/api/v1/names/duplicates/{candidate}/dismiss")).StatusCode);
        Assert.Empty((await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates"))).GetProperty("items").EnumerateArray());
        Assert.Equal(candidate, Assert.Single((await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates?status=Dismissed")))
            .GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await reviewer.PostAsync($"/api/v1/names/duplicates/{candidate}/reopen")).StatusCode);
        Assert.Equal(candidate, Assert.Single((await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates?page=1&pageSize=10")))
            .GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        await Problem.ReadAsync(await reviewer.PostAsync($"/api/v1/names/duplicates/{Guid.NewGuid()}/dismiss"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await reviewer.GetAsync("/api/v1/names/duplicates?status=Pending"), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await reviewer.GetAsync("/api/v1/names/duplicates?pageSize=101"), HttpStatusCode.BadRequest);

        // Another jurisdiction's reviewer sees none of it.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        Assert.DoesNotContain((await JsonAsync(await elsewhere.GetAsync("/api/v1/names/duplicates?pageSize=100"))).GetProperty("items").EnumerateArray(),
            p => p.GetProperty("id").GetGuid() == candidate);
        await Problem.ReadAsync(await elsewhere.PostAsync($"/api/v1/names/duplicates/{candidate}/dismiss"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheTools_NeedNameMerge_FollowTheJurisdiction_AndTheAntiforgeryToken()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var otherJurisdiction = await host.SignedInAsync(
            await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        var name = await CreatePersonAsync(officer);
        var other = await CreatePersonAsync(officer);

        // An officer reads a name's merges (name.read) but uses none of the tools (name.merge).
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/names/{name}/merges"))).EnumerateArray());
        foreach (var refused in new[]
                 {
                     await officer.GetAsync($"/api/v1/names/{name}/links"),
                     await officer.PostAsync("/api/v1/names/merge-preview", new { firstRecordNumber = 1, secondRecordNumber = 2 }),
                     await officer.PostAsync("/api/v1/names/merge", new { survivorNameId = name, retiredNameId = other, fieldsFromRetired = Array.Empty<string>(), reason = "x" }),
                     await officer.PostAsync($"/api/v1/name-merges/{Guid.NewGuid()}/unmerge", new { reason = "x" }),
                     await officer.PostAsync("/api/v1/names/relink", new { recordType = "Arrest", recordId = Guid.NewGuid(), fromNameId = name, toNameId = other, reason = "x" }),
                     await officer.GetAsync("/api/v1/names/duplicates"),
                     await officer.PostAsync($"/api/v1/names/duplicates/{Guid.NewGuid()}/dismiss"),
                     await officer.PostAsync("/api/v1/names/duplicates/scan"),
                 })
            await Problem.ReadAsync(refused, HttpStatusCode.Forbidden);

        // Another jurisdiction's name is not there, and is not merged.
        foreach (var path in new[] { $"/api/v1/names/{name}/merges", $"/api/v1/names/{name}/links", $"/api/v1/names/{Guid.NewGuid()}/merges" })
            await Problem.ReadAsync(await otherJurisdiction.GetAsync(path), HttpStatusCode.NotFound);
        var theirs = await CreatePersonAsync(otherJurisdiction);
        await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/merge",
            new { survivorNameId = name, retiredNameId = theirs, fieldsFromRetired = Array.Empty<string>(), reason = "Across" }),
            HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{name}/merges"))).EnumerateArray());

        reviewer.AntiforgeryToken = null;
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/merge",
            new { survivorNameId = name, retiredNameId = other, fieldsFromRetired = Array.Empty<string>(), reason = "x" }), HttpStatusCode.BadRequest)));
        Assert.Empty((await JsonAsync(await reviewer.GetAsync($"/api/v1/names/{name}/merges"))).EnumerateArray());
    }

    [Fact]
    public async Task TheOpenApiDocument_DescribesTheTools()
    {
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var paths = (await JsonAsync(await reviewer.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        foreach (var (path, method) in new[]
                 {
                     ("/api/v1/names/{id}/merges", "get"), ("/api/v1/names/{id}/links", "get"),
                     ("/api/v1/names/merge-preview", "post"), ("/api/v1/names/merge", "post"),
                     ("/api/v1/name-merges/{mergeId}/unmerge", "post"), ("/api/v1/names/relink", "post"),
                     ("/api/v1/names/duplicates", "get"), ("/api/v1/names/duplicates/{candidateId}/dismiss", "post"),
                     ("/api/v1/names/duplicates/{candidateId}/reopen", "post"), ("/api/v1/names/duplicates/scan", "post"),
                 })
            Assert.True(paths.GetProperty(path).TryGetProperty(method, out _), $"{method} {path}");
        // The scan's FullScan is the page's, fixed: nothing in the route or a body asks for it.
        Assert.False(paths.GetProperty("/api/v1/names/duplicates/scan").GetProperty("post").TryGetProperty("requestBody", out _));
    }

    /// <summary>
    /// A person alike enough to <paramref name="lastName"/>'s others to be a possible duplicate (the same name and date of
    /// birth), created as the page does once the reviewer has looked at the match: its id and record number.
    /// </summary>
    private static async Task<(Guid Id, long RecordNumber)> CreateLookalikeAsync(ApiClient client, string lastName)
    {
        var person = new Dictionary<string, object?>
        {
            ["nameType"] = "Person", ["lastOrBusinessName"] = lastName, ["firstName"] = "Jordan", ["dateOfBirth"] = "1990-03-14",
        };
        var response = await client.PostAsync("/api/v1/names", person);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var conflict = await Problem.ReadAsync(response, HttpStatusCode.Conflict);
            person["reviewedMatchNameIds"] = conflict.GetProperty("matches").EnumerateArray()
                .Select(m => m.GetProperty("candidate").GetProperty("nameId").GetGuid()).ToArray();
            person["notDuplicateReason"] = "Entered twice for the test";
            response = await client.PostAsync("/api/v1/names", person);
        }

        var name = (await JsonAsync(response, HttpStatusCode.Created)).GetProperty("name");
        return (name.GetProperty("id").GetGuid(), name.GetProperty("recordNumber").GetInt64());
    }
}

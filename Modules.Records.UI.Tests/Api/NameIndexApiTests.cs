using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 12c (slice E): the name index's tools over HTTP. The merge preview, a merge and its undoing, a name's merges
/// and the records that point at it, moving a record to another name, and the possible-duplicate queue, each sending
/// the request the classic name index pages sent (the React screens use these routes since classic B8 and B9).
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
        Assert.Contains("firstRecordNumber", (await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/merge-preview", new { }),
            HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject().Select(e => e.Name));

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
            // No count of what the merge moved: it spans other agencies' records (1.25 PR 12c review).
            Assert.False(merge.TryGetProperty("entryCount", out _));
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

    /// <summary>
    /// Roadmap 1.27 (the owner's ruling of 25 December 2026): a reviewer from whom a victim's name is hidden gets one answer to a comparison, a
    /// merge and an undoing, whichever names or merge they send, so none tells a right guess at the victim from a wrong one.
    /// </summary>
    [Fact]
    public async Task AReviewerFromWhomAVictimIsHidden_IsRefusedEveryMergeAlike()
    {
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Dispatcher,
            [.. RolePermissions.For(RoleNames.Dispatcher).Except([Permissions.RecordsPseudonym]).Union([Permissions.NameRead, Permissions.NameMerge])]);
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var reviewer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Dispatcher, agency));
        var last = $"Merge{Guid.NewGuid():N}"[..20];
        var victim = await CreateLookalikeAsync(clerk, last);
        var bystander = await CreateLookalikeAsync(clerk, last);
        var other = await CreateLookalikeAsync(clerk, last);
        var merge = (await JsonAsync(await clerk.PostAsync("/api/v1/names/merge", Merge(bystander.Id, other.Id)))).GetProperty("mergeId").GetGuid();
        // Nobody's name is hidden yet: the reviewer compares as any other.
        Assert.Equal(HttpStatusCode.OK, (await reviewer.PostAsync("/api/v1/names/merge-preview", Pair(victim.RecordNumber, bystander.RecordNumber))).StatusCode);

        var incident = await CreateCompleteIncidentAsync(clerk);
        var involvement = (await JsonAsync(await clerk.PostAsync($"/api/v1/incidents/{incident}/persons", new { nameId = victim.Id, roleId = victimRole }),
            HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();
        await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "A.B.", basis = "FamilyViolence", formReceivedOn = "2026-11-20" }), HttpStatusCode.Created);

        var answers = new List<(string? Code, string? Title, string? Detail)>();
        foreach (var (path, body) in new (string, object)[]
        {
            ("/api/v1/names/merge-preview", Pair(victim.RecordNumber, bystander.RecordNumber)),
            ("/api/v1/names/merge-preview", Pair(bystander.RecordNumber, long.MaxValue)),
            ("/api/v1/names/merge", Merge(victim.Id, bystander.Id)),
            ("/api/v1/names/merge", Merge(bystander.Id, Guid.NewGuid())),
            ($"/api/v1/name-merges/{merge}/unmerge", new { reason = "Two people after all" }),
            ($"/api/v1/name-merges/{Guid.NewGuid()}/unmerge", new { reason = "Two people after all" }),
        })
        {
            var problem = await Problem.ReadAsync(await reviewer.PostAsync(path, body), HttpStatusCode.UnprocessableEntity);
            answers.Add((Problem.Code(problem), problem.GetProperty("title").GetString(), problem.GetProperty("detail").GetString()));
        }
        Assert.Equal("name.merge.pseudonym", Assert.Single(answers.Distinct()).Code);

        // Whoever may see the victim's name merges as before.
        await JsonAsync(await clerk.PostAsync($"/api/v1/name-merges/{merge}/unmerge", new { reason = "Two people after all" }));

        static object Pair(long first, long second) => new { firstRecordNumber = first, secondRecordNumber = second };
        static object Merge(Guid survivor, Guid retired) =>
            new { survivorNameId = survivor, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person, entered twice" };
    }

    /// <summary>
    /// A merge whose survivor was deleted since is still there: the unmerge is refused for the name (422), not answered
    /// as a merge that does not exist (1.25 PR 12c review).
    /// </summary>
    [Fact]
    public async Task UndoingAMergeWhoseSurvivorWasDeleted_IsRefused_NotAMergeNotFound()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));
        var last = $"Gone{Guid.NewGuid():N}"[..20];
        var (survivor, _) = await CreateLookalikeAsync(supervisor, last);
        var (retired, _) = await CreateLookalikeAsync(supervisor, last);
        var mergeId = (await JsonAsync(await supervisor.PostAsync("/api/v1/names/merge",
            new { survivorNameId = survivor, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person" })))
            .GetProperty("mergeId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/names/{survivor}")).StatusCode);

        await Problem.ReadAsync(await supervisor.PostAsync($"/api/v1/name-merges/{mergeId}/unmerge", new { reason = "Two people" }),
            HttpStatusCode.UnprocessableEntity);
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

    /// <summary>
    /// A relink moves the reviewer's own agency's records only, needs name.read (the page offers it on the name's page),
    /// is not made from a retired name, and its audit row is filed under the names, refused or not (1.25 PR 12c review).
    /// </summary>
    [Fact]
    public async Task ARelink_StaysInTheAgency_NeedsNameRead_NotFromARetiredName_AndIsAuditedUnderTheNames()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role,
            [Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.NameMerge, Permissions.ArrestRead, Permissions.ArrestWrite]);
        var reviewerAccount = await host.CreateUserAsync(RoleNames.Records, agency);
        using var reviewer = await host.SignedInAsync(reviewerAccount);
        using var withoutNameRead = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid()));
        var from = await CreatePersonAsync(reviewer);
        var to = await CreatePersonAsync(reviewer);

        // Another agency's arrest of the same name (names are the jurisdiction's) is not moved, and is untouched.
        var theirs = await CreateArrestAsync(otherAgency, from);
        var refused = await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/relink",
            new { recordType = "Arrest", recordId = theirs, fromNameId = from, toNameId = to, reason = "Not ours" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name.link.not-found", Problem.Code(refused));
        Assert.Equal(from, (await JsonAsync(await otherAgency.GetAsync($"/api/v1/arrests/{theirs}"))).GetProperty("nameId").GetGuid());
        var row = Assert.Single(await host.AuditRowsForAsync(reviewerAccount.UserId), r => r.RequestName == "RelinkNameRecordCommand");
        Assert.Equal(("Name", from), (row.RecordType, row.AggregateId));

        var ours = await CreateArrestAsync(reviewer, from);
        var body = new { recordType = "Arrest", recordId = ours, fromNameId = from, toNameId = to, reason = "The wrong person was chosen" };
        Assert.Contains(Permissions.NameRead, (await Problem.ReadAsync(await withoutNameRead.PostAsync("/api/v1/names/relink", body),
            HttpStatusCode.Forbidden)).GetProperty("detail").GetString());

        // A name merged into another is read only: nothing is moved from it.
        var last = $"Ret{Guid.NewGuid():N}"[..18];
        var (survivor, _) = await CreateLookalikeAsync(reviewer, last);
        var (retired, _) = await CreateLookalikeAsync(reviewer, last);
        var left = await CreateArrestAsync(reviewer, retired);
        await JsonAsync(await reviewer.PostAsync("/api/v1/names/merge",
            new { survivorNameId = survivor, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person" }));
        Assert.Equal("name.merged", Problem.Code(await Problem.ReadAsync(await reviewer.PostAsync("/api/v1/names/relink",
            new { recordType = "Arrest", recordId = left, fromNameId = retired, toNameId = to, reason = "From the retired one" }),
            HttpStatusCode.UnprocessableEntity)));

        Assert.Equal(from, (await JsonAsync(await reviewer.GetAsync($"/api/v1/arrests/{ours}"))).GetProperty("nameId").GetGuid());
    }

    [Fact]
    public async Task ThePossibleDuplicates_AreScanned_Listed_Dismissed_AndReopened()
    {
        // A jurisdiction of its own, so the scan and the queue hold only this test's names.
        var jurisdiction = Guid.NewGuid();
        var reviewerAccount = await host.CreateUserAsync(RoleNames.Records, Guid.NewGuid(), jurisdictionId: jurisdiction);
        using var reviewer = await host.SignedInAsync(reviewerAccount);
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

        var unknown = Guid.NewGuid();
        await Problem.ReadAsync(await reviewer.PostAsync($"/api/v1/names/duplicates/{unknown}/dismiss"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await reviewer.GetAsync("/api/v1/names/duplicates?status=Pending"), HttpStatusCode.BadRequest);
        foreach (var (query, field) in new[] { ("pageSize=101", "pageSize"), ("pageSize=0", "pageSize"), ("page=0", "page"), ("page=2147483647", "page") })
            Assert.Contains(field, (await Problem.ReadAsync(await reviewer.GetAsync($"/api/v1/names/duplicates?{query}"), HttpStatusCode.BadRequest))
                .GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.Empty((await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates?status=Merged"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await reviewer.GetAsync("/api/v1/names/duplicates?page=2&pageSize=1"))).GetProperty("items").EnumerateArray());

        // The audit trail names the pair a refused dismiss was for, and the names a page of the queue showed (1.25 PR 12c
        // review): before, neither row named any record.
        var rows = await host.AuditRowsForAsync(reviewerAccount.UserId);
        Assert.Contains(rows, r => r.RequestName == "DismissNameDuplicateCommand" && r.Outcome == AuditOutcomes.Rejected
                                   && (r.RecordType, r.AggregateId) == ("NameDuplicate", unknown));
        Assert.Contains(rows, r => r.RequestName == "GetNameDuplicateCandidatesQuery" && r.RecordType == "Name" && r.SubjectCount == 2);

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

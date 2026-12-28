using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using UglyToad.PdfPig;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's records release (roadmap 1.19 PR 5, <see cref="DemoRelease"/>) through the real host: a fresh database gets
/// two requests near their deadline, assigned to the seeded clerk; the news outlet's holds a basic information copy the
/// clerk decided in full, which a visitor (a Supervisor, given release.prepare and release.issue by the seed) issues and
/// downloads; the PDF holds the victim's pseudonym and never her name or the requester's details; the pseudonym's
/// prosecutor notice is outstanding; and a later start adds nothing. Its own seeded host, as the test issues the copy.
/// </summary>
public sealed class DemoReleaseTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task A_fresh_database_gets_three_requests_and_a_copy_a_visitor_issues_without_the_victims_name()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var visitor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        // The visitor's role prepares and issues on the demo, as an agency would choose on its Roles page.
        var permissions = (await JsonAsync(await visitor.GetAsync("/api/v1/auth/me"))).GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(Permissions.ReleasePrepare, permissions);
        Assert.Contains(Permissions.ReleaseIssue, permissions);

        // The queue: the two requests due soon first, then the law office's, all the clerk's.
        var queue = (await JsonAsync(await visitor.GetAsync("/api/v1/release-requests"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["DueSoon", "DueSoon", null], queue.Select(r => r.GetProperty("flag").GetString()));
        Assert.All(queue, r => Assert.Equal("Jordan Pell", r.GetProperty("assignedToName").GetString()));

        // The law office's has its estimate sent as a statement letter, with the answer to come and a deposit that may be asked for.
        var statement = Assert.Single((await JsonAsync(await visitor.GetAsync($"/api/v1/release-requests/{queue[2].GetProperty("id").GetGuid()}")))
            .GetProperty("fees").GetProperty("statements").EnumerateArray());
        Assert.Equal((118_00, "Sent", true), (statement.GetProperty("totalCents").GetInt64(), statement.GetProperty("status").GetString(), statement.GetProperty("itemized").GetBoolean()));
        Assert.True(statement.GetProperty("allowed").GetProperty("answer").GetBoolean());
        Assert.True(statement.GetProperty("allowed").GetProperty("askDeposit").GetBoolean());

        // The news outlet's request names the stalking report and holds the clerk's copy, every item decided.
        JsonElement? media = null;
        foreach (var item in queue)
        {
            var read = await JsonAsync(await visitor.GetAsync($"/api/v1/release-requests/{item.GetProperty("id").GetGuid()}"));
            if (read.GetProperty("requesterName").GetString() == "Avery Quill")
                media = read;
        }
        Assert.NotNull(media);
        var copySummary = Assert.Single(media.Value.GetProperty("copies").EnumerateArray());
        Assert.Equal(("BasicInformation", "Draft"), (copySummary.GetProperty("kind").GetString(), copySummary.GetProperty("status").GetString()));
        var copyId = copySummary.GetProperty("id").GetGuid();
        var incidentId = copySummary.GetProperty("incidentId").GetGuid();

        var copy = await JsonAsync(await visitor.GetAsync($"/api/v1/release-copies/{copyId}"));
        Assert.Equal(0, copy.GetProperty("undecided").GetInt32());
        Assert.Equal(["Jordan Pell"], copy.GetProperty("preparedBy").EnumerateArray().Select(p => p.GetString()));
        var name = copy.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("elements").EnumerateArray())
            .Single(e => e.GetProperty("key").GetString()!.EndsWith(".name", StringComparison.Ordinal));
        Assert.Equal(("Pseudonym", DemoRelease.Pseudonym), (name.GetProperty("protection").GetString(), name.GetProperty("value").GetString()));
        // The reads the screens use (1.19 PR 5): the request's incident by its number, Texas's ruling step and protected line,
        // and the victim's name in the description replaced by her pseudonym under the printed citation.
        Assert.Equal(copy.GetProperty("incidentNumber").GetString(),
            Assert.Single(media.Value.GetProperty("incidents").EnumerateArray()).GetProperty("incidentNumber").GetString());
        Assert.True(copy.GetProperty("hasRulingStep").GetBoolean());
        Assert.Equal("Information confidential by law was withheld (Gov't Code 552.101).", copy.GetProperty("protectedLine").GetString());
        Assert.Equal(4, copy.GetProperty("pseudonymBases").GetArrayLength());
        var description = copy.GetProperty("sections").EnumerateArray().SelectMany(s => s.GetProperty("elements").EnumerateArray())
            .Single(e => e.GetProperty("key").GetString() == "incident.description");
        Assert.Contains(description.GetProperty("mandatorySpans").EnumerateArray(), s =>
            s.GetProperty("replacement").GetString() == DemoRelease.Pseudonym && s.GetProperty("printedCitation").GetString() == "Gov't Code 552.101");

        // The insurer's request has the clerk's letter, sent: more time, with the day and hour, and the step it recorded.
        var insurer = await JsonAsync(await visitor.GetAsync(
            $"/api/v1/release-requests/{queue.Take(2).Single(r => r.GetProperty("id").GetGuid() != media.Value.GetProperty("id").GetGuid()).GetProperty("id").GetGuid()}"));
        var sentLetter = Assert.Single(insurer.GetProperty("letters").EnumerateArray());
        Assert.Equal(("MoreTime", "Sent", "Email"),
            (sentLetter.GetProperty("kind").GetString(), sentLetter.GetProperty("status").GetString(), sentLetter.GetProperty("sentMethod").GetString()));
        Assert.Equal("ProductionDateCertified", Assert.Single(insurer.GetProperty("entries").EnumerateArray()).GetProperty("kind").GetString());
        Assert.NotEqual(JsonValueKind.Null, insurer.GetProperty("dates").GetProperty("productionPromisedOn").ValueKind);
        var letterRead = await JsonAsync(await visitor.GetAsync(
            $"/api/v1/release-requests/{insurer.GetProperty("id").GetGuid()}/letters/{sentLetter.GetProperty("id").GetGuid()}"));
        Assert.Equal(("Jordan Pell", true), (letterRead.GetProperty("preview").GetProperty("signerName").GetString(), letterRead.GetProperty("fileReady").GetBoolean()));

        // The pseudonym's prosecutor notice is still to be done (CCP ch. 58, subch. D); the copy of the form was given.
        var pseudonym = Assert.Single((await JsonAsync(await visitor.GetAsync($"/api/v1/incidents/{incidentId}/pseudonyms"))).EnumerateArray());
        Assert.Equal(["ProsecutorNotified"], pseudonym.GetProperty("outstandingDuties").EnumerateArray().Select(d => d.GetString()));

        // The visitor, who did not prepare it, issues it; the stored PDF carries the pseudonym, not the name or the requester.
        var issued = await visitor.PostAsync($"/api/v1/release-copies/{copyId}/issue", new { expectedVersion = copy.GetProperty("version").GetString() });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var file = await visitor.GetAsync($"/api/v1/release-copies/{copyId}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        using (var pdf = PdfDocument.Open(await file.Content.ReadAsByteArrayAsync()))
        {
            var text = string.Join("\n", pdf.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
            Assert.Contains(DemoRelease.Pseudonym, text, StringComparison.Ordinal);
            foreach (var secret in new[] { "Venn", "Marisol", "Avery Quill", "newsdesk@example.com", "Demo County Courier" })
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        // A later start (a deploy that keeps the data) adds nothing, and leaves an administrator's change to the role alone.
        // (Written as the Roles page stores it, sorted and space-separated, outside the audited save the test has no user for.)
        var withoutIssue = string.Join(AgencyRole.Separator,
            (await SupervisorPermissionsAsync(agencyId)).Where(p => p != Permissions.ReleaseIssue).Order(StringComparer.Ordinal));
        await InScopeAsync(db => db.AgencyRoles.IgnoreQueryFilters()
            .Where(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Permissions, withoutIssue)));
        await StartAgainAsync();
        Assert.Equal(3, await InScopeAsync(db => db.ReleaseRequests.IgnoreQueryFilters().CountAsync(r => r.AgencyId == agencyId)));
        Assert.Equal(1, await InScopeAsync(db => db.Incidents.IgnoreQueryFilters().CountAsync(i => i.CFSNum == DemoRelease.StalkingCfs)));
        Assert.DoesNotContain(Permissions.ReleaseIssue, await SupervisorPermissionsAsync(agencyId));

        // A start that finds a seeded request missing (one that failed part way) puts it back, and touches the issued copy not.
        await InScopeAsync(db => db.ReleaseLetterFiles.IgnoreQueryFilters().Where(f => f.AgencyId == agencyId).ExecuteDeleteAsync());
        await InScopeAsync(db => db.ReleaseLetters.IgnoreQueryFilters().Where(l => l.AgencyId == agencyId).ExecuteDeleteAsync());
        await InScopeAsync(db => db.ReleaseFeeStatements.IgnoreQueryFilters().Where(f => f.AgencyId == agencyId).ExecuteDeleteAsync());
        await InScopeAsync(db => db.ReleaseRequests.IgnoreQueryFilters()
            .Where(r => r.AgencyId == agencyId && r.RequesterName == DemoRelease.InsurerRequester).ExecuteDeleteAsync());
        await StartAgainAsync();
        Assert.Equal(3, await InScopeAsync(db => db.ReleaseRequests.IgnoreQueryFilters().CountAsync(r => r.AgencyId == agencyId)));
        Assert.Equal([(ReleaseLetters.CostStatement, ReleaseLetters.Sent), (ReleaseLetters.MoreTime, ReleaseLetters.Sent)],
            (await InScopeAsync(db => db.ReleaseLetters.IgnoreQueryFilters().Where(l => l.AgencyId == agencyId).OrderBy(l => l.Kind)
                .Select(l => new { l.Kind, l.Status }).ToListAsync())).Select(l => (l.Kind, l.Status)));
        Assert.Equal(ReleaseFeeStatements.Sent, await InScopeAsync(db => db.ReleaseFeeStatements.IgnoreQueryFilters().Where(f => f.AgencyId == agencyId).Select(f => f.Status).SingleAsync()));
        Assert.Equal(1, await InScopeAsync(db => db.ReleaseCopies.IgnoreQueryFilters().CountAsync(c => c.AgencyId == agencyId)));
        Assert.Equal("Issued", await InScopeAsync(db => db.ReleaseCopies.IgnoreQueryFilters().Where(c => c.Id == copyId).Select(c => c.Status).SingleAsync()));
        Assert.Contains(Permissions.ReleaseIssue, await SupervisorPermissionsAsync(agencyId));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("records release", StringComparison.OrdinalIgnoreCase)
                                                        || w.Contains("records clerk", StringComparison.OrdinalIgnoreCase));
    }

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoReleaseTests)));

    private Task<IReadOnlySet<string>> SupervisorPermissionsAsync(Guid agencyId) => InScopeAsync(async db =>
        (await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor))
        .EffectivePermissions(RolePermissions.For(RoleNames.Supervisor).ToArray()));

    private async Task<(Guid JurisdictionId, Guid AgencyId)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        var agency = await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction.Id && a.Code == DemoUserDefaults.AgencyCode);
        return (jurisdiction.Id, agency.Id);
    }

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

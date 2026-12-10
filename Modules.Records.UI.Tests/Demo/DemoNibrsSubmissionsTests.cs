using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Demo;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's NIBRS submissions (roadmap 1.15 PR 6b, <see cref="DemoNibrsSubmissions"/>) through the real host: a fresh
/// database gets its first NIBRS month, the Supervisor's <c>nibrs.submit</c> and one closed submission whose state answer
/// accepted the narcotics report with warning 1318 and rejected the open-container citation with error 720, as the views and
/// the work queue show it; a later start changes nothing; the seed removed is put back on the next start; and a visitor's
/// preparations count against the demo's create quota. Its own seeded host, as the test removes the seed.
/// </summary>
public sealed class DemoNibrsSubmissionsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task A_fresh_database_gets_an_answered_submission_and_the_next_month_to_prepare()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        // The Supervisor role submits on the demo, as an agency would choose on its Roles page.
        var permissions = (await JsonAsync(await clerk.GetAsync("/api/v1/auth/me"))).GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(Permissions.NibrsSubmit, permissions);

        // The first NIBRS month is the earliest seeded incident's.
        var start = await StartMonthAsync(agencyId);
        Assert.Equal(await EarliestIncidentMonthAsync(agencyId), start);

        var seeded = await AssertSeededAsync(clerk, agencyId);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("NIBRS submission", StringComparison.Ordinal)
                                                        || w.Contains("first NIBRS month", StringComparison.Ordinal)
                                                        || w.Contains("nibrs.submit", StringComparison.Ordinal));

        // The next start finds it all and changes nothing.
        await StartAgainAsync();
        Assert.Equal(seeded, await AssertSeededAsync(clerk, agencyId));
        Assert.Equal(start, await StartMonthAsync(agencyId));

        // Its submission, setting and grant removed (as on a database seeded before the step, whose records otherwise fit the
        // story: one seeded before DemoNibrs filled the arrest's DE 45 keeps the narcotics report held, and gets the submission
        // at the nightly reset), the next start puts them all back.
        await InScopeAsync(async db =>
        {
            await db.NibrsSubmissionResults.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.NibrsSubmissionResponses.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.NibrsSubmissionFiles.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.NibrsSubmissions.IgnoreQueryFilters().ExecuteDeleteAsync();
            await db.AgencyConfigurations.IgnoreQueryFilters()
                .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.NibrsSubmissionStartMonth).ExecuteDeleteAsync();
            var withoutSubmit = string.Join(AgencyRole.Separator,
                (await SupervisorPermissionsAsync(db, agencyId)).Where(p => p != Permissions.NibrsSubmit).Order(StringComparer.Ordinal));
            return await db.AgencyRoles.IgnoreQueryFilters()
                .Where(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Permissions, withoutSubmit));
        });
        await StartAgainAsync();
        Assert.Equal(start, await StartMonthAsync(agencyId));
        Assert.Contains(Permissions.NibrsSubmit, await InScopeAsync(db => SupervisorPermissionsAsync(db, agencyId)));
        Assert.NotEqual(seeded, await AssertSeededAsync(clerk, agencyId));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("NIBRS submission", StringComparison.Ordinal));

        // A reader of the citation without nibrs.report (an officer): its NIBRS view, with no last submission.
        using (var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agencyId, jurisdictionId: jurisdictionId)))
        {
            var citationId = await InScopeAsync(db => db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking().SelectMany(s => s.Items)
                .Where(i => i.SourceKind == NibrsReportSourceKind.Citation).Select(i => i.SourceId!.Value).SingleAsync());
            var status = (await JsonAsync(await officer.GetAsync($"/api/v1/citations/{citationId}/nibrs"))).GetProperty("reportStatus");
            Assert.Equal(JsonValueKind.Null, status.GetProperty("lastSubmission").ValueKind);
        }

        // A visitor prepares the current month and loads a response file: each is a create against the demo's quota (the
        // owner's answer on #664, question 3; a response stores the file), and the one past the quota is refused before
        // anything is made or stored.
        var visitor = await host.CreateUserAsync(RoleNames.Supervisor, agencyId, enrolMfa: false, demoVisitor: true, jurisdictionId: jurisdictionId);
        using var client = await host.SignedInAsync(visitor);
        var today = await host.AgencyTodayAsync(agencyId);
        var month = new { year = today.Year, month = today.Month };
        var prepared = (await JsonAsync(await client.PostAsync("/api/v1/nibrs/submissions", month), HttpStatusCode.Accepted)).GetProperty("id").GetGuid();
        await host.PrepareNibrsSubmissionsAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/nibrs/submissions/{prepared}/sent",
            new { sentOn = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/nibrs/submissions/{prepared}/responses?fileName=first.txt",
            PlainText("Not a response in either layout."))).StatusCode);
        Assert.Equal(2, ApiTestHost.DemoCreatesPerWindow); // the preparation and the first response fill it
        Assert.Equal("demo-limit", Problem.Code(await Problem.ReadAsync(await client.PostAsync(
            $"/api/v1/nibrs/submissions/{prepared}/responses?fileName=second.txt", PlainText("Another file.")), HttpStatusCode.TooManyRequests)));
        Assert.Equal("demo-limit", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync("/api/v1/nibrs/submissions", month), HttpStatusCode.TooManyRequests)));
        Assert.Equal(1, await InScopeAsync(db => db.NibrsSubmissionResponses.IgnoreQueryFilters().CountAsync(r => r.SubmissionId == prepared)));
        Assert.Equal(2, await InScopeAsync(db => db.NibrsSubmissions.IgnoreQueryFilters().CountAsync(s => s.AgencyId == agencyId)));
    }

    /// <summary>
    /// The seeded submission as the clerk reads it, through the routes the screens use: closed, two items, the citation
    /// rejected with 720 and listed in the work queue as rejected and unchanged, the narcotics report accepted with warning
    /// 1318 on its record's view, its report state accepted from the answer. Its id.
    /// </summary>
    private async Task<Guid> AssertSeededAsync(ApiClient clerk, Guid agencyId)
    {
        var today = await host.AgencyTodayAsync(agencyId);
        var list = (await JsonAsync(await clerk.GetAsync("/api/v1/nibrs/submissions"))).GetProperty("items").EnumerateArray().ToList();
        var summary = Assert.Single(list);
        Assert.Equal(("Closed", 1, 1, 1), (summary.GetProperty("status").GetString(), summary.GetProperty("acceptedWithWarningsCount").GetInt32(),
            summary.GetProperty("rejectedCount").GetInt32(), summary.GetProperty("sequence").GetInt32()));
        Assert.Equal(today.AddDays(-DemoNibrsSubmissions.SentDaysAgo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            summary.GetProperty("sentOn").GetString());
        var id = summary.GetProperty("id").GetGuid();

        var detail = await JsonAsync(await clerk.GetAsync($"/api/v1/nibrs/submissions/{id}"));
        Assert.Equal((2, DemoNibrsSubmissions.StateReference), (detail.GetProperty("responseCount").GetInt32(), detail.GetProperty("stateReference").GetString()));

        var items = (await JsonAsync(await clerk.GetAsync($"/api/v1/nibrs/submissions/{id}/items"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var narcotics = items.Single(i => i.GetProperty("sourceKind").GetString() == "Incident");
        var citation = items.Single(i => i.GetProperty("sourceKind").GetString() == "Citation");
        Assert.Equal(("AcceptedWithWarnings", "Report"), (narcotics.GetProperty("outcome").GetString(), narcotics.GetProperty("action").GetString()));
        Assert.Equal(("Rejected", "GroupBArrest"), (citation.GetProperty("outcome").GetString(), citation.GetProperty("reportType").GetString()));
        var warning = Assert.Single(narcotics.GetProperty("results").EnumerateArray());
        Assert.Equal(("Warning", DemoNibrsSubmissions.WarningNumber, "3", DemoNibrsSubmissions.WarningMessage),
            (warning.GetProperty("kind").GetString(), warning.GetProperty("number").GetString(), warning.GetProperty("segmentLevel").GetString(),
                warning.GetProperty("message").GetString()));
        var error = Assert.Single(citation.GetProperty("results").EnumerateArray());
        Assert.Equal(("Error", DemoNibrsSubmissions.RejectionNumber, "7"),
            (error.GetProperty("kind").GetString(), error.GetProperty("number").GetString(), error.GetProperty("segmentLevel").GetString()));

        // The work queue: the citation, rejected and unchanged, with the state's error; nothing awaits an answer.
        var rejected = (await JsonAsync(await clerk.GetAsync("/api/v1/nibrs/queue/submitted?kind=Rejected"))).GetProperty("items").EnumerateArray().ToList();
        var row = Assert.Single(rejected);
        Assert.Equal((id, citation.GetProperty("itemId").GetGuid()), (row.GetProperty("item").GetProperty("submissionId").GetGuid(),
            row.GetProperty("item").GetProperty("itemId").GetGuid()));
        Assert.Equal(DemoNibrsSubmissions.RejectionNumber,
            Assert.Single(row.GetProperty("item").GetProperty("results").EnumerateArray()).GetProperty("number").GetString());
        Assert.Empty((await JsonAsync(await clerk.GetAsync("/api/v1/nibrs/queue/submitted?kind=AwaitingResponse"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await clerk.GetAsync("/api/v1/nibrs/queue/submitted?kind=RejectedAfterAcceptance"))).GetProperty("items").EnumerateArray());

        // The records' views: the last submission that carried each, with what the state said.
        var incidentView = await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{narcotics.GetProperty("sourceId").GetGuid()}/nibrs"));
        var last = incidentView.GetProperty("reportStatus").GetProperty("lastSubmission");
        Assert.Equal((id, "AcceptedWithWarnings"), (last.GetProperty("submissionId").GetGuid(), last.GetProperty("outcome").GetString()));
        Assert.Equal(DemoNibrsSubmissions.WarningNumber, Assert.Single(last.GetProperty("results").EnumerateArray()).GetProperty("number").GetString());
        Assert.Equal("Accepted", incidentView.GetProperty("reportStatus").GetProperty("status").GetString());
        var citationView = await JsonAsync(await clerk.GetAsync($"/api/v1/citations/{citation.GetProperty("sourceId").GetGuid()}/nibrs"));
        Assert.Equal("Rejected", citationView.GetProperty("reportStatus").GetProperty("lastSubmission").GetProperty("outcome").GetString());

        // The narcotics report's state: accepted on the day the answer came. DemoNibrsReports recorded that acceptance already,
        // so the answer finds the report there and leaves the state as it is (D16).
        var state = await InScopeAsync(db => db.NibrsReportStates.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(s => s.AgencyId == agencyId && s.AcceptedNumber == DemoNibrsSubmissions.NarcoticsIncident));
        Assert.Equal((NibrsReportStatus.Accepted, today.AddDays(-DemoNibrsSubmissions.AnsweredDaysAgo)), (state.Status, state.AcceptedOn));
        return id;
    }

    private static ByteArrayContent PlainText(string text)
    {
        var content = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes(text + "\r\n"));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        return content;
    }

    private Task<string?> StartMonthAsync(Guid agencyId) => InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters()
        .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.NibrsSubmissionStartMonth && !c.IsDeleted)
        .Select(c => (string?)c.Value).SingleOrDefaultAsync());

    /// <summary>The month of the earliest incident's DE 3, as the seeded narcotics and stalking reports give it (twenty days ago).</summary>
    private Task<string> EarliestIncidentMonthAsync(Guid agencyId) => InScopeAsync(async db =>
    {
        DateTime? earliest = null;
        foreach (var incident in await db.Incidents.IgnoreQueryFilters().AsNoTracking().Where(i => i.AgencyId == agencyId && i.OccurredOn != null).ToListAsync())
        {
            var local = await Modules.Records.Application.Incidents.Nibrs.IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None);
            if (local is { } date && (earliest is null || date < earliest))
                earliest = date;
        }
        return earliest!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    });

    private static async Task<IReadOnlySet<string>> SupervisorPermissionsAsync(AppDbContext db, Guid agencyId) =>
        (await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor))
        .EffectivePermissions(RolePermissions.For(RoleNames.Supervisor).ToArray());

    private async Task<(Guid JurisdictionId, Guid AgencyId)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        var agency = await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction.Id && a.Code == DemoUserDefaults.AgencyCode);
        return (jurisdiction.Id, agency.Id);
    }

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoNibrsSubmissionsTests)));

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

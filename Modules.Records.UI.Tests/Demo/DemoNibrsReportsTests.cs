using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's NIBRS report states (roadmap 1.2 PR 9, <see cref="DemoNibrsReports"/>) through the real host: the first
/// start fills the NIBRS work queue the React screen shows, every later start finds the states there and changes nothing,
/// a database seeded before the step gets them on its next start, and a visitor's recorded deletion is kept. Its own
/// seeded host, as the test removes and re-adds the states.
/// </summary>
public sealed class DemoNibrsReportsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    /// <summary>The queue as seeded: newest change first.</summary>
    private static readonly (string Number, string Status, string Summary)[] Seeded =
    [
        ("26-004530", "ChangedSinceAcceptance", "Changed since the state accepted it: Victim."),
        ("26-004512", "ChangedSinceAcceptance", "Changed since the state accepted it: Offense."),
        ("26-004421", "DeletionNeeded", "The incident reports no Group A offense now."),
    ];

    [Fact]
    public async Task The_seed_fills_the_work_queue_once_and_a_later_start_keeps_what_is_there()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        // The first start: two reports to resubmit and one to delete, as the screen reads them.
        var first = await QueueAsync(clerk);
        Assert.Equal(Seeded, Shape(first));
        Assert.All(first, i => Assert.Equal(("Incident", "GroupAIncident"), (i.GetProperty("sourceKind").GetString(), i.GetProperty("reportType").GetString())));
        Assert.All(first, i => Assert.NotEqual(JsonValueKind.Null, i.GetProperty("changedAtUtc").ValueKind));
        // The narcotics report was accepted as it stands: recorded, and not in the queue.
        List<(string, NibrsReportStatus)> states =
        [
            ("26-004102", NibrsReportStatus.Accepted), ("26-004421", NibrsReportStatus.DeletionNeeded),
            ("26-004512", NibrsReportStatus.ChangedSinceAcceptance), ("26-004530", NibrsReportStatus.ChangedSinceAcceptance),
        ];
        Assert.Equal(states, await StatesAsync());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("NIBRS report state", StringComparison.Ordinal));

        // The next start finds them all and changes nothing: the same rows, the same change times.
        await StartAgainAsync(jurisdictionId, agencyId);
        Assert.Equal(first.Select(i => i.GetRawText()), (await QueueAsync(clerk)).Select(i => i.GetRawText()));
        Assert.Equal(4, (await StatesAsync()).Count);

        // A database seeded before the step (a manual deploy does not reset the demo) gets them on its next start.
        await InScopeAsync(db => db.NibrsReportStates.IgnoreQueryFilters().ExecuteDeleteAsync());
        Assert.Empty(await QueueAsync(clerk));
        await StartAgainAsync(jurisdictionId, agencyId);
        Assert.Equal(Seeded, Shape(await QueueAsync(clerk)));
        Assert.Equal(4, (await StatesAsync()).Count);

        // A visitor who records the state's deletion of the reclassified report keeps it: the next start does not put it back.
        var trespass = (await QueueAsync(clerk)).Single(i => i.GetProperty("acceptedNumber").GetString() == "26-004421");
        var deletedOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        var deletion = await clerk.PostAsync($"/api/v1/incidents/{trespass.GetProperty("sourceId").GetGuid()}/nibrs/deletion", new { deletedOn });
        Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        await StartAgainAsync(jurisdictionId, agencyId);
        Assert.Equal(Seeded[..2], Shape(await QueueAsync(clerk)));
        Assert.Contains(("26-004421", NibrsReportStatus.Deleted), await StatesAsync());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("NIBRS report state", StringComparison.Ordinal));
    }

    private static async Task<List<JsonElement>> QueueAsync(Api.ApiClient client) =>
        (await JsonAsync(await client.GetAsync("/api/v1/nibrs/queue"))).GetProperty("items").EnumerateArray().ToList();

    private static (string, string, string)[] Shape(IEnumerable<JsonElement> items) =>
        items.Select(i => (i.GetProperty("acceptedNumber").GetString()!, i.GetProperty("status").GetString()!, i.GetProperty("changeSummary").GetString()!))
            .ToArray();

    /// <summary>Every report state, by the incident number the state accepted it under.</summary>
    private Task<List<(string, NibrsReportStatus)>> StatesAsync() => InScopeAsync(async db =>
        (await db.NibrsReportStates.IgnoreQueryFilters().AsNoTracking().Select(s => new { s.AcceptedNumber, s.Status }).ToListAsync())
        .Select(s => (s.AcceptedNumber, s.Status)).OrderBy(s => s.AcceptedNumber, StringComparer.Ordinal).ToList());

    private async Task<(Guid JurisdictionId, Guid AgencyId)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        var agency = await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction.Id && a.Code == DemoUserDefaults.AgencyCode);
        return (jurisdiction.Id, agency.Id);
    }

    /// <summary>The step as a later start runs it: in a scope signed in as the demo admin, as <c>DemoDataset.SeedAsync</c> does.</summary>
    private async Task StartAgainAsync(Guid jurisdictionId, Guid agencyId)
    {
        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var admin = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoUserDefaults.AdminEmail)
                    ?? throw new InvalidOperationException("The demo admin is missing.");
        var principal = await sp.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(admin);
        var hostAuth = (IHostEnvironmentAuthenticationStateProvider)sp.GetRequiredService<AuthenticationStateProvider>();
        hostAuth.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));

        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoNibrsReportsTests));
        await DemoNibrsReports.EnsureSafelyAsync(sp, sp.GetRequiredService<AppDbContext>(), jurisdictionId, agencyId, logger);
    }

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

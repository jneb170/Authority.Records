using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's property against the NIBRS property rules (roadmap 1.10N PR 4d): every seeded incident passes them, through
/// the real host and the same view a clerk reads, and the next start adds nothing twice.
/// </summary>
public sealed class DemoPropertyNibrsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    /// <summary>
    /// The seeded Group A incidents with a property offense, and the Property Segments each reports (DE 14: DE 15 codes):
    /// the burglary's cash and medication stolen, the robbery's cash stolen and recovered, the marijuana and pipe seized,
    /// and the shoplifted goods stolen and recovered.
    /// </summary>
    private static readonly Dictionary<string, string[]> PropertyOffenses = new()
    {
        ["26-004512"] = ["7: 10, 20"],
        ["26-004588"] = ["5: 20", "7: 20"],
        ["26-004102"] = ["6: 10, 11"],
        ["26-004571"] = ["5: 08, 19", "7: 08, 19"],
    };

    [Fact]
    public async Task Every_seeded_incident_passes_the_property_rules_and_a_restart_adds_nothing()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        var incidents = await InScopeAsync(db => db.Incidents.IgnoreQueryFilters()
            .Where(i => i.JurisdictionId == jurisdictionId && !i.IsDeleted)
            .Select(i => new { i.Id, i.IncidentNum })
            .ToListAsync());
        var found = new List<string>();
        foreach (var incident in incidents)
        {
            var nibrs = await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{incident.Id}/nibrs"));
            found.AddRange(nibrs.GetProperty("findings").EnumerateArray()
                .Where(f => f.GetProperty("segment").GetString() == "Property")
                .Select(f => $"{incident.IncidentNum} {f.GetProperty("errorNumber").GetString()}: {f.GetProperty("message").GetString()}"));
        }

        // One warning, on purpose: the drug case's pipe is seized at $1, the value NIBRS takes when none is known, which the
        // FBI's data quality check 1318 flags (warnings never hold a report); the demo's first submission carries the state's
        // own 1318 on it (roadmap 1.15 PR 6b, DemoNibrsSubmissions).
        var pipe = Assert.Single(found);
        Assert.StartsWith("26-004102 1318: ", pipe, StringComparison.Ordinal);

        // The burglary passes every rule, not only the property ones. The robbery keeps findings outside this item: it is left
        // unfinished on purpose, its arrestee without DE 45 (601).
        var burglary = incidents.Single(i => i.IncidentNum == "26-004512").Id;
        Assert.Empty((await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{burglary}/nibrs"))).GetProperty("findings").EnumerateArray());

        // Each of them reports property: the check above would pass a report that had none to check.
        foreach (var (number, expected) in PropertyOffenses)
        {
            var id = incidents.Single(i => i.IncidentNum == number).Id;
            var nibrs = await JsonAsync(await clerk.GetAsync($"/api/v1/incidents/{id}/nibrs"));
            var segments = nibrs.GetProperty("property").GetProperty("segments").EnumerateArray()
                .Select(seg => $"{seg.GetProperty("lossType").GetString()}: " + string.Join(", ", seg.GetProperty("descriptions")
                    .EnumerateArray().Select(d => d.GetProperty("code").GetString()).Order(StringComparer.Ordinal)))
                .Order(StringComparer.Ordinal);
            Assert.Equal(expected, segments);
        }

        // The next start, as after a deploy that does not reset the demo: the index has items, so the property step adds
        // nothing twice and, with the reports approved, tries no change that would need an amendment.
        var before = await InvolvementsAsync(jurisdictionId);
        await StartAgainAsync();
        Assert.Equal(before, await InvolvementsAsync(jurisdictionId));

        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("Demo dataset", StringComparison.Ordinal));
    }

    private Task<int> InvolvementsAsync(Guid jurisdictionId) =>
        InScopeAsync(db => db.PropertyInvolvements.IgnoreQueryFilters().CountAsync(p => p.JurisdictionId == jurisdictionId));

    /// <summary>
    /// The next start of the app: the demo seeder's path for a database seeded already, as after a manual deploy. It adds no
    /// property to the approved reports (that would take an amendment), and says nothing about it.
    /// </summary>
    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoPropertyNibrsTests)));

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

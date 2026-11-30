using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.UI.Components;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The classic incident page's NIBRS section on the demo data, as the write-flow audit saw it (item 9), through the real
/// host. The demo agency's ORI (DE 1, <see cref="DemoDataset.DemoOri"/>): a fresh database gets the fictional ORI and the
/// NIBRS check accepts it (no error 101 or 059); a database still holding the placeholder the demo seeded before (a manual
/// deploy does not reset the demo) moves to it on its next start, without marking an accepted report changed; and an ORI an
/// administrator entered is kept. The robbery's FBI error 601 names its arrest as the arrestees panel links it. Its own
/// seeded host, as a test rewrites the setting.
/// </summary>
public sealed class DemoIncidentNibrsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    /// <summary>The 7-Eleven robbery, with an arrestee, and the park narcotics report the state accepted as it stands.</summary>
    private const string Robbery = "26-004588";
    private const string Narcotics = "26-004102";

    [Fact]
    public async Task The_demo_gets_its_fictional_ORI_and_an_old_database_moves_to_it_while_an_admins_is_kept()
    {
        Assert.Matches("^TX[A-Z0-9]{7}$", DemoDataset.DemoOri);
        Assert.NotEqual(DemoDataset.PlaceholderOri, DemoDataset.DemoOri);

        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        // A fresh database: the incidents report the demo ORI, and the check finds nothing wrong with it.
        Assert.Equal(DemoDataset.DemoOri, await StoredOriAsync(agencyId));
        foreach (var number in new[] { Robbery, Narcotics })
        {
            var nibrs = await NibrsAsync(clerk, number);
            Assert.Equal(DemoDataset.DemoOri, nibrs.GetProperty("administrative").GetProperty("ori").GetString());
            var errors = nibrs.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("errorNumber").GetString()).ToList();
            Assert.DoesNotContain("101", errors);
            Assert.DoesNotContain("059", errors);
        }

        Assert.Equal("Accepted", ReportStatus(await NibrsAsync(clerk, Narcotics)));

        // A database seeded before: it still holds the placeholder, and its report states were accepted under it. The next
        // start moves the setting, and the accepted report stays accepted (DE 1 is not part of the fingerprint).
        await InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AgencyOri)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, DemoDataset.PlaceholderOri)));
        await InScopeAsync(db => db.NibrsReportStates.IgnoreQueryFilters()
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.AcceptedOri, DemoDataset.PlaceholderOri)));
        var queueBefore = await QueueAsync(clerk);

        await StartAgainAsync();

        Assert.Equal(DemoDataset.DemoOri, await StoredOriAsync(agencyId));
        Assert.Equal(DemoDataset.DemoOri, (await NibrsAsync(clerk, Robbery)).GetProperty("administrative").GetProperty("ori").GetString());
        Assert.Equal("Accepted", ReportStatus(await NibrsAsync(clerk, Narcotics)));
        Assert.Equal(queueBefore, await QueueAsync(clerk));
        Assert.Single(await InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AgencyOri).ToListAsync()));

        // An ORI an administrator entered is the agency's: a later start leaves it.
        const string entered = "TXTEST001";
        await InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AgencyOri)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, entered)));
        await StartAgainAsync();
        Assert.Equal(entered, await StoredOriAsync(agencyId));

        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("agency configuration", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_robberys_error_601_names_its_arrest_as_the_arrestees_panel_links_it()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        var nibrs = await NibrsAsync(clerk, Robbery);
        var arrestee = Assert.Single(nibrs.GetProperty("arrestees").EnumerateArray());
        Assert.True(arrestee.GetProperty("canOpen").GetBoolean());
        var records = arrestee.GetProperty("records").EnumerateArray()
            .Select(r => new NibrsArrestRecordDto(
                Enum.Parse<NibrsArrestSourceKind>(r.GetProperty("kind").GetString()!), r.GetProperty("id").GetGuid(),
                r.GetProperty("number").GetString()!, r.GetProperty("isReportable").GetBoolean(), r.GetProperty("isPrimary").GetBoolean(),
                r.GetProperty("recordNumber").GetInt64()))
            .ToList();
        var arrest = Assert.Single(records);
        Assert.Equal((NibrsArrestSourceKind.Arrest, arrestee.GetProperty("recordId").GetGuid()), (arrest.Kind, arrest.Id));

        // The check's own wording, as the panel shows it under the row: the arrest's name in it is the one linked.
        var missing = nibrs.GetProperty("findings").EnumerateArray()
            .Single(f => f.GetProperty("errorNumber").GetString() == "601" && f.GetProperty("itemId").GetGuid() == arrest.Id);
        var message = missing.GetProperty("message").GetString()!;
        Assert.Contains("the arrest offense (DE 45)", message);
        var linked = Assert.Single(IncidentArresteesPanel.MessageParts(message, records), p => p.Record is not null);
        Assert.Equal(($"Arrest {arrest.Number}", arrest.RecordNumber), (linked.Text, linked.Record!.RecordNumber));
        Assert.Equal(message, string.Concat(IncidentArresteesPanel.MessageParts(message, records).Select(p => p.Text)));
    }

    private static string? ReportStatus(JsonElement nibrs) =>
        nibrs.GetProperty("reportStatus").GetProperty("status").GetString();

    private async Task<JsonElement> NibrsAsync(Api.ApiClient client, string incidentNum)
    {
        var id = await InScopeAsync(db => db.Incidents.IgnoreQueryFilters().Where(i => i.IncidentNum == incidentNum).Select(i => i.Id).SingleAsync());
        return await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}/nibrs"));
    }

    /// <summary>The work queue as the screen reads it, item by item.</summary>
    private static async Task<List<string>> QueueAsync(Api.ApiClient client) =>
        (await JsonAsync(await client.GetAsync("/api/v1/nibrs/queue"))).GetProperty("items").EnumerateArray().Select(i => i.GetRawText()).ToList();

    private Task<string?> StoredOriAsync(Guid agencyId) => InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
        .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.AgencyOri && !c.IsDeleted)
        .Select(c => c.Value)
        .SingleOrDefaultAsync());

    private async Task<(Guid JurisdictionId, Guid AgencyId)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        var agency = await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction.Id && a.Code == DemoUserDefaults.AgencyCode);
        return (jurisdiction.Id, agency.Id);
    }

    /// <summary>The next start of the app: the demo seeder's path for a database seeded already, as after a manual deploy.</summary>
    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoIncidentNibrsTests)));

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

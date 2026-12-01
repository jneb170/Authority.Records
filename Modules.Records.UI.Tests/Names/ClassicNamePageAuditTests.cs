using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Tests.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Names;

/// <summary>
/// The classic name page on the real host (roadmap 1.4's access audit): its protection order line (1.18) and its warrant
/// line (1.16) ask only once the page is interactive. The prerendered page, which an HTTP GET returns, asks neither, so
/// a view of the name writes each line's Search row once (from the circuit; see <c>NameProtectionOrdersTests</c> and
/// <c>ActiveWarrantsLineTests</c>), never a second time from the prerender.
/// </summary>
public sealed class ClassicNamePageAuditTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_prerendered_name_page_asks_neither_line_so_neither_search_is_audited_twice()
    {
        // An agency with its row in the accounts database, so the prerendered page resolves it and the officer holds its
        // permissions there; without one, the lines withhold themselves for want of an agency and the test proves nothing.
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync());
        using var officer = await host.SignedInAsync(officerAccount);
        var created = await JsonAsync(await officer.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = $"Prerender{Guid.NewGuid():N}", firstName = "Pat" }), HttpStatusCode.Created);
        var name = created.GetProperty("name");
        var (id, number) = (name.GetProperty("id").GetGuid(), name.GetProperty("recordNumber").GetInt64());
        // The premise: the officer may read both sections, so each line would ask if it did not wait for the circuit.
        await JsonAsync(await officer.GetAsync($"/api/v1/names/{id}/protection-orders"));
        await JsonAsync(await officer.GetAsync($"/api/v1/names/{id}/warrants"));

        var before = (await host.AuditRowsForAsync(officerAccount.UserId)).Select(r => r.Id).ToHashSet();
        var response = await officer.GetAsync($"/names/{number}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("name-protection-orders", html);
        Assert.DoesNotContain("person-warrants", html);
        var rows = (await host.AuditRowsForAsync(officerAccount.UserId)).Where(r => !before.Contains(r.Id)).ToList();
        // The page's own read of the person is recorded, so rows are being written for this view.
        Assert.Contains(rows, r => r.AggregateId == id);
        Assert.DoesNotContain(rows, r => r.RequestName is "GetProtectionOrdersForNameQuery" or "GetWarrantsForNameQuery");
    }

    /// <summary>A new agency in the test jurisdiction, with its row in the accounts database.</summary>
    private async Task<Guid> NewAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<global::Shared.Infrastructure.Persistence.AuthDbContext>();
        var code = Guid.NewGuid().ToString("N")[..6];
        var agency = global::Shared.Infrastructure.Identity.Agency.Create(ApiTestHost.JurisdictionId, $"Test PD {code}", code);
        accounts.Agencies.Add(agency);
        await accounts.SaveChangesAsync();
        return agency.Id;
    }
}

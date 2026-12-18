using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.UI.Tests.Api;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Names;

/// <summary>
/// The classic arrest page on the real host (roadmap 1.4's access audit): its warrant line (1.16) asks only once the page
/// is interactive. The prerendered page, which an HTTP GET returns, does not ask, so a view of the arrest writes the
/// line's Search row once (from the circuit; see <c>ActiveWarrantsLineTests</c>), never a second time from the prerender.
/// The classic name page carried this proof until it went in classic retirement B8; the arrest page is the line's last
/// host.
/// </summary>
public sealed class ClassicArrestPageAuditTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_prerendered_arrest_page_does_not_ask_the_warrant_line_so_its_search_is_not_audited_twice()
    {
        // An agency with its row in the accounts database, so the prerendered page resolves it and the officer holds its
        // permissions there; without one, the line withholds itself for want of an agency and the test proves nothing.
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync());
        using var officer = await host.SignedInAsync(officerAccount);
        var person = await CreatePersonAsync(officer, $"Prerender{Guid.NewGuid():N}");
        var arrest = await CreateArrestAsync(officer, person);
        var number = (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{arrest}"))).GetProperty("recordNumber").GetInt64();
        // The premise: the officer may read the arrestee's warrants, so the line would ask if it did not wait for the circuit.
        await JsonAsync(await officer.GetAsync($"/api/v1/names/{person}/warrants"));

        var before = (await host.AuditRowsForAsync(officerAccount.UserId)).Select(r => r.Id).ToHashSet();
        var response = await officer.GetAsync($"/arrests/{number}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("person-warrants", html);
        var rows = (await host.AuditRowsForAsync(officerAccount.UserId)).Where(r => !before.Contains(r.Id)).ToList();
        // The page's own read of the arrest is recorded, so rows are being written for this view.
        Assert.Contains(rows, r => r.AggregateId == arrest);
        Assert.DoesNotContain(rows, r => r.RequestName is "GetWarrantsForNameQuery");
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

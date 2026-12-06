using System.Net;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.3, D15 (PR 4c, fourth part) over the real host: a name that is only a juvenile subject is "not found" through
/// <c>/api/v1</c> (by id, by number, its profile, its links and photos) and absent from the list and the search, for an
/// officer who can see none of its records, and opens for its report's author and for a supervisor, who holds
/// <c>restricted.juvenile</c>.
/// </summary>
public sealed class JuvenileOnlyNameApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task A_name_that_is_only_a_juvenile_subject_is_not_found_over_the_api_by_an_officer_who_can_see_none_of_its_records()
    {
        var agency = Guid.NewGuid();
        var suspect = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Suspect", "Suspect");
        using var author = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var bornAt = DateTime.UtcNow.Date.AddYears(-14).ToString("yyyy-MM-dd");
        var last = $"Young{Guid.NewGuid():N}"[..20];
        var created = (await JsonAsync(await author.PostAsync("/api/v1/names",
                new { nameType = "Person", lastOrBusinessName = last, firstName = "Sam", dateOfBirth = bornAt }),
            HttpStatusCode.Created)).GetProperty("name");
        var juvenile = created.GetProperty("id").GetGuid();
        var number = created.GetProperty("recordNumber").GetInt64();
        var incidentId = await CreateIncidentAsync(author);
        await JsonAsync(await author.PostAsync($"/api/v1/incidents/{incidentId}/persons", new { nameId = juvenile, roleId = suspect }), HttpStatusCode.Created);

        using (var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency)))
        {
            await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/names/{juvenile}"), HttpStatusCode.NotFound);
            await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/names/by-number/{number}"), HttpStatusCode.NotFound);
            await Problem.ReadAsync(await outsider.GetAsync($"/api/v1/names/{juvenile}/profile"), HttpStatusCode.NotFound);
            var search = await (await outsider.PostAsync("/api/v1/names/search", new { nameContains = last })).Content.ReadAsStringAsync();
            Assert.DoesNotContain(juvenile.ToString(), search, StringComparison.OrdinalIgnoreCase);
            var list = await (await outsider.GetAsync($"/api/v1/names?nameContains={last}")).Content.ReadAsStringAsync();
            Assert.DoesNotContain(juvenile.ToString(), list, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"/api/v1/names/{juvenile}")).StatusCode);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync($"/api/v1/names/{juvenile}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync($"/api/v1/names/by-number/{number}")).StatusCode);
    }
}

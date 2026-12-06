using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The home page's open locks (<c>GET /api/v1/me/locks</c>, roadmap 2.2) over the real host: the signed-in user's own
/// locks only, each with when it was last renewed and when it lapses, released through the record's own release route (which
/// checks ownership), left out for a type the user cannot read, and audited as naming exactly the rows returned.
/// </summary>
public sealed class MyLocksApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/me/locks";

    [Fact]
    public async Task Lists_my_locks_with_their_times_and_nothing_of_a_colleagues()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer, "Bicycle taken from a porch");
        var name = await CreatePersonAsync(officer);
        var theirs = await CreateIncidentAsync(colleague);
        var unlocked = await CreateIncidentAsync(officer);
        var arrest = await CreateArrestAsync(officer, nameId: name);
        var citation = await CreateCitationAsync(officer, "Ran a red light");
        foreach (var url in new[] { $"/api/v1/incidents/{incident}/lock", $"/api/v1/names/{name}/lock", $"/api/v1/arrests/{arrest}/lock", $"/api/v1/citations/{citation}/lock" })
            Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await colleague.PostAsync($"/api/v1/incidents/{theirs}/lock")).StatusCode);

        var locks = (await JsonAsync(await officer.GetAsync(Route))).GetProperty("locks").EnumerateArray().ToList();

        Assert.Equal(new[] { incident, name, arrest, citation }.Order(), locks.Select(l => l.GetProperty("recordId").GetGuid()).Order());
        var row = Assert.Single(locks, l => l.GetProperty("recordId").GetGuid() == incident);
        Assert.Equal("Incident", row.GetProperty("recordType").GetString());
        Assert.Equal("Bicycle taken from a porch", row.GetProperty("description").GetString());
        var taken = Instant(row, "lockedAtUtc");
        Assert.InRange(taken, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(1));
        Assert.True(Instant(row, "expiresAtUtc") > taken);
        Assert.Equal("Pending", Assert.Single(locks, l => l.GetProperty("recordId").GetGuid() == citation).GetProperty("status").GetString());
        Assert.DoesNotContain(unlocked, locks.Select(l => l.GetProperty("recordId").GetGuid()));
        Assert.DoesNotContain(theirs, locks.Select(l => l.GetProperty("recordId").GetGuid()));
    }

    [Fact]
    public async Task Releasing_through_the_records_own_route_takes_it_off_the_list_and_a_colleague_cannot_release_it()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);

        Assert.True((await colleague.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity);
        Assert.Single((await JsonAsync(await officer.GetAsync(Route))).GetProperty("locks").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        Assert.Empty((await JsonAsync(await officer.GetAsync(Route))).GetProperty("locks").EnumerateArray());
    }

    [Fact]
    public async Task A_lock_past_the_agencys_timeout_is_not_listed()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.LockTimeoutSeconds, "1");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        await Task.Delay(TimeSpan.FromSeconds(2.5));

        Assert.Empty((await JsonAsync(await officer.GetAsync(Route))).GetProperty("locks").EnumerateArray());
    }

    [Fact]
    public async Task A_restricted_record_the_user_may_not_see_is_left_out()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var hidden = await CreateIncidentAsync(officer, "Restricted, no part in it");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/incidents/{hidden}/lock")).StatusCode);
        await host.RestrictRecordAsync(hidden, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);

        var body = await JsonAsync(await officer.GetAsync(Route));

        Assert.Empty(body.GetProperty("locks").EnumerateArray());
        Assert.DoesNotContain("no part in it", body.GetRawText());
    }

    [Fact]
    public async Task A_record_type_the_user_cannot_read_is_left_out()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var name = await CreatePersonAsync(officer);
        await officer.PostAsync($"/api/v1/incidents/{incident}/lock");
        await officer.PostAsync($"/api/v1/names/{name}/lock");
        // The agency then takes name reading away from officers: the lock they still hold is not listed.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead)]);

        var locks = (await JsonAsync(await officer.GetAsync(Route))).GetProperty("locks").EnumerateArray().ToList();

        Assert.Equal([incident], locks.Select(l => l.GetProperty("recordId").GetGuid()));
    }

    [Fact]
    public async Task A_role_without_records_read_is_refused_and_the_audit_row_names_exactly_the_rows_returned()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = await CreateIncidentAsync(officer);
        var unlocked = await CreateIncidentAsync(officer);
        var theirs = await CreateIncidentAsync(colleague);
        await officer.PostAsync($"/api/v1/incidents/{id}/lock");
        await colleague.PostAsync($"/api/v1/incidents/{theirs}/lock");
        await JsonAsync(await officer.GetAsync(Route));

        var row = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetMyLocksQuery");
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        var audited = JsonSerializer.Serialize(row);
        Assert.Contains(id.ToString(), audited, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(unlocked.ToString(), audited, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(theirs.ToString(), audited, StringComparison.OrdinalIgnoreCase);

        var other = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(other, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead)]);
        using var blocked = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, other));
        var refused = await Problem.ReadAsync(await blocked.GetAsync(Route), HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", Problem.Code(refused));
    }

    private static DateTime Instant(JsonElement row, string property) =>
        DateTime.SpecifyKind(DateTime.Parse(row.GetProperty(property).GetString()!, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
}

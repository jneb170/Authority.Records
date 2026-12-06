using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Pinned records (<c>/api/v1/me/pins</c>, roadmap 5.5) over the real host: a user pins what they may see, the list holds
/// their own pins only, and a record they can no longer see drops out of it without a word, while pinning one they cannot
/// see is refused exactly as opening it is. Each test uses an agency of its own.
/// </summary>
public sealed class PinsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/me/pins";

    private static string Pin(string type, Guid id) => $"{Route}/{type}/{id}";

    [Fact]
    public async Task A_user_pins_records_of_each_kind_and_sees_them_newest_first()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var arrest = await CreateArrestAsync(officer);
        var citation = await CreateCitationAsync(officer);
        var name = await CreatePersonAsync(officer, $"Pinned{Guid.NewGuid():N}");
        var location = await CreateLocationAsync(officer, $"12 Pinned {Guid.NewGuid():N}");
        var property = await CreatePropertyItemAsync(officer);
        var vehicle = await host.AddVehicleAsync(agency, null);

        (string Type, Guid Id)[] pins =
        [
            (PinnedRecordTypes.Incident, incident), (PinnedRecordTypes.Arrest, arrest), (PinnedRecordTypes.Citation, citation),
            (PinnedRecordTypes.Name, name), (PinnedRecordTypes.Location, location), (PinnedRecordTypes.PropertyItem, property),
            (PinnedRecordTypes.Vehicle, vehicle),
        ];
        foreach (var (type, id) in pins)
        {
            var put = await officer.PutAsync(Pin(type, id), new { });
            Assert.True(put.StatusCode == HttpStatusCode.NoContent, $"{type}: {put.StatusCode} {await put.Content.ReadAsStringAsync()}");
            await Task.Delay(5);
        }

        var list = await JsonAsync(await officer.GetAsync(Route));
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(pins.Select(p => p.Id).Reverse(), items.Select(i => i.GetProperty("recordId").GetGuid()));
        Assert.Equal(pins.Select(p => p.Type).Reverse(), items.Select(i => i.GetProperty("recordType").GetString()));
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.GetProperty("identifier").GetString())));
        Assert.StartsWith("Pinned", items.Single(i => i.GetProperty("recordType").GetString() == "Name").GetProperty("identifier").GetString());
        Assert.Equal("Draft", items.Single(i => i.GetProperty("recordType").GetString() == "Incident").GetProperty("status").GetString());

        foreach (var (type, id) in pins)
            Assert.True((await JsonAsync(await officer.GetAsync(Pin(type, id)))).GetProperty("pinned").GetBoolean());
    }

    [Fact]
    public async Task Pinning_twice_changes_nothing_and_unpinning_is_idempotent()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var route = Pin(PinnedRecordTypes.Incident, incident);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(route, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(route, new { })).StatusCode);
        Assert.Single((await JsonAsync(await officer.GetAsync(Route))).GetProperty("items").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync(route)).StatusCode);
        Assert.Empty((await JsonAsync(await officer.GetAsync(Route))).GetProperty("items").EnumerateArray());
        Assert.False((await JsonAsync(await officer.GetAsync(route))).GetProperty("pinned").GetBoolean());
    }

    [Fact]
    public async Task Pins_are_a_users_own()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var name = await CreatePersonAsync(officer, $"Mine{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Name, name), new { })).StatusCode);

        Assert.Empty((await JsonAsync(await colleague.GetAsync(Route))).GetProperty("items").EnumerateArray());
        Assert.False((await JsonAsync(await colleague.GetAsync(Pin(PinnedRecordTypes.Name, name)))).GetProperty("pinned").GetBoolean());
        // The colleague's unpin touches nothing of mine.
        Assert.Equal(HttpStatusCode.NoContent, (await colleague.DeleteAsync(Pin(PinnedRecordTypes.Name, name))).StatusCode);
        Assert.Single((await JsonAsync(await officer.GetAsync(Route))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_record_I_cannot_see_is_refused_as_opening_it_is_and_says_nothing_more()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var hidden = await CreateIncidentAsync(colleague, "Restricted, no part in it");
        await host.RestrictRecordAsync(hidden, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        var absent = Guid.NewGuid();

        var opened = await Problem.ReadAsync(await officer.GetAsync($"/api/v1/incidents/{hidden}"), HttpStatusCode.NotFound);
        var pinHidden = await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Incident, hidden), new { }), HttpStatusCode.NotFound);
        var pinAbsent = await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Incident, absent), new { }), HttpStatusCode.NotFound);

        Assert.Equal(Problem.Code(opened), Problem.Code(pinHidden));
        // Restricted and not there at all answer alike, down to the words.
        Assert.Equal(pinAbsent.GetProperty("detail").GetString(), pinHidden.GetProperty("detail").GetString());
        Assert.Equal(pinAbsent.GetProperty("title").GetString(), pinHidden.GetProperty("title").GetString());
        Assert.DoesNotContain("Restricted", pinHidden.GetRawText());
        Assert.Empty((await JsonAsync(await officer.GetAsync(Route))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_record_of_another_agency_is_refused_for_a_pin_and_its_status()
    {
        var agency = await NewAgencyAsync();
        var other = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, other));
        var theirs = await CreateIncidentAsync(elsewhere);

        await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Incident, theirs), new { }), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.GetAsync(Pin(PinnedRecordTypes.Incident, theirs)), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_pinned_record_the_user_can_no_longer_see_drops_out_of_the_list_and_is_not_pinned_for_them()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(colleague, "Restricted after the pin");
        var kept = await CreateIncidentAsync(colleague, "Stays visible");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Incident, incident), new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Incident, kept), new { })).StatusCode);

        await host.RestrictRecordAsync(incident, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);

        var list = await JsonAsync(await officer.GetAsync(Route));
        Assert.Equal([kept], list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("recordId").GetGuid()).ToList());
        Assert.DoesNotContain(incident.ToString(), list.GetRawText());
        Assert.DoesNotContain("Restricted", list.GetRawText());
        await Problem.ReadAsync(await officer.GetAsync(Pin(PinnedRecordTypes.Incident, incident)), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_record_type_the_user_may_not_read_is_neither_pinned_nor_listed()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var arrest = await CreateArrestAsync(officer);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Arrest, arrest), new { })).StatusCode);

        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.ArrestRead)]);

        Assert.Empty((await JsonAsync(await officer.GetAsync(Route))).GetProperty("items").EnumerateArray());
        await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Arrest, arrest), new { }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_role_without_records_read_is_refused_everywhere()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead)]);
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        var id = Guid.NewGuid();

        await Problem.ReadAsync(await officer.GetAsync(Route), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Incident, id), new { }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.DeleteAsync(Pin(PinnedRecordTypes.Incident, id)), HttpStatusCode.Forbidden);
        var requestRows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName is { } n && n.Contains("pin", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(requestRows.Count == 3, string.Join(",", requestRows.Select(r => r.RequestName)));
        Assert.All(requestRows, r => Assert.Equal(AuditOutcomes.Denied, r.Outcome));
    }

    [Fact]
    public async Task An_unknown_record_type_is_a_validation_error()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync()));

        await Problem.ReadAsync(await officer.PutAsync($"{Route}/Mugshot/{Guid.NewGuid()}", new { }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task At_most_twenty_five_records_are_pinned()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var locations = new List<Guid>();
        for (var i = 0; i < PinnedRecord.MaxPerUser + 1; i++)
            locations.Add(await CreateLocationAsync(officer));
        foreach (var id in locations.Take(PinnedRecord.MaxPerUser))
            Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Location, id), new { })).StatusCode);

        await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Location, locations[^1]), new { }), HttpStatusCode.UnprocessableEntity);
        // One pinned already is still a success at the limit.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Location, locations[0]), new { })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync(Pin(PinnedRecordTypes.Location, locations[0]))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Location, locations[^1]), new { })).StatusCode);
    }

    [Fact]
    public async Task The_audit_row_of_the_list_names_exactly_the_records_it_returned_and_a_refused_pin_names_the_record_asked_for()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var shown = await CreateIncidentAsync(officer);
        var hidden = await CreateIncidentAsync(colleague, "Restricted, no part in it");
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(Pin(PinnedRecordTypes.Incident, shown), new { })).StatusCode);
        await host.RestrictRecordAsync(hidden, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        await Problem.ReadAsync(await officer.PutAsync(Pin(PinnedRecordTypes.Incident, hidden), new { }), HttpStatusCode.NotFound);

        var returned = await JsonAsync(await officer.GetAsync(Route));
        Assert.Equal([shown], returned.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("recordId").GetGuid()).ToList());

        var rows = await host.AuditRowsForAsync(account.UserId);
        var list = Assert.Single(rows, r => r.RequestName == "GetMyPinsQuery");
        Assert.Equal(AuditOutcomes.Succeeded, list.Outcome);
        // One subject sits on the row itself; the list of one names exactly the record it showed.
        Assert.Equal(1, list.SubjectCount);
        Assert.Equal(shown, list.AggregateId);
        Assert.Contains(rows, r => r.RequestName == "PinRecordCommand" && r.Outcome == AuditOutcomes.Succeeded);
        var refused = Assert.Single(rows, r => r.RequestName == "PinRecordCommand" && r.Outcome == AuditOutcomes.NotFound);
        Assert.Equal(hidden, refused.AggregateId);
        Assert.Equal("Incident", refused.RecordType);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheRoutes()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        Assert.True(paths.TryGetProperty(Route, out _));
        Assert.True(paths.TryGetProperty($"{Route}/{{recordType}}/{{recordId}}", out var item));
        Assert.True(item.TryGetProperty("put", out _) && item.TryGetProperty("delete", out _) && item.TryGetProperty("get", out _));
    }

    private async Task<Guid> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}

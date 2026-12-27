using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Recently opened records (<c>/api/v1/me/recent</c>, roadmap 5.1) over the real host: the list is the signed-in user's own in the
/// agency they work in, a record they may not see is refused as opening it is, and one they can no longer see drops out of the list
/// without a word. What the list says of each kind of record, merged names, the limits and the cleanup are
/// <c>RecentRecordsTests</c>'. Each test uses an agency of its own.
/// </summary>
public sealed class RecentRecordsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/me/recent";

    private static string At(string type, Guid id) => $"{Route}/{type}/{id}";

    private static async Task OpenAsync(ApiClient user, string type, Guid id, string act = "Opened")
    {
        var put = await user.PutAsync(At(type, id), new { act });
        Assert.True(put.StatusCode == HttpStatusCode.NoContent, $"{type}: {put.StatusCode} {await put.Content.ReadAsStringAsync()}");
        await Task.Delay(5); // the list is sorted by when, and a clock may stand still between two requests
    }

    private static async Task<List<JsonElement>> ListAsync(ApiClient user, string query = "") =>
        [.. (await JsonAsync(await user.GetAsync(Route + query))).GetProperty("items").EnumerateArray()];

    private static IEnumerable<Guid> Ids(IEnumerable<JsonElement> items) => items.Select(i => i.GetProperty("recordId").GetGuid());

    [Fact]
    public async Task Records_of_each_kind_are_listed_the_latest_first_and_taken_off_one_by_one_or_all_at_once()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        (string Type, Guid Id)[] opened =
        [
            (PinnedRecordTypes.Incident, await CreateIncidentAsync(officer)),
            (PinnedRecordTypes.Arrest, await CreateArrestAsync(officer)),
            (PinnedRecordTypes.Citation, await CreateCitationAsync(officer)),
            (PinnedRecordTypes.Name, await CreatePersonAsync(officer, $"Recent{Guid.NewGuid():N}")),
            (PinnedRecordTypes.Location, await CreateLocationAsync(officer, $"12 Recent {Guid.NewGuid():N}")),
            (PinnedRecordTypes.PropertyItem, await CreatePropertyItemAsync(officer)),
            (PinnedRecordTypes.Vehicle, await host.AddVehicleAsync(agency, null)),
        ];
        foreach (var (type, id) in opened)
            await OpenAsync(officer, type, id);

        var items = await ListAsync(officer);
        Assert.Equal(opened.Select(o => o.Id).Reverse(), Ids(items));
        Assert.Equal(opened.Select(o => o.Type).Reverse(), items.Select(i => i.GetProperty("recordType").GetString()));
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.GetProperty("identifier").GetString())));
        Assert.Equal("Person", items.Single(i => i.GetProperty("recordType").GetString() == "Name").GetProperty("nameType").GetString());
        Assert.Equal(Ids(items).Take(2), Ids(await ListAsync(officer, "?take=2")));

        // Put into a form: at the top, as when opened.
        await OpenAsync(officer, opened[3].Type, opened[3].Id, act: "Used");
        Assert.Equal(opened[3].Id, Ids(await ListAsync(officer)).First());

        for (var i = 0; i < 2; i++) // the second time there is nothing left to take off
            Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync(At(opened[3].Type, opened[3].Id))).StatusCode);
        Assert.Equal(6, (await ListAsync(officer)).Count);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync(Route)).StatusCode);
        Assert.Empty(await ListAsync(officer));
    }

    [Fact]
    public async Task The_list_is_the_users_own_and_nobody_else_empties_it()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var name = await CreatePersonAsync(officer, $"Mine{Guid.NewGuid():N}");
        await OpenAsync(officer, PinnedRecordTypes.Name, name);

        Assert.Empty(await ListAsync(supervisor));
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync(At(PinnedRecordTypes.Name, name))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync(Route)).StatusCode);
        Assert.Equal([name], Ids(await ListAsync(officer)));
    }

    [Fact]
    public async Task A_record_I_cannot_see_is_refused_as_opening_it_is_and_nothing_is_kept()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync()));
        var hidden = await CreateIncidentAsync(colleague, "Restricted, no part in it");
        await host.RestrictRecordAsync(hidden, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        var theirs = await CreateIncidentAsync(elsewhere);

        var opened = await Problem.ReadAsync(await officer.GetAsync($"/api/v1/incidents/{hidden}"), HttpStatusCode.NotFound);
        var noted = new List<JsonElement>();
        foreach (var id in new[] { hidden, theirs, Guid.NewGuid() })
            noted.Add(await Problem.ReadAsync(await officer.PutAsync(At(PinnedRecordTypes.Incident, id), new { act = "Opened" }), HttpStatusCode.NotFound));

        // Restricted, another agency's and not there at all answer alike, down to the words.
        Assert.All(noted, n => Assert.Equal(Problem.Code(opened), Problem.Code(n)));
        Assert.Single(noted.Select(n => n.GetProperty("detail").GetString()).Distinct());
        Assert.Single(noted.Select(n => n.GetProperty("title").GetString()).Distinct());
        Assert.Empty(await ListAsync(officer));

        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == "NoteRecentRecordCommand").ToList();
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal((AuditOutcomes.NotFound, "Incident"), (r.Outcome, r.RecordType)));
    }

    [Fact]
    public async Task A_record_the_user_can_no_longer_see_drops_out_without_a_word()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var restricted = await CreateIncidentAsync(colleague, "Restricted after it was opened");
        var kept = await CreateIncidentAsync(colleague, "Stays visible");
        await OpenAsync(officer, PinnedRecordTypes.Incident, kept);
        await OpenAsync(officer, PinnedRecordTypes.Incident, restricted);

        await host.RestrictRecordAsync(restricted, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);

        foreach (var query in new[] { "", "?take=1", "?pinned=true" })
        {
            var answer = (await JsonAsync(await officer.GetAsync(Route + query))).GetRawText();
            Assert.Contains(kept.ToString(), answer);
            Assert.DoesNotContain(restricted.ToString(), answer);
            Assert.DoesNotContain("restrict", answer, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task A_role_without_records_read_is_refused_everywhere()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead)]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var id = Guid.NewGuid();

        await Problem.ReadAsync(await officer.GetAsync(Route), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.PutAsync(At(PinnedRecordTypes.Incident, id), new { act = "Opened" }), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.DeleteAsync(At(PinnedRecordTypes.Incident, id)), HttpStatusCode.Forbidden);
        await Problem.ReadAsync(await officer.DeleteAsync(Route), HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("Mugshot", "Opened")]
    [InlineData("Incident", "Printed")]
    public async Task An_unknown_record_type_or_act_is_a_bad_request(string type, string act)
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync()));

        await Problem.ReadAsync(await officer.PutAsync(At(type, Guid.NewGuid()), new { act }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await officer.GetAsync($"{Route}?take=0"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task What_was_done_must_be_said_and_in_a_word()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, await NewAgencyAsync()));
        var place = await CreateLocationAsync(officer, $"14 Recent {Guid.NewGuid():N}");

        await Problem.ReadAsync(await officer.PutAsync(At(PinnedRecordTypes.Location, place), new { }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await officer.PutAsync(At(PinnedRecordTypes.Location, place), new { act = 0 }), HttpStatusCode.BadRequest);

        Assert.Empty(await ListAsync(officer));
    }

    private async Task<Guid> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}

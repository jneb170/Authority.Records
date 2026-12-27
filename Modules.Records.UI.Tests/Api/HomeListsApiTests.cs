using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The home page's notifications and to-do list (<c>/api/v1/me/notices</c> and <c>/api/v1/me/to-dos</c>, roadmap 4.4) over the real host:
/// both are the signed-in user's own in the agency they work in, and a notice about a record they may no longer see drops out without a
/// word. Who is told what is <c>WorkNoticesTests</c>', the list's limits and days <c>OwnToDosTests</c>'. Each test uses an agency of its own.
/// </summary>
public sealed class HomeListsApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Notices = "/api/v1/me/notices";
    private const string ToDos = "/api/v1/me/to-dos";

    private static async Task<List<JsonElement>> ItemsAsync(ApiClient user, string url) =>
        [.. (await JsonAsync(await user.GetAsync(url))).GetProperty("items").EnumerateArray()];

    private static string UpTo(JsonElement notice) => "upTo=" + Uri.EscapeDataString(notice.GetProperty("happenedAtUtc").GetString()!);

    /// <summary>A report of the officer's, sent in and returned by the supervisor.</summary>
    private static async Task<Guid> ReturnedAsync(ApiClient officer, ApiClient supervisor)
    {
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { }))).GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Say where the witness stood." }));
        return id;
    }

    [Fact]
    public async Task What_happened_to_a_users_work_is_told_to_them_and_cleared_one_by_one_or_all_at_once()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var sergeant = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(sergeant);
        var (first, second, third) = (await ReturnedAsync(officer, supervisor), await ReturnedAsync(officer, supervisor), await ReturnedAsync(officer, supervisor));

        Assert.Empty(await ItemsAsync(supervisor, Notices));
        var answer = await JsonAsync(await officer.GetAsync($"{Notices}?take=2"));
        Assert.Equal((3, 30), (answer.GetProperty("totalCount").GetInt32(), answer.GetProperty("keptDays").GetInt32()));
        var told = answer.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([third, second], told.Select(n => n.GetProperty("recordId").GetGuid()));
        Assert.All(told, n => Assert.Equal((WorkNoticeKinds.Returned, PinnedRecordTypes.Incident, sergeant.DisplayName),
            (n.GetProperty("kind").GetString(), n.GetProperty("recordType").GetString(), n.GetProperty("byName").GetString())));
        // What the reviewer wrote is the report's to show.
        Assert.DoesNotContain("witness", answer.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Nobody clears another's; one's own as often as they like.
        var one = $"{Notices}/{told[1].GetProperty("id").GetGuid()}?{UpTo(told[1])}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync(one)).StatusCode);
        Assert.Equal(3, (await ItemsAsync(officer, Notices)).Count);
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync(one)).StatusCode);
        Assert.Equal([third, first], (await ItemsAsync(officer, Notices)).Select(n => n.GetProperty("recordId").GetGuid()));

        // What came after the newest one the user has seen stays.
        var fourth = await ReturnedAsync(officer, supervisor);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{Notices}?{UpTo(told[0])}")).StatusCode);
        Assert.Equal([fourth], (await ItemsAsync(officer, Notices)).Select(n => n.GetProperty("recordId").GetGuid()));

        await Problem.ReadAsync(await officer.DeleteAsync(Notices), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await officer.GetAsync($"{Notices}?take=0"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_notice_about_a_record_restricted_since_drops_out_without_a_word()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var (kept, restricted) = (await ReturnedAsync(officer, supervisor), await ReturnedAsync(officer, supervisor));

        await host.RestrictRecordAsync(restricted, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);

        foreach (var query in new[] { "", "?take=1" })
        {
            var answer = await JsonAsync(await officer.GetAsync(Notices + query));
            Assert.Equal(1, answer.GetProperty("totalCount").GetInt32());
            Assert.Equal(kept, Assert.Single(answer.GetProperty("items").EnumerateArray()).GetProperty("recordId").GetGuid());
            Assert.DoesNotContain(restricted.ToString(), answer.GetRawText());
            Assert.DoesNotContain("restrict", answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task To_dos_are_the_users_own_and_what_they_say_is_in_no_audit_row()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        using var administrator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));

        var added = await JsonAsync(await officer.PostAsync(ToDos, new { text = " Call the Zimmerbach witness back " }));
        Assert.Equal("Call the Zimmerbach witness back", added.GetProperty("text").GetString());
        var one = $"{ToDos}/{added.GetProperty("id").GetGuid()}";

        // Nobody else has it in their list, ticks it off or brings it back.
        Assert.Empty(await ItemsAsync(administrator, ToDos));
        Assert.Equal(HttpStatusCode.NoContent, (await administrator.PutAsync(one, new { done = true })).StatusCode);
        await Problem.ReadAsync(await administrator.PutAsync(one, new { done = false }), HttpStatusCode.NotFound);
        Assert.Single(await ItemsAsync(officer, ToDos));

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(one, new { done = true })).StatusCode);
        Assert.Empty(await ItemsAsync(officer, ToDos));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.PutAsync(one, new { done = false })).StatusCode);
        Assert.Single(await ItemsAsync(officer, ToDos));

        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName?.Contains("ToDo") == true).ToList();
        Assert.Contains(rows, r => r.RequestName == "AddToDoCommand");
        Assert.DoesNotContain("Zimmerbach", JsonSerializer.Serialize(rows), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_empty_to_do_is_a_bad_request_and_an_agency_that_keeps_no_lists_offers_none()
    {
        var agency = Guid.NewGuid();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await Problem.ReadAsync(await officer.PostAsync(ToDos, new { text = "  " }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await officer.PostAsync(ToDos, new { }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await officer.PutAsync($"{ToDos}/{Guid.NewGuid()}", new { }), HttpStatusCode.BadRequest);

        await host.SetAgencySettingAsync(agency, ConfigurationKeys.OwnToDoDays, "0");
        Assert.False((await JsonAsync(await officer.GetAsync(ToDos))).GetProperty("offered").GetBoolean());
        await RefusedAsync(officer);
    }

    /// <summary>Visitors past the hourly number of accounts share one, and would read each other's.</summary>
    [Fact]
    public async Task The_shared_demo_account_has_no_to_do_list()
    {
        using var demo = await host.SignedInAsync(
            await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid(), email: DemoUserMatching.DefaultDemoEmail));
        Assert.False((await JsonAsync(await demo.GetAsync(ToDos))).GetProperty("offered").GetBoolean());
        await RefusedAsync(demo);
    }

    private static async Task RefusedAsync(ApiClient user)
    {
        var refused = await Problem.ReadAsync(await user.PostAsync(ToDos, new { text = "Return the radio" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("to-do.not-offered", Problem.Code(refused));
        Assert.Empty(await ItemsAsync(user, ToDos));
    }

    [Fact]
    public async Task A_role_without_records_read_is_refused_everywhere()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead)]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        const string upTo = "upTo=2026-12-01T18:00:00Z";

        foreach (var answer in new[]
                 {
                     await officer.GetAsync(Notices), await officer.DeleteAsync($"{Notices}?{upTo}"),
                     await officer.DeleteAsync($"{Notices}/{Guid.NewGuid()}?{upTo}"), await officer.GetAsync(ToDos),
                     await officer.PostAsync(ToDos, new { text = "Return the radio" }), await officer.PutAsync($"{ToDos}/{Guid.NewGuid()}", new { done = true }),
                 })
            await Problem.ReadAsync(answer, HttpStatusCode.Forbidden);
    }
}

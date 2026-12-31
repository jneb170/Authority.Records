using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// An account from before both names were required can have an email for a name. Through the HTTP API over the real host:
/// the name lookups and pickers treat it as an account with no name, so that no email is told as a name. Its sign-in is
/// unchanged, and whoever manages users still tells it from another one.
/// </summary>
public sealed class EmailAsNameApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Unnamed = "User without a name";

    private static Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) =>
        ApiRecords.JsonAsync(response, expected);

    private static async Task<List<JsonElement>> ListAsync(ApiClient client, string url) =>
        (await JsonAsync(await client.GetAsync(url))).EnumerateArray().ToList();

    private static List<Guid> Ids(IEnumerable<JsonElement> people) => people.Select(p => p.GetProperty("userId").GetGuid()).ToList();

    private async Task<Guid> AgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency);
        return agency;
    }

    /// <summary>An officer whose first name is an email that is no longer the account's, as an old account can have.</summary>
    private async Task<(TestAccount Account, string Name)> OldAccountAsync(Guid agency, string role = RoleNames.Officer)
    {
        var account = await host.CreateUserAsync(role, agency);
        var name = $"former-{account.Email}";
        await host.NameUserAsync(account.UserId, name, string.Empty);
        return (account, name);
    }

    [Fact]
    public async Task The_lookups_and_the_officer_and_access_list_pickers_name_nobody_by_an_email()
    {
        var agency = await AgencyAsync();
        var (old, name) = await OldAccountAsync(agency);
        var half = await host.CreateUserAsync(RoleNames.Officer, agency);
        await host.NameUserAsync(half.UserId, "Pat", half.Email);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var client = await host.SignedInAsync(officer);
        using var restricting = await host.SignedInAsync(supervisor);

        var names = await JsonAsync(await client.GetAsync($"/api/v1/users/display-names?ids={old.UserId}&ids={half.UserId}&ids={officer.UserId}"));
        Assert.Equal([(officer.UserId.ToString(), officer.DisplayName)], names.EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)));

        foreach (var url in new[] { "/api/v1/incidents/officer-choices", "/api/v1/arrests/officer-choices", "/api/v1/field-contacts/officer-choices" })
        {
            var choices = await ListAsync(client, url);
            Assert.Contains(officer.UserId, Ids(choices));
            Assert.DoesNotContain(old.UserId, Ids(choices));
            Assert.DoesNotContain(half.UserId, Ids(choices));
        }

        var listed = (await JsonAsync(await restricting.GetAsync("/api/v1/records/access-list-choices"))).GetProperty("users").EnumerateArray().ToList();
        Assert.Contains(officer.UserId, Ids(listed));
        Assert.DoesNotContain(old.UserId, Ids(listed));
        Assert.DoesNotContain(half.UserId, Ids(listed));

        // The reads behind them, for the lists that are built on them.
        using var scope = host.Services.CreateScope();
        var directory = (await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(agency))
            .ToDictionary(u => u.UserId);
        // Whoever manages users is still shown the name as the account holds it, to tell such accounts apart.
        Assert.Equal((false, name), (directory[old.UserId].HasName, directory[old.UserId].DisplayName));
        Assert.Equal((false, $"Pat {half.Email}"), (directory[half.UserId].HasName, directory[half.UserId].DisplayName));
        Assert.True(directory[officer.UserId].HasName);
    }

    [Fact]
    public async Task An_officer_with_an_email_for_a_name_is_named_on_no_new_record_by_it()
    {
        var agency = await AgencyAsync();
        var (old, name) = await OldAccountAsync(agency);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);

        // Named by somebody else: refused, as an account with no name is.
        var created = await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description = "Theft from a vehicle" }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var number = created.GetProperty("details").GetProperty("incidentNum").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        var refused = await Problem.ReadAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum = number, description = "Theft from a vehicle",
            officers = new object[] { new { role = "Reporting", userId = officer.UserId }, new { role = "Assisting", userId = old.UserId } },
        }), (HttpStatusCode)422);
        Assert.Equal("officers.user.unnamed", Problem.Code(refused));

        // Naming themselves by creating a report or a citation.
        using var own = await host.SignedInAsync(old);
        var report = await JsonAsync(await own.PostAsync("/api/v1/incidents", new { description = "Loose dog" }), HttpStatusCode.Created);
        Assert.Equal("Unnamed user", Assert.Single(report.GetProperty("officers").EnumerateArray()).GetProperty("name").GetString());
        Assert.DoesNotContain(name, report.GetProperty("officers").GetRawText(), StringComparison.OrdinalIgnoreCase);

        var citation = await JsonAsync(await own.GetAsync($"/api/v1/citations/{await ApiRecords.CreateCitationAsync(own)}"));
        Assert.DoesNotContain(name, citation.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(old.Email, citation.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_case_assignees_and_the_caseload_name_them_by_the_email_only_to_whoever_manages_users()
    {
        var agency = await AgencyAsync();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        // Two accounts whose emails for names sort against their ids, so that an order an email decided would show.
        var pair = new[] { await host.CreateUserAsync(RoleNames.Officer, agency), await host.CreateUserAsync(RoleNames.Officer, agency) }
            .OrderBy(a => a.UserId).ToArray();
        var (old, name) = (pair[0], $"zz-{pair[0].Email}");
        await host.NameUserAsync(old.UserId, name, string.Empty);
        await host.NameUserAsync(pair[1].UserId, $"aa-{pair[1].Email}", string.Empty);
        var blank = await host.CreateUserAsync(RoleNames.Officer, agency);
        await host.ClearUserNamesAsync(blank.UserId);
        // Somebody who still holds a case here and is no longer a member.
        var former = await host.CreateUserAsync(RoleNames.Officer, await AgencyAsync());
        await host.NameUserAsync(former.UserId, former.Email, string.Empty);
        await host.AddMembershipAsync(former.UserId, agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.InvestigationsSupervisor, agency));
        using var own = await host.SignedInAsync(old);

        var incidentId = await ApiRecords.CreateCompleteIncidentAsync(admin, "Burglary of a building");
        await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        var caseId = (await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incidentId}/case"), HttpStatusCode.Created))
            .GetProperty("summary").GetProperty("id").GetGuid();
        await JsonAsync(await admin.PostAsync($"/api/v1/cases/{caseId}/assign", new { investigatorUserId = former.UserId }));
        await host.RemoveMembershipAsync(former.UserId, agency);

        foreach (var (client, told) in new[] { (admin, true), (supervisor, false) })
        {
            foreach (var (url, id, property) in new[]
                     {
                         ("/api/v1/cases/assignees", "userId", "displayName"), ("/api/v1/cases/caseload", "investigatorUserId", "investigatorName"),
                     })
            {
                var people = (await ListAsync(client, url))
                    .Select(p => (Id: p.GetProperty(id).GetGuid(), Name: p.GetProperty(property).GetString()!)).ToList();
                var byId = people.ToDictionary(p => p.Id, p => p.Name);
                Assert.Equal((told ? name : Unnamed, told ? blank.Email : Unnamed), (byId[old.UserId], byId[blank.UserId]));
                if (url.EndsWith("caseload", StringComparison.Ordinal))
                    Assert.Equal($"{(told ? former.Email : Unnamed)} (cannot hold cases)", byId[former.UserId]);
                // Rows that read the same are in no order an email decides: these three hold no case, so no count orders them either.
                if (!told)
                    Assert.Equal(people.Where(p => p.Name == Unnamed).Select(p => p.Id).Order(),
                        people.Where(p => p.Name == Unnamed).Select(p => p.Id));
            }
        }

        // Their own place in the picker, where they are "You".
        var mine = (await ListAsync(own, "/api/v1/cases/assignees"))[0];
        Assert.Equal((old.UserId, Unnamed), (mine.GetProperty("userId").GetGuid(), mine.GetProperty("displayName").GetString()));
    }

    [Fact]
    public async Task A_reports_investigator_choices_call_them_somebody_without_a_name_not_a_former_user()
    {
        var agency = await AgencyAsync();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        var (old, _) = await OldAccountAsync(agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var incidentId = await ApiRecords.CreateCompleteIncidentAsync(admin, "Criminal mischief");
        await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        var caseId = (await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incidentId}/case"), HttpStatusCode.Created))
            .GetProperty("summary").GetProperty("id").GetGuid();
        await JsonAsync(await admin.PostAsync($"/api/v1/cases/{caseId}/assign", new { investigatorUserId = old.UserId }));
        await host.BuildReportFactsAsync();

        var chosen = Assert.Single(await ListAsync(supervisor, "/api/v1/reports/investigators"));

        Assert.Equal((old.UserId.ToString("D"), Unnamed), (chosen.GetProperty("key").GetString(), chosen.GetProperty("label").GetString()));
    }

    [Fact]
    public async Task The_code_matching_and_a_records_access_list_name_them_by_the_email_only_to_whoever_manages_users()
    {
        var agency = await AgencyAsync();
        var (old, name) = await OldAccountAsync(agency);
        // A member from another jurisdiction, whose accounts this agency's administrator does not manage.
        var elsewhere = await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid());
        await host.NameUserAsync(elsewhere.UserId, $"other-{elsewhere.Email}", string.Empty);
        await host.AddMembershipAsync(elsewhere.UserId, agency);
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var auditor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Auditor, agency));
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);

        var connection = (await JsonAsync(await admin.PostAsync("/api/v1/interfaces/connections",
            new { connectorKey = "cad-file-import", name = "Dispatch" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        foreach (var (client, told) in new[] { (admin, true), (auditor, false) })
        {
            var codes = (await ListAsync(client, $"/api/v1/interfaces/connections/{connection}/crosswalks"))
                .SelectMany(l => l.GetProperty("ourCodes").EnumerateArray())
                .ToLookup(c => c.GetProperty("value").GetString()!, c => c.GetProperty("label").GetString());
            Assert.Equal(told ? name : "A user with no name", Assert.Single(codes[old.UserId.ToString("D")]));
            Assert.Equal("A user with no name", Assert.Single(codes[elsewhere.UserId.ToString("D")]));
        }

        // Whoever manages users and also restricts records: a supervisor who is an administrator too.
        var managerAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        await JsonAsync(await admin.PostAsync($"/api/v1/personnel/{managerAccount.UserId}/roles",
            new { role = RoleNames.Admin, startsOn = await host.AgencyTodayAsync(agency), confirmRestrictedAccess = true }), HttpStatusCode.Created);
        using var manager = await host.SignedInAsync(managerAccount);

        var incidentId = await ApiRecords.CreateIncidentAsync(supervisor);
        var url = $"/api/v1/records/incidents/{incidentId}";
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"{url}/restrictions", new { category = "Sensitive", reason = "Informant" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"{url}/access-list",
            new { userIds = new[] { old.UserId, supervisorAccount.UserId, managerAccount.UserId }, unitIds = Array.Empty<Guid>() })).StatusCode);
        foreach (var (client, told) in new[] { (manager, true), (supervisor, false) })
        {
            var listed = (await JsonAsync(await client.GetAsync($"{url}/restrictions"))).GetProperty("users").EnumerateArray()
                .Single(u => u.GetProperty("userId").GetGuid() == old.UserId);
            Assert.Equal(told ? name : "Unknown user", listed.GetProperty("name").GetString());
        }

        // Somebody on the list who has since left: the refusal names them as the list does.
        var leaving = await host.CreateUserAsync(RoleNames.Officer, await AgencyAsync());
        var leavingName = $"gone-{leaving.Email}";
        await host.NameUserAsync(leaving.UserId, leavingName, string.Empty);
        await host.AddMembershipAsync(leaving.UserId, agency);
        var list = new { userIds = new[] { old.UserId, supervisorAccount.UserId, managerAccount.UserId, leaving.UserId }, unitIds = Array.Empty<Guid>() };
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"{url}/access-list", list)).StatusCode);
        await host.RemoveMembershipAsync(leaving.UserId, agency);
        foreach (var (client, told) in new[] { (manager, true), (supervisor, false) })
        {
            var refused = await Problem.ReadAsync(await client.PutAsync($"{url}/access-list", list), HttpStatusCode.BadRequest);
            Assert.Contains($"{(told ? leavingName : "Somebody on the list")} is no longer a user of your agency.", refused.GetRawText());
            Assert.Equal(told, refused.GetRawText().Contains(leavingName, StringComparison.OrdinalIgnoreCase));
        }
    }
}

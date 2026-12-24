using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Narratives.Templates;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 3.11 PR 13c over the real host: Super clears, unread, the narrative templates of somebody who was a jurisdiction
/// administrator; nobody else may, and Super clears nobody else's.
/// </summary>
public sealed class FormerAdministratorApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/installation/former-administrators";
    private const string List = Route + "/narrative-templates";
    private static string Of(TestAccount account) => $"{Route}/{account.UserId}/narrative-templates";

    private Task<TestAccount> SuperAsync() => host.CreateUserAsync(RoleNames.Super, Guid.Empty);

    /// <summary>Somebody who keeps one narrative template of their own.</summary>
    private async Task<TestAccount> KeeperAsync(string role, Guid agencyId)
    {
        var account = await host.CreateUserAsync(role, agencyId);
        using var theirs = await host.SignedInAsync(account);
        var kept = await theirs.PostAsync("/api/v1/me/narrative-templates",
            new { name = "Marker name", offenseCodes = Array.Empty<string>(), text = "Marker text" });
        Assert.Equal(HttpStatusCode.Created, kept.StatusCode);
        return account;
    }

    private async Task TakeRoleAwayAsync(TestAccount account, string role)
    {
        using var scope = host.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IUserRoleStore>().SetRolesAsync(account.UserId, [role], []));
    }

    private static async Task<List<JsonElement>> ListedAsync(ApiClient client)
    {
        var response = await client.GetAsync(List);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json)).EnumerateArray()];
    }

    private static bool Names(JsonElement row, TestAccount account) => row.GetProperty("userId").GetGuid() == account.UserId;

    private async Task<int> KeptAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IPeoplesOwnTemplates>().CountAsync(account.UserId, default);
    }

    [Fact]
    public async Task Super_deletes_unread_what_a_jurisdiction_administrator_kept_once_their_role_is_gone()
    {
        var administrator = await KeeperAsync(RoleNames.Admin, Guid.Empty);
        var colleague = await KeeperAsync(RoleNames.Admin, Guid.Empty);
        var superAccount = await SuperAsync();
        using var super = await host.SignedInAsync(superAccount);

        // While they are one, the templates are theirs, and Super is not told that there are any.
        Assert.DoesNotContain(await ListedAsync(super), r => Names(r, administrator));
        Assert.Equal("narrative-template.still-writes",
            Problem.Code(await Problem.ReadAsync(await super.DeleteAsync(Of(administrator)), HttpStatusCode.UnprocessableEntity)));

        await TakeRoleAwayAsync(administrator, RoleNames.Admin);
        var row = Assert.Single(await ListedAsync(super), r => Names(r, administrator));
        Assert.Equal(["count", "email", "jurisdiction", "name", "userId"], row.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(1, row.GetProperty("count").GetInt32());
        Assert.DoesNotContain("Marker", row.GetRawText());

        Assert.Equal(HttpStatusCode.NoContent, (await super.DeleteAsync(Of(administrator))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await super.DeleteAsync(Of(administrator))).StatusCode); // none left: nothing to refuse
        Assert.DoesNotContain(await ListedAsync(super), r => Names(r, administrator));
        Assert.Equal((0, 1), (await KeptAsync(administrator), await KeptAsync(colleague)));

        var rows = await host.AuditRowsOfAsync(superAccount.UserId);
        var requests = rows.Where(r => r.Category == AuditCategories.Of(AuditKind.Admin)).ToList();
        // The refused one and the one that found none left; the one that deleted is the change row below.
        Assert.Equal(2, requests.Count(r => r.RequestName == nameof(DeleteFormerAdministratorTemplatesCommand)));
        var looks = requests.Where(r => r.RequestName == nameof(GetFormerAdministratorTemplatesQuery)).ToList();
        Assert.Equal(3, looks.Count);
        // Each look names whom it showed: this person in the one between losing the role and the delete. A row about one person
        // names them itself, one about several lists them, and how many there are depends on the tests that ran before.
        var shown = new List<Guid?>();
        foreach (var look in looks)
            shown.AddRange(look.SubjectCount == 1 ? [look.AggregateId] : (await host.AuditSubjectsAsync(look.Id)).Select(s => s.RecordId));
        Assert.Single(shown, administrator.UserId);
        Assert.DoesNotContain(colleague.UserId, shown);
        // One change row, in no agency's trail and no region's: Super's log holds it.
        var change = Assert.Single(rows, r => r.Message == "1 own narrative template deleted unread by user administration.");
        Assert.Equal((administrator.UserId, null, null), (change.AggregateId, change.JurisdictionId, change.AgencyId));
        Assert.DoesNotContain("Marker", change.Payload);
    }

    [Fact]
    public async Task An_agencys_people_are_its_administrators_to_clear_not_Supers()
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency);
        var officer = await KeeperAsync(RoleNames.Officer, agency);
        await TakeRoleAwayAsync(officer, RoleNames.Officer);
        using var super = await host.SignedInAsync(await SuperAsync());

        Assert.DoesNotContain(await ListedAsync(super), r => Names(r, officer));
        await Problem.ReadAsync(await super.DeleteAsync(Of(officer)), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await super.DeleteAsync($"{Route}/{Guid.NewGuid()}/narrative-templates"), HttpStatusCode.NotFound);
        Assert.Equal(1, await KeptAsync(officer));

        // And Super still holds no agency administrator's power over them.
        Assert.Equal(HttpStatusCode.Forbidden, (await super.DeleteAsync($"/api/v1/users/{officer.UserId}/narrative-templates")).StatusCode);
    }

    [Theory]
    [InlineData(RoleNames.Admin, true)] // another administrator of the jurisdiction
    [InlineData(RoleNames.Admin, false)] // an agency's
    [InlineData(RoleNames.Supervisor, false)]
    public async Task Nobody_else_may_ask_or_delete(string role, bool ofNoAgency)
    {
        var administrator = await KeeperAsync(RoleNames.Admin, Guid.Empty);
        await TakeRoleAwayAsync(administrator, RoleNames.Admin);
        using var user = await host.SignedInAsync(await host.CreateUserAsync(role, ofNoAgency ? Guid.Empty : ApiTestHost.AgencyA));

        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(List)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync(Of(administrator))).StatusCode);
        Assert.Equal(1, await KeptAsync(administrator));

        using var visitor = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync(List)).StatusCode);
    }
}

using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.5 PR 7b (D19; CJIS IA-11, AC-6(1)) through the real host: an administrator's change sent more than 15 minutes after
/// the password was given is refused 401 <c>reauthentication-required</c> with nothing done, and the same request works once
/// <c>POST /api/v1/auth/reauthenticate</c> has taken the password. Reading, other people's work and people who may not make the
/// change are never asked.
/// </summary>
public sealed class ReauthenticationApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Reauthenticate = "/api/v1/auth/reauthenticate";

    [Fact]
    public async Task A_change_after_the_window_does_nothing_until_the_password_is_given_and_then_works_as_sent()
    {
        var target = await host.CreateUserAsync(RoleNames.Officer);
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        var route = $"/api/v1/users/{target.UserId}/password-reset";
        await AgeAsync(admin, TimeSpan.FromMinutes(16));

        var problem = await AskedAsync(await client.PostAsync(route));
        // For a page loaded before the deploy, which can't ask: its words say what to do.
        Assert.Contains("reload the page", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Null(await PasswordChangeRequiredAsync(target));
        var refused = Assert.Single(await host.AuditRowsForAsync(admin.UserId), r => r.Outcome == AuditOutcomes.Denied);
        Assert.Equal(AuditCategories.Of(AuditKind.Admin), refused.Category);
        Assert.StartsWith("Refused (password not confirmed): ", refused.Message, StringComparison.Ordinal);

        // Still signed in, and still able to read.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/users/{target.UserId}")).StatusCode);

        // A wrong password opens nothing.
        Assert.Equal("sign-in-failed", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync(Reauthenticate, new { password = "Wrong-Harbor-Lantern-7" }), HttpStatusCode.Unauthorized)));
        await AskedAsync(await client.PostAsync(route));

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Reauthenticate, new { password = ApiTestHost.Password })).StatusCode);
        Assert.True((await client.PostAsync(route)).IsSuccessStatusCode);
        Assert.NotNull(await PasswordChangeRequiredAsync(target));
    }

    [Fact]
    public async Task Somebody_without_the_permission_is_refused_and_not_asked()
    {
        var target = await host.CreateUserAsync(RoleNames.Officer);
        var officer = await host.CreateUserAsync(RoleNames.Officer);
        using var client = await host.SignedInAsync(officer);
        await AgeAsync(officer, TimeSpan.FromHours(3));

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await client.PostAsync($"/api/v1/users/{target.UserId}/password-reset"), HttpStatusCode.Forbidden)));
    }

    [Fact]
    public async Task A_setting_asks_only_when_it_is_one_of_the_administrators()
    {
        var agency = await AgencyAsync("Settings Police");
        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var client = await host.SignedInAsync(admin);
        await AgeAsync(admin, TimeSpan.FromMinutes(16));

        // Which printed heading or reminder an agency uses is no privileged function.
        Assert.True((await client.PutAsync(Setting(ConfigurationKeys.CaseStalledAfterDays), new { value = "21" })).IsSuccessStatusCode);

        await AskedAsync(await client.PutAsync(Setting(ConfigurationKeys.SessionIdleLockMinutes), new { value = "20" }));
        await AskedAsync(await client.DeleteAsync(Setting(ConfigurationKeys.SessionIdleLockMinutes)));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(Reauthenticate, new { password = ApiTestHost.Password })).StatusCode);
        Assert.True((await client.PutAsync(Setting(ConfigurationKeys.SessionIdleLockMinutes), new { value = "20" })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Somebody_who_may_change_settings_but_not_users_is_told_so_and_not_asked()
    {
        var agency = await AgencyAsync("Narrow Police");
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Append(Permissions.AdminConfig).ToHashSet());
        var supervisor = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var client = await host.SignedInAsync(supervisor);
        await AgeAsync(supervisor, TimeSpan.FromHours(1));

        var refused = await Problem.ReadAsync(
            await client.PutAsync(Setting(ConfigurationKeys.SessionIdleLockMinutes), new { value = "20" }), HttpStatusCode.Forbidden);

        Assert.Contains("needs the admin.users permission", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_users_own_work_is_never_asked_however_long_ago_the_password_was()
    {
        var admin = await host.CreateUserAsync(RoleNames.Admin);
        using var client = await host.SignedInAsync(admin);
        await AgeAsync(admin, TimeSpan.FromHours(11));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/users")).StatusCode);
        Assert.True((await client.PutAsync("/api/v1/me/settings", new { settings = new[] { new { key = ConfigurationKeys.Theme, value = "dark" } } })).IsSuccessStatusCode);
    }

    private static string Setting(string key) => $"/api/v1/configuration/settings/{key}";

    private static async Task<JsonElement> AskedAsync(HttpResponseMessage response)
    {
        var problem = await Problem.ReadAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal("reauthentication-required", Problem.Code(problem));
        return problem;
    }

    private async Task<Guid> AgencyAsync(string name)
    {
        var agency = Guid.NewGuid();
        await host.EnsureAgencyAsync(agency, name: name, code: name[..3].ToUpperInvariant());
        await host.KeepRolesOnLegacyBasisAsync(agency);
        return agency;
    }

    private async Task<string?> PasswordChangeRequiredAsync(TestAccount account)
    {
        using var scope = host.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await accounts.Users.Where(u => u.Id == account.UserId.ToString()).Select(u => u.PasswordChangeRequired).SingleAsync();
    }

    /// <summary>
    /// Makes the account's sign-in <paramref name="ago"/> ago, its latest activity left as it is: a session in use whose password was
    /// given that long ago. Then drops this process's copy, so the next request reads the row.
    /// </summary>
    private async Task AgeAsync(TestAccount account, TimeSpan ago)
    {
        var session = (await host.SessionsOfAsync(account.UserId)).Single(s => s.EndedUtc is null);
        using (var scope = host.Services.CreateScope())
        {
            var at = DateTime.UtcNow - ago;
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AuthDbContext>().UserSessions.Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SignedInUtc, at).SetProperty(x => x.LastAuthenticatedUtc, at)));
        }
        await host.ForgetCachedSessionAsync(session.Id);
    }
}

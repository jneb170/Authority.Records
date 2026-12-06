using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The maintenance notice (<c>GET /api/v1/agency/maintenance-notice</c>, roadmap 2.9) over the real host: what an
/// administrator schedules with the settings is shown to every signed-in user of that agency until its time, and to nobody
/// of another agency. Each test uses an agency of its own.
/// </summary>
public sealed class MaintenanceNoticeApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/agency/maintenance-notice";

    private static string In(TimeSpan span) => DateTime.UtcNow.Add(span).ToString("yyyy-MM-ddTHH:mm:ss'Z'");

    [Fact]
    public async Task There_is_no_notice_until_an_administrator_schedules_one()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NoContent, (await officer.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task A_scheduled_notice_reaches_every_signed_in_user_of_the_agency_only_until_its_time()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.MaintenanceNoticeMessage, "Restart for an update; save your work.");
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.MaintenanceNoticeAtUtc, In(TimeSpan.FromHours(2)));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));

        var response = await officer.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var notice = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Restart for an update; save your work.", notice.GetProperty("message").GetString());
        Assert.True(notice.GetProperty("atUtc").GetDateTime() > DateTime.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await otherAgency.GetAsync(Route)).StatusCode);

        // The time passes: the banner goes.
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.MaintenanceNoticeAtUtc, In(TimeSpan.FromMinutes(-1)));
        Assert.Equal(HttpStatusCode.NoContent, (await officer.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task An_administrator_schedules_it_through_the_settings_and_an_officer_cannot()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var at = In(TimeSpan.FromHours(1));

        Assert.Equal(HttpStatusCode.Forbidden,
            (await officer.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.MaintenanceNoticeMessage}", new { value = "Nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.MaintenanceNoticeMessage}", new { value = "Restart soon" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.MaintenanceNoticeAtUtc}", new { value = at })).StatusCode);
        Assert.NotEqual(HttpStatusCode.NoContent,
            (await admin.PutAsync($"/api/v1/configuration/settings/{ConfigurationKeys.MaintenanceNoticeAtUtc}", new { value = "tomorrow" })).StatusCode);

        var notice = await (await officer.GetAsync(Route)).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal("Restart soon", notice.GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.DeleteAsync($"/api/v1/configuration/settings/{ConfigurationKeys.MaintenanceNoticeMessage}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await officer.GetAsync(Route)).StatusCode);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Api;

/// <summary>What the React front end needs from the host: the sign-in options and the agency's settings.</summary>
public sealed class WebAppApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Options_AreAnonymous_AndSayOnlyWhetherTheDemoIsOffered_AndTheNotice()
    {
        using var client = host.NewClient();

        var response = await client.GetAsync("/api/v1/auth/options");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(["demoSignIn", "notice", "noticeVersion", "noticeAcknowledgement", "builtBy", "demoRoles"], body.EnumerateObject().Select(p => p.Name));
        Assert.False(body.GetProperty("demoSignIn").GetBoolean()); // ApiTestHost runs with Demo:Enabled=false
        Assert.Equal(JsonValueKind.Null, body.GetProperty("builtBy").ValueKind);
        Assert.Empty(body.GetProperty("demoRoles").EnumerateArray());
    }

    [Fact]
    public async Task Settings_NeedASession()
    {
        using var client = host.NewClient();
        await Problem.ReadAsync(await client.GetAsync("/api/v1/agency/settings"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Settings_AreTheCallersAgencys_WithDefaultsForWhatIsUnset()
    {
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.TimeZoneId, "America/Denver");
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.LockTimeoutSeconds, "900");
        var officerA = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyA);
        var officerB = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB);

        using var a = await host.SignedInAsync(officerA);
        var settingsA = await (await a.GetAsync("/api/v1/agency/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(ApiTestHost.AgencyA, settingsA.GetProperty("agencyId").GetGuid());
        Assert.Equal(ConfigurationKeys.DefaultTimeZoneId, settingsA.GetProperty("timeZoneId").GetString());
        Assert.Equal(ConfigurationKeys.DefaultLockTimeoutSeconds, settingsA.GetProperty("lockTimeoutSeconds").GetInt32());
        Assert.Equal(ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds, settingsA.GetProperty("narrativeLockTimeoutSeconds").GetInt32());
        Assert.Equal(UsStates.Texas, settingsA.GetProperty("state").GetString());
        Assert.Equal(TimeDisplayFormats.Default, settingsA.GetProperty("timeDisplayFormat").GetString());
        Assert.Equal(AmbiguousLocalTimeModes.Default, settingsA.GetProperty("ambiguousLocalTime").GetString());
        Assert.Equal(NonexistentLocalTimeModes.Default, settingsA.GetProperty("nonexistentLocalTime").GetString());
        Assert.Equal("Alt+N", settingsA.GetProperty("hotkeys").GetProperty("new").GetString());

        using var b = await host.SignedInAsync(officerB);
        var settingsB = await (await b.GetAsync("/api/v1/agency/settings")).Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json);
        Assert.Equal(ApiTestHost.AgencyB, settingsB.GetProperty("agencyId").GetGuid());
        Assert.Equal("America/Denver", settingsB.GetProperty("timeZoneId").GetString());
        Assert.Equal(900, settingsB.GetProperty("lockTimeoutSeconds").GetInt32());
    }

    [Fact]
    public async Task Settings_AreRefused_ToARoleWithoutConfigRead()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer, [Permissions.IncidentRead]);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await client.GetAsync("/api/v1/agency/settings"), HttpStatusCode.Forbidden)));
    }
}

/// <summary>The host serves the React app at /app from its web root, with a temporary build standing in for Vite's.</summary>
public sealed class WebAppHostingTests : IClassFixture<WebAppHostingTests.Host>
{
    public sealed class Host : ApiTestHost
    {
        public string WebRoot { get; } = Directory.CreateTempSubdirectory("authority-webroot-").FullName;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            Directory.CreateDirectory(Path.Combine(WebRoot, "app"));
            File.WriteAllText(Path.Combine(WebRoot, "app", "index.html"), "<!doctype html><title>app shell</title>");
            builder.UseWebRoot(WebRoot);
        }
    }

    private readonly Host _host;

    public WebAppHostingTests(Host host) => _host = host;

    [Theory]
    [InlineData("/app")]
    [InlineData("/app/")]
    [InlineData("/app/incidents")]
    [InlineData("/app/incidents/42/edit")]
    [InlineData("/app/index.html")]
    public async Task ClientRoutes_GetTheApp_NeverCached(string path)
    {
        using var client = _host.NewClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("app shell", await response.Content.ReadAsStringAsync());
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task AMissingAsset_IsNotFound_NotTheApp()
    {
        using var client = _host.NewClient();

        var response = await client.GetAsync("/app/assets/missing-abc123.js");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("app shell", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TheAppPage_CarriesTheSecurityHeaders()
    {
        using var client = _host.NewClient();

        var response = await client.GetAsync("/app/");

        Assert.True(response.Headers.Contains("Content-Security-Policy") || response.Headers.Contains("Content-Security-Policy-Report-Only"));
        Assert.True(response.Headers.Contains("X-Content-Type-Options"));
    }
}

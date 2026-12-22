using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.UI.Endpoints;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Endpoints;

/// <summary>
/// <c>/.well-known/security.txt</c> (RFC 9116; roadmap 1.6, D27): read without signing in, it says what the host configures and a
/// date, and an installation that configures no contact has none.
/// </summary>
public sealed class SecurityTxtTests
{
    private const string Contact = "Security:Contact";
    private const string Policy = "Security:PolicyUrl";

    /// <summary>The endpoint in an app that, like the host, asks for a signed-in user wherever an endpoint does not opt out.</summary>
    private static async Task<WebApplication> StartAsync(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        foreach (var (key, value) in settings)
            builder.Configuration[key] = value;
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        builder.Services.AddSecurityTxt();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapSecurityTxt();
        try
        {
            await app.StartAsync();
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static string Expires => $"Expires: {SecurityTxtEndpoints.BuildDate.AddYears(1):yyyy-MM-dd}T00:00:00Z\n";

    [Fact]
    public async Task Anyone_reads_the_contact_the_expiry_and_the_policy_and_nothing_else()
    {
        await using var app = await StartAsync((Contact, " security@example.org "), (Policy, "https://example.org/SECURITY.md"));
        var response = await app.GetTestClient().GetAsync(SecurityTxtEndpoints.Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal($"Contact: mailto:security@example.org\n{Expires}Policy: https://example.org/SECURITY.md\n",
            await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("mailto:security@example.org", "mailto:security@example.org")]
    [InlineData("https://example.org/report", "https://example.org/report")]
    public async Task The_contact_may_be_given_as_a_uri_and_the_policy_left_out(string contact, string shown)
    {
        await using var app = await StartAsync((Contact, contact));
        Assert.Equal($"Contact: {shown}\n{Expires}", await app.GetTestClient().GetStringAsync(SecurityTxtEndpoints.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Without_a_contact_there_is_no_file_even_with_a_policy(string? contact)
    {
        (string, string)[] settings = contact is null
            ? [(Policy, "https://example.org/SECURITY.md")]
            : [(Contact, contact), (Policy, "https://example.org/SECURITY.md")];
        await using var app = await StartAsync(settings);
        var response = await app.GetTestClient().GetAsync(SecurityTxtEndpoints.Path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(Contact, "security")]
    [InlineData(Contact, "http://example.org/report")]
    [InlineData(Contact, "javascript:alert(1)@x")]
    [InlineData(Contact, "security@example.org\nPolicy: https://evil.example")]
    [InlineData(Contact, "security@example.org, other@example.org")]
    [InlineData(Policy, "SECURITY.md")]
    [InlineData(Policy, "http://example.org/SECURITY.md")]
    [InlineData(Policy, "https://user:secret@example.org/")]
    public async Task A_value_that_is_not_an_address_stops_the_start_naming_the_setting(string key, string value)
    {
        var refused = await Assert.ThrowsAsync<OptionsValidationException>(async () => await StartAsync((key, value)));
        Assert.Contains(key, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void It_expires_a_year_after_the_build()
    {
        var text = SecurityTxtEndpoints.Text(new SecurityTxtOptions { Contact = "security@example.org" }, new DateOnly(2028, 2, 29));
        Assert.Equal("Contact: mailto:security@example.org\nExpires: 2029-02-28T00:00:00Z\n", text);
        // The build's own date is in the assembly, a day's difference allowed for a test that runs across midnight UTC.
        Assert.InRange(SecurityTxtEndpoints.BuildDate, new DateOnly(2026, 12, 22), DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1));
    }
}

/// <summary>The same address on the real host, where the web app and the pages answer nearly everything else.</summary>
public sealed class SecurityTxtHostTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_host_publishes_nothing_until_a_contact_is_set_and_never_asks_for_a_sign_in()
    {
        using var visitor = host.NewClient();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(SecurityTxtEndpoints.Path)).StatusCode);

        await using var configured = host.WithWebHostBuilder(b => b.UseSetting("Security:Contact", "security@example.org"));
        using var client = configured.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var response = await client.GetAsync(SecurityTxtEndpoints.Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("Contact: mailto:security@example.org\n", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}

using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
    private static Task<WebApplication> StartAsync(params (string Key, string Value)[] settings) => StartAsync(null, settings);

    private static async Task<WebApplication> StartAsync(ILoggerProvider? log, params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (log is not null) builder.Logging.AddProvider(log);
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
    [InlineData("the-duty-desk")]
    [InlineData("https://example.org/report page")]
    [InlineData("http://example.org/report")]
    [InlineData("javascript:alert(1)@x")]
    [InlineData("security@example.org\nPolicy: https://evil.example")]
    [InlineData("security@example.org, other@example.org")]
    public async Task A_contact_that_is_not_an_address_is_not_published_and_the_log_names_the_setting(string contact)
    {
        var log = new Lines();
        await using var app = await StartAsync(log, (Contact, contact), (Policy, "https://example.org/SECURITY.md"));

        Assert.Equal(HttpStatusCode.NotFound, (await app.GetTestClient().GetAsync(SecurityTxtEndpoints.Path)).StatusCode);
        AssertNames(log, Contact, contact);
    }

    [Theory]
    [InlineData("SECURITY.md")]
    [InlineData("http://example.org/SECURITY.md")]
    [InlineData("https://user:secret@example.org/")]
    [InlineData("https://example.org/\nContact: mailto:evil@example.org")]
    public async Task A_policy_that_is_not_an_https_address_is_left_out_and_the_contact_still_published(string policy)
    {
        var log = new Lines();
        await using var app = await StartAsync(log, (Contact, "security@example.org"), (Policy, policy));

        Assert.Equal($"Contact: mailto:security@example.org\n{Expires}", await app.GetTestClient().GetStringAsync(SecurityTxtEndpoints.Path));
        AssertNames(log, Policy, policy);
    }

    [Fact]
    public async Task Nothing_is_logged_for_settings_that_are_right_or_not_there()
    {
        var log = new Lines();
        await using (await StartAsync(log)) { }
        await using (await StartAsync(log, (Contact, "security@example.org"), (Policy, "https://example.org/SECURITY.md"))) { }
        Assert.Empty(log.Errors);
    }

    private static void AssertNames(Lines log, string setting, string value)
    {
        var line = Assert.Single(log.Errors);
        Assert.Contains($"The setting {setting} ", line, StringComparison.Ordinal);
        Assert.DoesNotContain(value, line, StringComparison.Ordinal);
    }

    /// <summary>The errors the application logs.</summary>
    private sealed class Lines : ILoggerProvider, ILogger
    {
        public List<string> Errors { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Errors.Add(formatter(state, exception));
        }
        public void Dispose() { }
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

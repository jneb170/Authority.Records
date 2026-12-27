using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Account;

/// <summary>Who built the demo, once the server's <c>About</c> settings name them: on the first page and, for the page about the demo, in the sign-in options.</summary>
public sealed class DemoBuiltByTests(DemoBuiltByTests.NamedHost host) : IClassFixture<DemoBuiltByTests.NamedHost>
{
    public sealed class NamedHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.UseSetting("About:Enabled", "true");
            builder.UseSetting("About:AuthorName", "Jane Doe");
            builder.UseSetting("About:LinkedInUrl", "https://www.linkedin.com/in/jane");
            builder.UseSetting("About:WebsiteUrl", "javascript:alert(1)");
        }
    }

    [Fact]
    public async Task The_first_page_names_them_with_the_links_that_are_set()
    {
        using var client = host.NewClient();

        var html = await client.Http.GetStringAsync("/account/login");

        Assert.Contains("Built by Jane Doe", html);
        Assert.Contains("href=\"https://www.linkedin.com/in/jane\"", html);
        Assert.DoesNotContain("Website", html);
        Assert.DoesNotContain("javascript:", html);
    }

    [Fact]
    public async Task The_sign_in_options_name_them_for_the_page_about_the_demo()
    {
        using var client = host.NewClient();

        var builtBy = (await client.Http.GetFromJsonAsync<JsonElement>("/api/v1/auth/options", ApiClient.Json)).GetProperty("builtBy");

        Assert.Equal("Jane Doe", builtBy.GetProperty("authorName").GetString());
        Assert.Equal("https://www.linkedin.com/in/jane", builtBy.GetProperty("linkedInUrl").GetString());
        Assert.False(builtBy.TryGetProperty("websiteUrl", out var website) && website.ValueKind != JsonValueKind.Null);
    }
}

/// <summary>An agency's own server names nobody in its sign-in options, whatever its settings hold.</summary>
public sealed class BuiltByWithoutTheDemoTests(BuiltByWithoutTheDemoTests.AgencyHost host) : IClassFixture<BuiltByWithoutTheDemoTests.AgencyHost>
{
    public sealed class AgencyHost : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "false");
            builder.UseSetting("About:Enabled", "true");
            builder.UseSetting("About:AuthorName", "Jane Doe");
        }
    }

    [Fact]
    public async Task The_sign_in_options_name_nobody()
    {
        using var client = host.NewClient();

        var options = await client.Http.GetFromJsonAsync<JsonElement>("/api/v1/auth/options", ApiClient.Json);

        Assert.Equal(JsonValueKind.Null, options.GetProperty("builtBy").ValueKind);
    }
}

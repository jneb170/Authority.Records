using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shared.Infrastructure.Identity;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.5 PR 7a (D18): what a server does with sign-in settings looser than the CJIS Security Policy. The lockout's are ignored
/// but in Development, <c>RequireMfa=false</c> reaches only a browser on the server's own machine, and each is said.
/// </summary>
public sealed class SignInHostSettingsTests
{
    private static HttpContext Request(string host, string? peer, params (string Name, string Value)[] headers)
    {
        var http = new DefaultHttpContext();
        http.Request.Host = new HostString(host);
        http.Connection.RemoteIpAddress = peer is null ? null : IPAddress.Parse(peer);
        foreach (var (name, value) in headers)
            http.Request.Headers[name] = value;
        return http;
    }

    [Theory]
    [InlineData("localhost:8080", "127.0.0.1", true)]
    [InlineData("127.0.0.1:5000", "::1", true)]
    [InlineData("[::1]:5000", "::ffff:127.0.0.1", true)]
    // The host is the client's to choose, and the address alone could be a proxy's on this machine.
    [InlineData("localhost", "203.0.113.9", false)]
    [InlineData("localhost", "10.0.0.4", false)]
    [InlineData("rms.example.gov", "127.0.0.1", false)]
    [InlineData("localhost.example.gov", "127.0.0.1", false)]
    [InlineData("localhost", null, false)]
    public void This_machine_is_a_loopback_host_and_a_loopback_peer(string host, string? peer, bool expected)
    {
        Assert.Equal(expected, SignInHostSettings.IsThisMachine(Request(host, peer)));
        Assert.Equal(!expected, SignInHostSettings.RequiresSecondFactor(Request(host, peer), new() { RequireMfa = false }));
        Assert.True(SignInHostSettings.RequiresSecondFactor(Request(host, peer), new()));
    }

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("X-Forwarded-Host")]
    [InlineData("X-Forwarded-Proto")]
    [InlineData("Forwarded")]
    [InlineData("Via")]
    [InlineData("X-Real-IP")]
    // What the forwarded-headers middleware leaves once it has taken the address from a header anybody can send.
    [InlineData("X-Original-For")]
    [InlineData("X-Original-Proto")]
    public void A_request_that_came_through_a_proxy_is_not_from_this_machine(string header)
    {
        Assert.False(SignInHostSettings.IsThisMachine(Request("localhost", "127.0.0.1", (header, "127.0.0.1"))));
    }

    [Theory]
    [InlineData(10, 30, true, 5, null)]
    [InlineData(3, 0, true, 3, null)]
    [InlineData(10, 30, false, 10, 30)]
    public void The_lockout_is_held_to_AC_7_but_never_loosened(int attempts, int minutes, bool hold, int expected, int? expectedMinutes)
    {
        var (limit, duration) = SignInHostSettings.Lockout(new() { MaxFailedAccessAttempts = attempts, LockoutMinutes = minutes }, hold);

        Assert.Equal(expected, limit);
        Assert.Equal(expectedMinutes is { } m ? TimeSpan.FromMinutes(m) : SignInSecurityOptions.AdministratorReleaseLockout, duration);
    }

    [Fact]
    public void Each_looser_setting_is_said_and_none_in_Development_or_by_default()
    {
        var loose = new SignInSecurityOptions { RequireMfa = false, AllowInsecureCookies = true, MaxFailedAccessAttempts = 6, LockoutMinutes = 15 };
        var production = new Environment(Environments.Production);

        Assert.Equal(
            ["Authentication:RequireMfa", "Authentication:AllowInsecureCookies", "Authentication:MaxFailedAccessAttempts", "Authentication:LockoutMinutes", "Demo:Enabled"],
            SignInHostSettings.LooserThanPolicy(loose, demo: true, production).Select(s => s.Split(' ')[0]));
        // An environment that is not known is held to the policy.
        Assert.Equal(5, SignInHostSettings.LooserThanPolicy(loose, demo: true, environment: null).Count);
        Assert.Empty(SignInHostSettings.LooserThanPolicy(new(), demo: false, production));
        Assert.Empty(SignInHostSettings.LooserThanPolicy(loose, demo: true, new Environment(Environments.Development)));
    }

    internal sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

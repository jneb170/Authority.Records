using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Https;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The only addresses this server calls (roadmap 1G.0 PR 13; CJIS SC-7, SC-8): how the operator's entry is read, where its host name may lead, and the line
/// itself, over real TLS to a server of the test's on this machine.
/// </summary>
public sealed class ApprovedAddressTests
{
    private static readonly Guid Connection = Guid.Parse("7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);

    private static (InterfaceApprovedAddress? Address, string? Problem) Find(params (string Name, string Value)[] settings)
    {
        var host = new InterfaceHostOptions();
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create($"Interfaces:ApprovedAddresses:{s.Name}", (string?)s.Value)))
            .Build().GetSection("Interfaces").Bind(host);
        return InterfaceApprovedAddress.Find(host, Connection);
    }

    [Theory]
    [InlineData("7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90")]
    [InlineData("7A1F0C523F8E4B1D9A550D6C1C5B2E90")]
    public void The_operators_entry_for_the_connection_is_its_address(string key)
    {
        var (address, problem) = Find(($"{key}:Url", " https://jail.example.test:8443/rms/arrests "), ($"{key}:Networks:0", "10.20.0.0/16"));

        Assert.Null(problem);
        Assert.Equal("https://jail.example.test:8443/rms/arrests", address!.Url.AbsoluteUri);
        Assert.Equal([IPNetwork.Parse("10.20.0.0/16")], address.Networks);
    }

    [Fact]
    public void Another_connections_entry_is_not_this_ones()
    {
        Assert.Equal((null, null), Find());
        Assert.Equal((null, null), Find(($"{Guid.NewGuid()}:Url", "https://jail.example.test/")));
    }

    [Theory]
    [InlineData("http://jail.example.test/", "it is not an https address")]
    [InlineData("jail.example.test", "it is not an https address")]
    [InlineData("/arrests", "it is not an https address")]
    [InlineData("", "it is not an https address")]
    [InlineData("https://us:pass@jail.example.test/", "it has a user, a query or a fragment, which an address may not have")]
    [InlineData("https://jail.example.test/?key=1", "it has a user, a query or a fragment, which an address may not have")]
    [InlineData("https://jail.example.test/#a", "it has a user, a query or a fragment, which an address may not have")]
    public void An_entry_with_a_mistake_approves_nothing_and_says_what_is_wrong(string url, string problem) =>
        Assert.Equal((null, problem), Find(($"{Connection}:Url", url)));

    /// <summary>A range written in the wrong place is not read: with none read, the entry must not come to mean any public address.</summary>
    [Fact]
    public void An_entry_says_where_its_name_may_lead_in_ranges_or_as_any_public_address()
    {
        const string unsaid = "it must name the network ranges the address may lead to, or say that any public address will do, and not both";
        var url = ($"{Connection}:Url", "https://jail.example.test/");
        Assert.Equal((null, unsaid), Find(url));
        Assert.Equal((null, unsaid), Find(url, ($"{Connection}:Networks", "10.20.0.0/16")));
        Assert.Equal((null, unsaid), Find(url, ($"{Connection}:Network:0", "10.20.0.0/16")));
        Assert.Equal((null, unsaid), Find(url, ($"{Connection}:Networks:0", "10.20.0.0/16"), ($"{Connection}:AnyPublicAddress", "true")));

        var (address, problem) = Find(url, ($"{Connection}:AnyPublicAddress", "true"));
        Assert.Null(problem);
        Assert.Empty(address!.Networks);
    }

    [Fact]
    public void A_range_that_is_none_or_the_connection_twice_approves_nothing()
    {
        const string ranges = "each network range must be one, as 203.0.113.0/24, and none every address, 20 at most";
        var url = ($"{Connection}:Url", "https://jail.example.test/");
        Assert.Equal((null, ranges), Find(url, ($"{Connection}:Networks:0", "the jail")));
        Assert.Equal((null, ranges), Find(url, ($"{Connection}:Networks:0", "0.0.0.0/0")));
        Assert.Equal((null, ranges), Find([url, .. Enumerable.Range(0, 21).Select(i => ($"{Connection}:Networks:{i}", $"10.{i}.0.0/16"))]));
        Assert.Equal((null, "the connection is there twice"), Find(($"{Connection:D}:Url", "https://jail.example.test/"), ($"{Connection:N}:Url", "https://other.example.test/")));
    }

    private static InterfaceApprovedAddress Approved(params string[] networks) =>
        new(new Uri("https://jail.example.test/"), networks.Select(n => IPNetwork.Parse(n)).ToList());

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("2600:1f18::1", true)]
    [InlineData("10.1.2.3", false)]
    [InlineData("::ffff:10.1.2.3", false)]
    [InlineData("172.18.0.3", false)] // this host's own containers, its database among them
    [InlineData("192.168.1.10", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("fd00:ec2::254", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("64:ff9b::a9fe:a9fe", false)]
    [InlineData("2002:a9fe:a9fe::1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("2001:db8::1", false)]
    public void With_no_range_named_only_a_public_address_is_called(string address, bool allowed) =>
        Assert.Equal(allowed, Approved().Allows(IPAddress.Parse(address)));

    [Theory]
    [InlineData("10.20.0.0/16", "10.20.4.4", true)]
    [InlineData("10.20.0.0/16", "::ffff:10.20.4.4", true)]
    [InlineData("10.20.0.0/16", "10.21.4.4", false)]
    [InlineData("10.20.0.0/16", "8.8.8.8", false)]
    [InlineData("fd12:3456::/32", "fd12:3456::1", true)]
    [InlineData("0.0.0.0/0", "169.254.169.254", false)]
    [InlineData("::/0", "fd00:ec2::254", false)]
    [InlineData("169.254.0.0/16", "169.254.169.254", false)]
    public void With_ranges_named_only_they_are_called_and_never_a_cloud_hosts_credentials(string network, string address, bool allowed) =>
        Assert.Equal(allowed, Approved(network).Allows(IPAddress.Parse(address)));

    // The line itself.

    /// <summary>Through a proxy the address looked at would be the proxy's; and no test here would see one, or an older TLS, that the host is set up for.</summary>
    [Fact]
    public void The_line_asks_no_proxy_follows_nothing_keeps_nothing_and_speaks_no_old_encryption()
    {
        using var line = Assert.IsType<SocketsHttpHandler>(new ApprovedAddressHandlers().For(Approved()));

        Assert.False(line.UseProxy || line.AllowAutoRedirect || line.UseCookies);
        Assert.Null(line.ActivityHeadersPropagator);
        Assert.Equal(SslProtocols.Tls12 | SslProtocols.Tls13, line.SslOptions.EnabledSslProtocols);
        Assert.Null(line.SslOptions.RemoteCertificateValidationCallback);
        var chain = line.SslOptions.CertificateChainPolicy!;
        Assert.Equal((true, X509ChainTrustMode.System, X509VerificationFlags.NoFlag), (chain.DisableCertificateDownloads, chain.TrustMode, chain.VerificationFlags));
    }

    private static readonly InterfaceSecretText Agreed = new("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA"u8.ToArray());

    private static JailServer Server(Func<HttpResponseMessage>? answer = null, string name = JailServer.Name) =>
        new(_ => new Fixed(answer ?? (() => new HttpResponseMessage(HttpStatusCode.NoContent))), name);

    private static async Task<InterfaceDeliveryOutcome> CallAsync(JailServer server, IPAddress[] leadsTo, bool trusts = true, string network = "127.0.0.0/8")
    {
        var approved = new InterfaceApprovedAddress(new Uri($"https://{JailServer.Name}:{server.Port}/arrests"), [IPNetwork.Parse(network)]);
        using var line = new ApprovedAddressHandlers((name, _) => Task.FromResult(name == JailServer.Name ? leadsTo : []), trusts ? server.Trusted : null).For(approved);
        return await SignedHttpsClient.CheckAsync(line, approved.Url, new InterfaceSendContext(Connection, Guid.NewGuid(), TimeSpan.FromSeconds(20)) { Secret = Agreed }, Now, CancellationToken.None);
    }

    [Fact]
    public async Task A_name_is_called_at_the_approved_address_it_leads_to_past_those_that_are_not()
    {
        using var server = Server();

        var outcome = await CallAsync(server, [IPAddress.Parse("169.254.169.254"), IPAddress.Parse("10.0.0.1"), IPAddress.Loopback]);

        Assert.Equal((InterfaceOutcomeKind.Delivered, 1), (outcome.Kind, server.Calls));
    }

    [Fact]
    public async Task A_name_that_leads_elsewhere_is_not_called_at_all()
    {
        using var server = Server();

        var outcome = await CallAsync(server, [IPAddress.Loopback], network: "10.0.0.0/8");

        Assert.Equal((InterfaceFailureCause.NoAnswer, SignedHttpsClient.NotApprovedReason, 0), (outcome.Cause, outcome.Reason, server.Calls));
    }

    [Fact]
    public async Task A_certificate_this_host_does_not_trust_or_one_for_another_name_ends_the_call_before_anything_is_said()
    {
        var asked = 0;
        HttpResponseMessage Counted()
        {
            Interlocked.Increment(ref asked);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
        using var unknown = Server(Counted);
        using var otherName = Server(Counted, "other.example.test");

        var untrusted = await CallAsync(unknown, [IPAddress.Loopback], trusts: false);
        var misnamed = await CallAsync(otherName, [IPAddress.Loopback]);

        Assert.Equal([SignedHttpsClient.NotTrustedReason, SignedHttpsClient.NotTrustedReason], [untrusted.Reason, misnamed.Reason]);
        Assert.Equal((1, 1, 0), (unknown.Calls, otherName.Calls, asked)); // each was reached, neither was told anything
    }

    [Fact]
    public async Task An_answer_that_sends_us_elsewhere_is_not_followed()
    {
        using var elsewhere = Server();
        using var server = Server(() =>
        {
            var moved = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            moved.Headers.TryAddWithoutValidation("Location", $"https://{JailServer.Name}:{elsewhere.Port}/arrests");
            return moved;
        });

        var outcome = await CallAsync(server, [IPAddress.Loopback]);

        Assert.Equal((InterfaceFailureCause.ServerError, 1, 0), (outcome.Cause, server.Calls, elsewhere.Calls));
        Assert.Contains("not followed", outcome.Reason);
    }

    [Fact]
    public async Task Where_nothing_listens_the_reason_names_no_address()
    {
        var server = Server();
        server.Dispose();

        var outcome = await CallAsync(server, [IPAddress.Loopback]);

        Assert.Equal((InterfaceFailureCause.NoAnswer, SignedHttpsClient.NotReachedReason), (outcome.Cause, outcome.Reason));
    }

    private sealed class Fixed(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer());
    }
}

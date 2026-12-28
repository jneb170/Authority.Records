using System.Net;
using Modules.Records.UI.Demo;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>Where the simulated dispatch system calls this server (roadmap 1G.0 PR 11), and what it sends.</summary>
public sealed class SimulatedSystemLineTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData("http://[::]:8080", "http://127.0.0.1:8080/")]
    [InlineData("http://+:8080", "http://127.0.0.1:8080/")]
    [InlineData("http://*:5000", "http://127.0.0.1:5000/")]
    [InlineData("http://0.0.0.0:80", "http://127.0.0.1/")]
    [InlineData("http://localhost:5144", "http://localhost:5144/")]
    [InlineData("https://localhost:7213;http://localhost:5144", "http://localhost:5144/")]
    [InlineData("https://localhost:7213", "https://localhost:7213/")]
    public void It_calls_the_server_on_its_own_machine(string addresses, string expected) =>
        Assert.Equal(expected, SimulatedSystemLine.AddressOf(addresses.Split(';'))?.AbsoluteUri);

    [Theory]
    [InlineData(null)]
    [InlineData("http://unix:/run/app.sock")]
    public void A_server_that_listens_nowhere_it_can_reach_is_called_nowhere(string? address) =>
        Assert.Null(SimulatedSystemLine.AddressOf(address is null ? null : [address]));

    [Fact]
    public async Task It_sends_the_key_in_the_header_alone_and_follows_no_redirect()
    {
        var wire = new Wire();
        using var line = new SimulatedSystemLine(wire, () => new Uri("http://127.0.0.1:8080"));

        var answer = await line.SendAsync("ar_test_key", "call-for-service", "000104401", "{}"u8.ToArray(), CancellationToken.None);

        Assert.Equal(HttpStatusCode.PermanentRedirect, answer);
        var sent = Assert.Single(wire.Sent);
        Assert.Equal("http://127.0.0.1:8080/api/v1/systems/messages/call-for-service", sent.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer ar_test_key", sent.Headers.Authorization?.ToString());
        Assert.Equal("000104401", Assert.Single(sent.Headers.GetValues("Idempotency-Key")));
    }

    private sealed class Wire : HttpMessageHandler
    {
        public List<HttpRequestMessage> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PermanentRedirect) { Headers = { Location = new Uri("https://elsewhere.example/") } });
        }
    }
}

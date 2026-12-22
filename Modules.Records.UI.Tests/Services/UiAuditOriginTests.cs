using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// Where an access audit row says a request came from (roadmap 1.4, CJIS AU-3): an API request, a page request, a
/// Blazor circuit (with the address of the page request that started it), or the system's own work, which includes
/// startup seeding that acts as a user.
/// </summary>
public sealed class UiAuditOriginTests
{
    [Fact]
    public void An_api_request_is_Api_with_its_address_and_session()
    {
        var origin = Origin(Request("/api/v1/incidents", "10.0.0.7", session: "s-1"));

        Assert.Equal(AuditSources.Api, origin.Source);
        Assert.Equal("10.0.0.7", origin.ClientAddress);
        Assert.Equal("s-1", origin.SessionId);
    }

    /// <summary>Roadmap 1G.0, D28: a call with a system's key is told apart from a person's use of the API.</summary>
    [Fact]
    public void An_outside_systems_call_is_Interface_with_its_address_and_its_keys_identifier_once_accepted()
    {
        var http = Request("/api/v1/systems/ping", "10.0.0.9");
        var origin = Origin(http);

        Assert.Equal((AuditSources.Interface, "10.0.0.9", null), (origin.Source, origin.ClientAddress, origin.SessionId));
        http.Features.Set(new InterfaceCall(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "00000000000000aa", InterfaceKeyMode.Live, DateTime.UtcNow));
        Assert.Equal("00000000000000aa", origin.SessionId);
    }

    [Fact]
    public void A_page_request_is_Web_and_an_IPv4_mapped_address_is_written_as_IPv4()
    {
        var origin = Origin(Request("/incidents", "::ffff:192.168.1.20"));

        Assert.Equal(AuditSources.Web, origin.Source);
        Assert.Equal("192.168.1.20", origin.ClientAddress);
    }

    [Fact]
    public void A_circuit_is_Web_with_the_address_of_the_request_that_started_it()
    {
        var circuit = new CircuitClientAddress();
        circuit.Set("203.0.113.9");

        var origin = Origin(http: null, circuit, SignedIn("s-2"));

        Assert.Equal(AuditSources.Web, origin.Source);
        Assert.Equal("203.0.113.9", origin.ClientAddress);
        Assert.Equal("s-2", origin.SessionId);
    }

    [Fact]
    public void A_circuit_without_an_address_is_still_Web()
    {
        var circuit = new CircuitClientAddress();
        circuit.Set(null);

        var origin = Origin(http: null, circuit, SignedIn(session: null));

        Assert.Equal(AuditSources.Web, origin.Source);
        Assert.Null(origin.ClientAddress);
    }

    [Fact]
    public void Work_with_neither_a_request_nor_a_circuit_is_System_even_when_it_acts_as_a_user()
    {
        // The demo seeder sets a host authentication state for the admin it acts as.
        var origin = Origin(http: null, new CircuitClientAddress(), SignedIn("s-3"));

        Assert.Equal(AuditSources.System, origin.Source);
        Assert.Null(origin.ClientAddress);
        Assert.Null(origin.SessionId);
    }

    [Fact]
    public async Task The_caller_has_left_once_its_circuit_closes()
    {
        // Blazor runs the circuit handlers' closing hooks before it disposes the circuit's scope, so a page request still
        // running then sees its caller gone when the disposed scope makes it fail.
        var circuit = new CircuitClientAddress();
        circuit.Set("203.0.113.9");
        var origin = Origin(http: null, circuit, SignedIn("s-4"));
        Assert.False(origin.CallerLeft);

        await new CircuitCloseHandler(circuit, new CircuitRequests(), NullLogger<CircuitCloseHandler>.Instance)
            .OnCircuitClosedAsync(null!, CancellationToken.None);

        Assert.True(origin.CallerLeft);
        Assert.Equal(AuditSources.Web, origin.Source);
    }

    [Fact]
    public void An_http_request_never_reads_as_its_caller_having_left()
    {
        // Its scope lives until the response; a client that aborts cancels the request's token instead.
        Assert.False(Origin(Request("/api/v1/incidents", "10.0.0.7")).CallerLeft);
        Assert.False(Origin(Request("/incidents", "10.0.0.8")).CallerLeft);
    }

    [Fact]
    public void The_circuit_address_is_set_once_and_bounded()
    {
        var circuit = new CircuitClientAddress();
        circuit.Set(new string('a', 100));
        circuit.Set("198.51.100.1");

        Assert.Equal(64, circuit.Value!.Length);
    }

    private static UiAuditOrigin Origin(HttpContext? http, CircuitClientAddress? circuit = null, AuthenticationStateProvider? auth = null)
        => new(new HttpContextAccessor { HttpContext = http }, circuit ?? new CircuitClientAddress(), auth);

    private static DefaultHttpContext Request(string path, string address, string? session = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        if (session is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(UiAuditOrigin.SessionIdClaim, session)], "test"));
        return http;
    }

    private static FixedAuthentication SignedIn(string? session) => new(new ClaimsPrincipal(new ClaimsIdentity(
        session is null ? [] : [new Claim(UiAuditOrigin.SessionIdClaim, session)], "test")));

    private sealed class FixedAuthentication(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
    }
}

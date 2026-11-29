using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// Roadmap 1.4, CJIS AU-5: the host marks a Blazor circuit closed when Blazor closes it, so a page request still running
/// when its tab closes is recorded as cancelled, not as an audit failure (QA on PostgreSQL, 29 November).
/// </summary>
public sealed class CircuitCloseRegistrationTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task Closing_a_circuit_tells_its_own_audit_origin_the_caller_left()
    {
        using var circuit = host.Services.CreateScope();
        circuit.ServiceProvider.GetRequiredService<CircuitClientAddress>().Set("203.0.113.9");
        var origin = circuit.ServiceProvider.GetRequiredService<IAuditOrigin>();
        var handler = Assert.Single(circuit.ServiceProvider.GetServices<CircuitHandler>().OfType<CircuitCloseHandler>());
        Assert.False(origin.CallerLeft);

        await handler.OnCircuitClosedAsync(null!, CancellationToken.None);

        Assert.True(origin.CallerLeft);
        using var other = host.Services.CreateScope();
        Assert.False(other.ServiceProvider.GetRequiredService<IAuditOrigin>().CallerLeft);
    }
}

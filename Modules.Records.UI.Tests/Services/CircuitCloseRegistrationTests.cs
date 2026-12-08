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

    [Fact]
    public async Task A_circuits_access_row_is_written_through_the_hosts_own_services_after_its_scope_is_gone()
    {
        // As a closing circuit's last row is: resolved in a scope with no HTTP request, written after that scope is
        // disposed, through a scope of the writer's own in which no one is signed in.
        var userId = Guid.NewGuid();
        IAuditWriter writer;
        using (var circuit = host.Services.CreateScope())
        {
            circuit.ServiceProvider.GetRequiredService<CircuitClientAddress>().Set("203.0.113.9");
            writer = circuit.ServiceProvider.GetRequiredService<IAuditWriter>();
        }
        // The host's writer, which opens an alert when a row cannot be written (roadmap 1.4 PR 5e).
        Assert.Equal("AlertingAuditWriter", writer.GetType().Name);

        await writer.WriteAsync(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.List),
            ActionType = nameof(AuditKind.List),
            EventType = "GetRecentActivityQuery",
            RequestName = "GetRecentActivityQuery",
            Outcome = AuditOutcomes.Cancelled,
            Severity = "Information",
            OccurredOnUtc = DateTime.UtcNow,
            JurisdictionId = ApiTestHost.JurisdictionId,
            AgencyId = ApiTestHost.AgencyA,
            UserId = userId,
            Source = AuditSources.Web,
            ClientAddress = "203.0.113.9",
            Message = "Cancelled: list (GetRecentActivityQuery).",
            Payload = """{"Error":"ObjectDisposedException","CallerLeft":true}""",
        }, CancellationToken.None);

        var row = Assert.Single(await host.AuditRowsForAsync(userId));
        Assert.Equal(AuditOutcomes.Cancelled, row.Outcome);
        Assert.Equal((ApiTestHost.JurisdictionId, ApiTestHost.AgencyA), (row.JurisdictionId, row.AgencyId));
        Assert.Equal("203.0.113.9", row.ClientAddress);
    }
}

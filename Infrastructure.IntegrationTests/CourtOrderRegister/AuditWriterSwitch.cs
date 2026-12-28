using Modules.Records.Application.Abstractions.Audit;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>Which rows the audit store refuses to take, for a test of what a request does then.</summary>
internal sealed class AuditWriterSwitch
{
    public Func<AuditAccessEntry, bool> Fails { get; set; } = _ => false;

    public IAuditWriter Around(IAuditWriter inner) => new Switched(inner, this);

    private sealed class Switched(IAuditWriter inner, AuditWriterSwitch state) : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            state.Fails(entry) ? throw new InvalidOperationException("The audit store is unavailable.") : inner.WriteAsync(entry, cancellationToken);
    }
}

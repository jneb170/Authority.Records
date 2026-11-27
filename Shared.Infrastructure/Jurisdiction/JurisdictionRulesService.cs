using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Modules.Records.Infrastructure.Services;

/// <remarks>
/// Scoped, so in the Blazor host it lives as long as the circuit; each call uses its own short-lived context from
/// <see cref="IApplicationDbContextFactory"/> rather than one context for the circuit, which two calls at once would
/// share (PostgreSQL refuses that; SQLite's synchronous I/O hid it). Read-only, and so never a value cached for the circuit.
/// </remarks>
public sealed class JurisdictionRulesService : IJurisdictionRulesService
{
    private readonly IApplicationDbContextFactory _contexts;

    public JurisdictionRulesService(IApplicationDbContextFactory contexts)
    {
        _contexts = contexts;
    }

    public bool MustCloseAllArrests(Guid jurisdictionId)
    {
        using var lease = _contexts.Create();
        var config = lease.Context.JurisdictionConfigurations
            .AsNoTracking()
            .FirstOrDefault(x => x.JurisdictionId == jurisdictionId);

        return config?.MustCloseAllArrests ?? false;
    }

    public bool MustCloseAllCitations(Guid jurisdictionId)
    {
        using var lease = _contexts.Create();
        var config = lease.Context.JurisdictionConfigurations
            .AsNoTracking()
            .FirstOrDefault(x => x.JurisdictionId == jurisdictionId);

        return config?.MustCloseAllCitations ?? false;
    }
}
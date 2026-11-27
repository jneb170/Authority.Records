using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;


namespace Shared.Infrastructure.Jurisdiction;

/// <remarks>
/// Scoped, so in a Blazor Server host it lives as long as the circuit, and several of the circuit's services call it
/// at once (the layout's hotkeys and the page's Google Maps key). Each call therefore uses its own short-lived context
/// from <see cref="IApplicationDbContextFactory"/>: one context held for the scope was used by two calls at the same
/// time, which PostgreSQL refuses ("A second operation was started on this context instance").
/// </remarks>
public sealed class JurisdictionConfigurationRepository
    : IJurisdictionConfigurationRepository
{
    private readonly IApplicationDbContextFactory _contexts;

    public JurisdictionConfigurationRepository(IApplicationDbContextFactory contexts)
    {
        _contexts = contexts;
    }

    public async Task<JurisdictionConfiguration?> GetByJurisdictionIdAsync(
        Guid jurisdictionId,
        CancellationToken cancellationToken)
    {
        await using var lease = _contexts.Create();
        return await lease.Context.JurisdictionConfigurations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.JurisdictionId == jurisdictionId, cancellationToken);
    }

    public async Task SaveHotkeysAsync(
        Guid jurisdictionId,
        string? hotkeyNew,
        string? hotkeyModify,
        string? hotkeySave,
        string? hotkeyRelease,
        CancellationToken cancellationToken)
    {
        await using var lease = _contexts.Create();
        var context = lease.Context;
        var entity = await context.JurisdictionConfigurations
            .FirstOrDefaultAsync(x => x.JurisdictionId == jurisdictionId, cancellationToken);

        if (entity is null)
        {
            entity = new JurisdictionConfiguration(jurisdictionId, false, false);
            context.JurisdictionConfigurations.Add(entity);
        }

        entity.UpdateHotkeys(hotkeyNew, hotkeyModify, hotkeySave, hotkeyRelease);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveGoogleMapsApiKeyAsync(
        Guid jurisdictionId,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        await using var lease = _contexts.Create();
        var context = lease.Context;
        var entity = await context.JurisdictionConfigurations
            .FirstOrDefaultAsync(x => x.JurisdictionId == jurisdictionId, cancellationToken);

        if (entity is null)
        {
            entity = new JurisdictionConfiguration(jurisdictionId, false, false);
            context.JurisdictionConfigurations.Add(entity);
        }

        entity.UpdateGoogleMapsApiKey(apiKey);
        await context.SaveChangesAsync(cancellationToken);
    }
}
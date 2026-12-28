using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>
/// Decides whether an outside system's call is let in (roadmap 1G.0 PR 3, D25, D28, D29; CJIS IA-3): the key it presents is
/// one of ours, its secret matches, it works now for its connection, it comes from where the key may be used, and the
/// connection, the module and the agency still take calls. The call then stands for the key's connection and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is remembered between calls, so a key revoked, a connection retired or a module switched off stops the next call.
/// The one read that finds the key is across agencies, by its unique identifier: the key is what says whose call it is.
/// </para>
/// <para>Every reason to refuse after the secret is one the holder of the real key meets; before it, the caller has shown nothing.</para>
/// </remarks>
public sealed class InterfaceKeyAuthenticator(
    IServiceScopeFactory scopes,
    IInterfaceConnectorRegistry registry,
    IOptions<InterfaceHostOptions> host,
    TimeProvider clock)
{
    /// <summary>How stale a key's last use may be before a call writes it again: the 90-day rule needs no finer one.</summary>
    public static readonly TimeSpan LastUsedEvery = TimeSpan.FromMinutes(5);

    /// <summary>Checks the key <paramref name="presented"/> with a call.</summary>
    /// <param name="presented">What the call gave as its key; null for nothing.</param>
    /// <param name="address">Where the call came from.</param>
    /// <param name="secure">Whether it came over HTTPS, or from this machine in development.</param>
    public async Task<InterfaceKeyCheck> CheckAsync(string? presented, IPAddress? address, bool secure, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(presented))
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.NoKey);
        if (!InterfaceKeySecret.TryRead(presented, out var mode, out var identifier, out var secretHash))
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.NotAKey);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var found = await db.InterfaceKeys.IgnoreQueryFilters().AsNoTracking()
            .Where(k => k.Identifier == identifier)
            .Join(db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking(), k => k.ConnectionId, c => c.Id,
                (Key, c) => new { Key, c.Status, c.ConnectorKey })
            .FirstOrDefaultAsync(cancellationToken);
        if (found is null)
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.UnknownKey);

        var key = found.Key;
        // A prefix that is not the key's own is a changed key, as a changed secret is.
        if (!InterfaceKeySecret.Matches(key.SecretHash, secretHash) || key.Mode != mode)
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.WrongSecret, key);
        if (!secure)
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.NotSecure, key);

        var now = clock.GetUtcNow().UtcDateTime;
        var state = key.StateAt(now, found.Status);
        if (!InterfaceKey.Works(state))
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusal.Of(state), key);
        if (!InterfaceKeyNetworks.Allows(key.AllowedNetworks, address))
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.WrongNetwork, key);

        if (registry.Find(found.ConnectorKey)?.Descriptor is not { TakesKeys: true } connector)
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.ConnectorUnavailable, key);
        if (connector.ReachesRealSystem && !host.Value.LiveTraffic)
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.LiveTrafficOff, key);
        // A practice system is inside this server, needs no agreement and works with real traffic off. Its key in a real system's
        // hands would be a way around both (D3, D5), so it opens nothing from elsewhere.
        if (connector.Transport == InterfaceTransport.InProcess && (address is null || !IPAddress.IsLoopback(address)))
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.NotThisServer, key);
        if (!scope.ServiceProvider.GetRequiredService<IAgencyModules>().IsEnabled(key.AgencyId, ModuleCatalog.Interfaces))
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.ModuleOff, key);
        var agency = await scope.ServiceProvider.GetRequiredService<IAgencyDirectory>().FindAsync(key.AgencyId, cancellationToken);
        if (agency is not { IsActive: true } || agency.JurisdictionId != key.JurisdictionId)
            return InterfaceKeyCheck.Refused(InterfaceKeyRefusalReason.AgencyInactive, key);

        return InterfaceKeyCheck.LetIn(new InterfaceCall(key.JurisdictionId, key.AgencyId, key.ConnectionId, key.Id, key.Identifier,
            key.Mode, key.StopsUtc is { } stops && stops < key.ExpiresUtc ? stops : key.ExpiresUtc),
            useIsStale: key.LastUsedUtc is null || key.LastUsedUtc < now - LastUsedEvery);
    }

    /// <summary>
    /// Notes that the key let a call in, for D29's 90 days: for a check whose <see cref="InterfaceKeyCheck.UseIsStale"/> says
    /// so. Only the time is written, so a key stopped in the meantime stays stopped.
    /// </summary>
    public async Task NoteUseAsync(InterfaceCall call, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.InterfaceKeys.IgnoreQueryFilters()
            .Where(k => k.Id == call.KeyId && k.AgencyId == call.AgencyId && (k.LastUsedUtc == null || k.LastUsedUtc < now))
            .ExecuteUpdateAsync(set => set.SetProperty(k => k.LastUsedUtc, now), cancellationToken);
    }
}

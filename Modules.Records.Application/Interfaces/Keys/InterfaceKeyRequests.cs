using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Keys;

// The keys outside systems call in with, for the people who manage them (roadmap 1G.0 PR 3, D25, D28, D29;
// Documents/specs/1G.0-interface-engine.md, "Keys and the systems routes"). Reading them takes interface.read; making,
// replacing and revoking one interface.keys. The key itself is in one answer, the one that made it: no request asks for it
// again, and nothing kept here could give it back.

/// <summary>
/// One key: which one it is, what it is good for now and its dates, never the key.
/// </summary>
/// <param name="Identifier">The part of the key that names it, after its prefix: no secret.</param>
/// <param name="StateLabel">What it is good for now, in plain words.</param>
/// <param name="Works">Whether a call with it is let in now, from its networks.</param>
/// <param name="CanReplace">Whether a new key can take its place now: it is the current one of its mode, and one can be made.</param>
/// <param name="CanRevoke">Whether there is still something to stop.</param>
/// <param name="StopsUtc">When it stopped, or will at the end of its grace period; null while nothing has stopped it.</param>
/// <param name="LastUsedUtc">When it last let a call in, to within a few minutes.</param>
/// <param name="Networks">The network ranges it may call from; empty for anywhere.</param>
public sealed record InterfaceKeyDto(
    Guid Id,
    string Identifier,
    string LastFour,
    InterfaceKeyMode Mode,
    InterfaceKeyState State,
    string StateLabel,
    bool Works,
    bool CanReplace,
    bool CanRevoke,
    DateTime MadeUtc,
    string MadeBy,
    DateTime ExpiresUtc,
    DateTime? StopsUtc,
    DateTime? LastUsedUtc,
    IReadOnlyList<string> Networks);

/// <summary>
/// A connection's keys, newest first, and whether another can be made.
/// </summary>
/// <param name="TakesKeys">Whether the connector's system calls in at all.</param>
/// <param name="CanMake">The modes a key can be made for now: none where the system does not call in, where this server allows no
/// real traffic and the connector reaches a real system, or where each mode has its key.</param>
public sealed record InterfaceKeysDto(bool TakesKeys, IReadOnlyList<InterfaceKeyMode> CanMake, IReadOnlyList<InterfaceKeyDto> Keys);

/// <summary>A key just made: <paramref name="Secret"/> is the whole key, shown this once.</summary>
public sealed record InterfaceKeyMadeDto(string Secret, InterfaceKeyDto Key)
{
    /// <summary>Never the key: a record's own text would print it.</summary>
    public override string ToString() => $"key {Key.Identifier}";
}

/// <summary>A connection's keys.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceKeysQuery(Guid ConnectionId) : IRequest<InterfaceKeysDto>;

/// <summary>Makes a connection's key for one mode, where it has none that works.</summary>
[RequiresPermission(Permissions.InterfaceKeys)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record MakeInterfaceKeyCommand(Guid ConnectionId, InterfaceKeyMode Mode, IReadOnlyList<string>? Networks = null)
    : IRequest<InterfaceKeyMadeDto>;

/// <summary>
/// Makes a new key in the place of a current one, which works on for the agency's grace period.
/// <paramref name="Networks"/> left out keeps the old key's ranges; an empty list drops them.
/// </summary>
[RequiresPermission(Permissions.InterfaceKeys)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ReplaceInterfaceKeyCommand(Guid ConnectionId, Guid KeyId, IReadOnlyList<string>? Networks = null)
    : IRequest<InterfaceKeyMadeDto>;

/// <summary>Stops a key at once. Answers it as it now stands.</summary>
[RequiresPermission(Permissions.InterfaceKeys)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record RevokeInterfaceKeyCommand(Guid ConnectionId, Guid KeyId) : IRequest<InterfaceKeyDto>;

public sealed class MakeInterfaceKeyValidator : AbstractValidator<MakeInterfaceKeyCommand>
{
    public MakeInterfaceKeyValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Mode).IsInEnum().WithMessage("Choose whether the key is for test or for live traffic.");
        RuleFor(x => x.Networks).Must(InterfaceKeyRules.FewEnough).WithMessage(InterfaceKeyRules.TooManyNetworks);
    }
}

public sealed class ReplaceInterfaceKeyValidator : AbstractValidator<ReplaceInterfaceKeyCommand>
{
    public ReplaceInterfaceKeyValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.KeyId).NotEmpty();
        RuleFor(x => x.Networks).Must(InterfaceKeyRules.FewEnough).WithMessage(InterfaceKeyRules.TooManyNetworks);
    }
}

public sealed class RevokeInterfaceKeyValidator : AbstractValidator<RevokeInterfaceKeyCommand>
{
    public RevokeInterfaceKeyValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.KeyId).NotEmpty();
    }
}

/// <summary>What the key handlers share: the connection with its keys, whether one may be made, and the DTOs.</summary>
internal static class InterfaceKeyRules
{
    internal static readonly string TooManyNetworks = $"A key may name at most {InterfaceKeyNetworks.Max} network ranges.";

    public static bool FewEnough(IReadOnlyList<string>? networks) => networks is null || networks.Count <= InterfaceKeyNetworks.Max;

    public static Task<List<InterfaceKey>> KeysOfAsync(
        IQueryable<InterfaceKey> keys, InterfaceConnection connection, CancellationToken cancellationToken) =>
        keys.Where(k => k.ConnectionId == connection.Id && k.AgencyId == connection.AgencyId).ToListAsync(cancellationToken);

    /// <summary>
    /// Refuses a key for a connection whose connector is not the agency's to use now, whose system never calls in, or that
    /// reaches a real system while this server allows no real traffic (D5): a key is what lets that traffic start.
    /// </summary>
    public static void EnsureTakesKeys(
        IInterfaceConnectorRegistry registry, InterfaceConnection connection, AgencySettings settings, bool liveTraffic)
    {
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State).Descriptor;
        if (!connector.TakesKeys)
            throw new DomainException("interface.key.connector",
                "This connection's system does not call in, so it needs no key.");
        if (connector.ReachesRealSystem && !liveTraffic)
            throw new DomainException("interface.live-traffic-off",
                "This server does not allow real traffic with outside systems, so a key can be made only for a simulator.");
    }

    public static InterfaceKey Find(IEnumerable<InterfaceKey> keys, Guid keyId) =>
        keys.FirstOrDefault(k => k.Id == keyId) ?? throw new InvalidOperationException("Key not found.");

    /// <summary>Why no key of a connection with this connector is let in now, whatever its own state, in plain words; null when one is.</summary>
    public static string? NoneIsLetIn(IInterfaceConnectorRegistry registry, string connectorKey, bool liveTraffic) =>
        registry.Find(connectorKey)?.Descriptor switch
        {
            not { TakesKeys: true } => "Refused: this release takes no calls for this connection",
            { ReachesRealSystem: true } when !liveTraffic => "Refused: this server allows no real traffic",
            _ => null,
        };

    /// <param name="noneIsLetIn"><see cref="NoneIsLetIn"/>, null after a key was made: then one is.</param>
    /// <param name="canMake">Whether a key can be made for the connection now, in a mode that fits.</param>
    public static InterfaceKeyDto ToDto(
        InterfaceKey key, InterfaceConnectionStatus connection, DateTime nowUtc, string madeBy, string? noneIsLetIn = null, bool canMake = true)
    {
        var state = key.StateAt(nowUtc, connection);
        var works = InterfaceKey.Works(state);
        return new InterfaceKeyDto(key.Id, key.Identifier, key.LastFour, key.Mode, state,
            works && noneIsLetIn is not null ? noneIsLetIn : InterfaceKindLabels.Of(state),
            works && noneIsLetIn is null, canMake && key.IsCurrentAt(nowUtc, connection), key.CanBeStoppedAt(nowUtc, connection),
            key.MadeUtc, madeBy, key.ExpiresUtc, key.StopsUtc, key.LastUsedUtc, InterfaceKeyNetworks.List(key.AllowedNetworks));
    }

    public static async Task<InterfaceKeyDto> DescribeAsync(
        InterfaceKey key, InterfaceConnection connection, DateTime nowUtc, IUserLookupService users, CancellationToken cancellationToken)
    {
        var names = await users.GetDisplayNamesAsync([key.MadeByUserId], cancellationToken);
        return ToDto(key, connection.Status, nowUtc, MadeBy(names, key));
    }

    public static string MadeBy(IReadOnlyDictionary<Guid, string> names, InterfaceKey key) =>
        names.GetValueOrDefault(key.MadeByUserId) ?? "A former user";
}

public sealed class GetInterfaceKeysHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IOptions<InterfaceHostOptions> host,
    IUserLookupService users, TimeProvider clock)
    : IRequestHandler<GetInterfaceKeysQuery, InterfaceKeysDto>
{
    public async Task<InterfaceKeysDto> Handle(GetInterfaceKeysQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await db.InterfaceConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.ConnectionId && c.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var keys = await InterfaceKeyRules.KeysOfAsync(db.InterfaceKeys.AsNoTracking(), connection, cancellationToken);
        var names = await users.GetDisplayNamesAsync(keys.Select(k => k.MadeByUserId).Distinct(), cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;

        var connector = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State)?.Descriptor;
        var takesKeys = connector is { TakesKeys: true };
        var may = takesKeys && (!connector!.ReachesRealSystem || host.Value.LiveTraffic);
        var noneIsLetIn = InterfaceKeyRules.NoneIsLetIn(registry, connection.ConnectorKey, host.Value.LiveTraffic);
        return new InterfaceKeysDto(
            takesKeys,
            may
                ? InterfaceConnection.KeyModesFor(connection.Status)
                    .Where(mode => !keys.Any(k => k.Mode == mode && k.IsCurrentAt(now, connection.Status))).ToList()
                : [],
            keys.OrderByDescending(k => k.MadeUtc).ThenBy(k => k.Identifier, StringComparer.Ordinal)
                .Select(k => InterfaceKeyRules.ToDto(k, connection.Status, now, InterfaceKeyRules.MadeBy(names, k), noneIsLetIn, may)).ToList());
    }
}

public sealed class MakeInterfaceKeyHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IOptions<InterfaceHostOptions> host,
    IUserLookupService users, TimeProvider clock)
    : IRequestHandler<MakeInterfaceKeyCommand, InterfaceKeyMadeDto>
{
    public async Task<InterfaceKeyMadeDto> Handle(MakeInterfaceKeyCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        InterfaceKeyRules.EnsureTakesKeys(registry, connection, settings, host.Value.LiveTraffic);
        var keys = await InterfaceKeyRules.KeysOfAsync(db.InterfaceKeys, connection, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;

        var made = InterfaceKeySecret.New(request.Mode);
        var key = connection.MakeKey(keys, request.Mode, made.Identifier, made.SecretHash, made.LastFour,
            InterfaceKeyNetworks.Checked(request.Networks), InterfaceSettings.From(settings).KeyLifetimeDays, tenant.GetUserId(), now);
        db.InterfaceKeys.Add(key);
        await db.SaveChangesAsync(cancellationToken);
        return new InterfaceKeyMadeDto(made.Text, await InterfaceKeyRules.DescribeAsync(key, connection, now, users, cancellationToken));
    }
}

public sealed class ReplaceInterfaceKeyHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IOptions<InterfaceHostOptions> host,
    IUserLookupService users, TimeProvider clock)
    : IRequestHandler<ReplaceInterfaceKeyCommand, InterfaceKeyMadeDto>
{
    public async Task<InterfaceKeyMadeDto> Handle(ReplaceInterfaceKeyCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        InterfaceKeyRules.EnsureTakesKeys(registry, connection, settings, host.Value.LiveTraffic);
        var keys = await InterfaceKeyRules.KeysOfAsync(db.InterfaceKeys, connection, cancellationToken);
        var old = InterfaceKeyRules.Find(keys, request.KeyId);
        var own = InterfaceSettings.From(settings);
        var now = clock.GetUtcNow().UtcDateTime;

        var made = InterfaceKeySecret.New(old.Mode);
        var key = connection.ReplaceKey(keys, old, made.Identifier, made.SecretHash, made.LastFour,
            request.Networks is null ? old.AllowedNetworks : InterfaceKeyNetworks.Checked(request.Networks),
            own.KeyLifetimeDays, own.KeyGraceHours, tenant.GetUserId(), now);
        db.InterfaceKeys.Add(key);
        await db.SaveChangesAsync(cancellationToken);
        return new InterfaceKeyMadeDto(made.Text, await InterfaceKeyRules.DescribeAsync(key, connection, now, users, cancellationToken));
    }
}

/// <summary>Nothing about the connector or the host stands in the way of stopping a key.</summary>
public sealed class RevokeInterfaceKeyHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, TimeProvider clock)
    : IRequestHandler<RevokeInterfaceKeyCommand, InterfaceKeyDto>
{
    public async Task<InterfaceKeyDto> Handle(RevokeInterfaceKeyCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var keys = await InterfaceKeyRules.KeysOfAsync(db.InterfaceKeys, connection, cancellationToken);
        var key = InterfaceKeyRules.Find(keys, request.KeyId);
        var now = clock.GetUtcNow().UtcDateTime;
        connection.RevokeKey(key, tenant.GetUserId(), now);
        await db.SaveChangesAsync(cancellationToken);
        return await InterfaceKeyRules.DescribeAsync(key, connection, now, users, cancellationToken);
    }
}

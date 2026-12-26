using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Sending;

// How a connection calls the other system (roadmap 1G.0 PR 13): the address the platform operator approved, the secret its messages are signed with, and whether the
// other side answers. No answer holds the secret, or anything of a record.

/// <summary>How a connection that sends is set up.</summary>
/// <param name="CallsOut">It calls an address outside this server; false for a simulator.</param>
/// <param name="Signs">What it sends is signed, so it needs a secret.</param>
/// <param name="Address">The approved address; null where there is none, and for a simulator.</param>
/// <param name="SecretEndsUtc">From then on nothing is sent until another is stored.</param>
/// <param name="Needs">What is missing before anything can be sent, in plain words that finish "Nothing can be sent yet:".</param>
/// <param name="CheckRefusal">Why the connection cannot be checked now; null when it can.</param>
public sealed record InterfaceSendingDto(
    bool CallsOut, bool Signs, string? Address, bool HasSecret, DateTime? SecretStoredUtc, string? SecretStoredBy, DateTime? SecretEndsUtc,
    IReadOnlyList<string> Needs, string? CheckRefusal);

/// <summary>What came of asking the other system.</summary>
/// <param name="Answered">It is there and takes a message signed as ours.</param>
/// <param name="Cause">What was wrong, where it did not.</param>
/// <param name="Reason">The same in plain words.</param>
public sealed record InterfaceCheckDto(bool Answered, InterfaceFailureCause? Cause, string? Reason);

/// <summary>How a connection calls its other system; null fields and no needs for one that does not.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceSendingQuery(Guid ConnectionId) : IRequest<InterfaceSendingDto>;

/// <summary>Stores the secret that the other party gave, in the place of the one before it.</summary>
[RequiresPermission(Permissions.InterfaceKeys)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record StoreInterfaceSigningSecretCommand(Guid ConnectionId, [property: AuditRedact(AuditMask.Omit)] string Secret) : IRequest<InterfaceSendingDto>
{
    /// <summary>Never the secret: a record's own text would print it.</summary>
    public override string ToString() => $"the signing secret of connection {ConnectionId}";
}

/// <summary>Asks the other system whether it is there and takes what is signed as ours. It is told of no record.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record CheckInterfaceConnectionCommand(Guid ConnectionId) : IRequest<InterfaceCheckDto>;

public sealed class StoreInterfaceSigningSecretValidator : AbstractValidator<StoreInterfaceSigningSecretCommand>
{
    public StoreInterfaceSigningSecretValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        // Its length and characters are the domain's to refuse. No message here quotes a value.
        RuleFor(x => x.Secret).NotEmpty().WithMessage("Enter the secret the other party gave you.");
    }
}

public sealed class CheckInterfaceConnectionValidator : AbstractValidator<CheckInterfaceConnectionCommand>
{
    public CheckInterfaceConnectionValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

/// <summary>What the handlers share.</summary>
internal static class InterfaceSendingRules
{
    public const string LiveTrafficOff = "This server does not allow real traffic with outside systems, so a real system is not called.";

    /// <summary>Why <paramref name="connector"/>'s other side cannot be asked now; null when it can.</summary>
    public static string? CheckRefusal(IInterfaceConnector? connector, InterfaceConnectionStatus status, bool liveTraffic, IReadOnlyList<string> needs) =>
        status == InterfaceConnectionStatus.Retired ? "The connection is retired."
        : connector is null ? "The connection's connector is not available to the agency."
        : connector is not IInterfaceChecker ? "The connection does not call another system, so there is nothing to check."
        : connector.Descriptor.ReachesRealSystem && !liveTraffic ? LiveTrafficOff
        : needs.Count > 0 ? $"Nothing can be sent yet: {string.Join("; ", needs)}."
        : null;

    public static async Task<InterfaceSendingDto> DescribeAsync(
        IInterfaceConnector? connector, InterfaceConnection connection, InterfaceSendingSetUp setUp, bool liveTraffic, IUserLookupService users, CancellationToken cancellationToken)
    {
        var storedBy = setUp.Stored is { } stored
            ? (await users.GetDisplayNamesAsync([stored.StoredByUserId], cancellationToken)).GetValueOrDefault(stored.StoredByUserId) ?? "A former user"
            : null;
        // The page says all of it, as the worker sees it (InterfaceSending.ToSendAsync), which stops at the first.
        var needs = connector is { Descriptor.ReachesRealSystem: true } && !liveTraffic && connection.Status != InterfaceConnectionStatus.Retired
            ? [InterfaceSending.TrafficNeeded, .. setUp.Needs]
            : setUp.Needs;
        return new InterfaceSendingDto(
            connector?.Descriptor.Transport == InterfaceTransport.HttpsOut, connector?.Descriptor.SignsRequests ?? false, setUp.Address?.Url.AbsoluteUri,
            setUp.Stored is not null, setUp.Stored?.StoredUtc, storedBy, setUp.Stored?.EndsUtc, needs,
            CheckRefusal(connector, connection.Status, liveTraffic, setUp.Needs));
    }

    public static readonly InterfaceSendingSetUp Nothing = new(null, null, null, []);
}

public sealed class GetInterfaceSendingHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host,
    IUserLookupService users, TimeProvider clock)
    : IRequestHandler<GetInterfaceSendingQuery, InterfaceSendingDto>
{
    public async Task<InterfaceSendingDto> Handle(GetInterfaceSendingQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State);
        // A retired connection needs nothing more.
        var setUp = connector is null || connection.Status == InterfaceConnectionStatus.Retired
            ? InterfaceSendingRules.Nothing
            : await InterfaceSending.ReadAsync(
                db.InterfaceSigningSecrets, protector, host.CurrentValue, connector.Descriptor, connection.Id, agencyId, clock.GetUtcNow().UtcDateTime, cancellationToken);
        return await InterfaceSendingRules.DescribeAsync(connector, connection, setUp, host.CurrentValue.LiveTraffic, users, cancellationToken);
    }
}

public sealed class StoreInterfaceSigningSecretHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host,
    IUserLookupService users, TimeProvider clock)
    : IRequestHandler<StoreInterfaceSigningSecretCommand, InterfaceSendingDto>
{
    public async Task<InterfaceSendingDto> Handle(StoreInterfaceSigningSecretCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State);
        if (!connector.Descriptor.SignsRequests)
            throw new DomainException("interface.secret.connector", "This connection signs nothing it sends, so it needs no secret.");
        // As with a key (D5): what lets real traffic start is not taken where there is none.
        if (connector.Descriptor.ReachesRealSystem && !host.CurrentValue.LiveTraffic)
            throw new DomainException("interface.live-traffic-off", "This server does not allow real traffic with outside systems, so it takes a secret only for a simulator.");

        var secret = InterfaceSigningSecret.Checked(request.Secret);
        var now = clock.GetUtcNow().UtcDateTime;
        var held = await db.InterfaceSigningSecrets.FirstOrDefaultAsync(s => s.ConnectionId == connection.Id && s.AgencyId == agencyId, cancellationToken);
        var stored = connection.StoreSigningSecret(
            held, await InterfaceSending.ProtectAsync(protector, connection.Id, secret, cancellationToken), InterfaceSettings.From(settings).KeyLifetimeDays, tenant.GetUserId(), now);
        if (held is null)
            db.InterfaceSigningSecrets.Add(stored);
        await db.SaveChangesAsync(cancellationToken);
        // What waited because the other system refused the old one need not wait longer.
        await InterfaceSendAgain.TryNowAsync(db, connection.Id, now, cancellationToken);

        var setUp = await InterfaceSending.ReadAsync(
            db.InterfaceSigningSecrets, protector, host.CurrentValue, connector.Descriptor, connection.Id, agencyId, now, cancellationToken);
        return await InterfaceSendingRules.DescribeAsync(connector, connection, setUp, host.CurrentValue.LiveTraffic, users, cancellationToken);
    }
}

/// <summary>
/// An answer ends a problem of the connection's, and what waited goes at once; no answer starts none, since a check is one try by a person who is told of it, and the
/// worker's own tries say how the sending stands.
/// </summary>
public sealed class CheckInterfaceConnectionHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host,
    TimeProvider clock)
    : IRequestHandler<CheckInterfaceConnectionCommand, InterfaceCheckDto>
{
    /// <summary>How long the person waits for the other system.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public const string TimedOutReason = "The other system did not answer in time.";

    /// <summary>What saving the audit row has, however the check ended: the call was made, whether or not the person waited for it.</summary>
    private static readonly TimeSpan SayTime = TimeSpan.FromSeconds(5);

    public async Task<InterfaceCheckDto> Handle(CheckInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        // Not tracked: it is read again to say what came of the call, which can take seconds, and somebody may save the connection meanwhile.
        var connection = await db.InterfaceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.ConnectionId && c.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State);
        var setUp = connector is null
            ? InterfaceSendingRules.Nothing
            : await InterfaceSending.ReadAsync(
                db.InterfaceSigningSecrets, protector, host.CurrentValue, connector.Descriptor, connection.Id, agencyId, clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (InterfaceSendingRules.CheckRefusal(connector, connection.Status, host.CurrentValue.LiveTraffic, setUp.Needs) is { } refusal)
            throw new DomainException("interface.check", refusal);

        InterfaceDeliveryOutcome? outcome = null;
        try
        {
            outcome = await AskAsync((IInterfaceChecker)connector!, setUp.Context(connection, Timeout), cancellationToken);
        }
        finally
        {
            await SayAsync(agencyId, connection.Id, outcome);
        }
        if (outcome.Kind != InterfaceOutcomeKind.Delivered)
            return new InterfaceCheckDto(false, outcome.Cause, outcome.Reason);
        await EndProblemAsync(connection, cancellationToken);
        return new InterfaceCheckDto(true, null, null);
    }

    private static async Task<InterfaceDeliveryOutcome> AskAsync(IInterfaceChecker connector, InterfaceSendContext context, CancellationToken cancellationToken)
    {
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        giveUp.CancelAfter(Timeout);
        try
        {
            return await connector.CheckAsync(context, giveUp.Token).WaitAsync(giveUp.Token);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && giveUp.IsCancellationRequested)
        {
            return InterfaceDeliveryOutcome.Retry(InterfaceFailureCause.TimedOut, TimedOutReason);
        }
    }

    /// <summary>Its audit row: which connection called its other system, and what came of it. The request's own row cannot say either.</summary>
    private async Task SayAsync(Guid agencyId, Guid connectionId, InterfaceDeliveryOutcome? outcome)
    {
        using var enough = new CancellationTokenSource(SayTime);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, connectionId, enough.Token);
        connection.Checked(outcome is { Kind: InterfaceOutcomeKind.Delivered } ? InterfaceFailureCause.None : outcome?.Cause);
        db.TouchConcurrencyToken(connection);
        await db.SaveChangesAsync(enough.Token);
    }

    private async Task EndProblemAsync(InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var health = await db.InterfaceConnectionHealth.FirstOrDefaultAsync(h => h.ConnectionId == connection.Id && h.AgencyId == connection.AgencyId, cancellationToken);
        if (health is null || health.FailuresInRow == 0)
            return;
        var now = clock.GetUtcNow().UtcDateTime;
        health.Answered(now);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return; // A record's try ended at the same moment: what it says of the other system is newer.
        }
        await InterfaceSendAgain.TryNowAsync(db, connection.Id, now, cancellationToken);
    }
}

using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Connections;

// The interface engine's connections (roadmap 1G.0 PR 1, D1 to D6, D34, D35; Documents/specs/1G.0-interface-engine.md).
// Reading connections takes interface.read; making and changing one interface.configure; turning one on, pausing or
// retiring it, and having it accept by itself (D17), interface.activate. A connection holds no record and no person, so reads are audited as reference reads and
// every change as administration, always recorded (CJIS AC-2(4)).

/// <summary>A message type a connector reads or writes (D1).</summary>
/// <param name="SentByRule">A rule of the agency's says whether and when it is sent (PR 12b).</param>
public sealed record InterfaceMessageTypeDto(string Key, int Version, InterfaceDirection Direction, string Name, string Description, bool SentByRule);

/// <summary>
/// A connector the agency may set up (D1, D6), as the catalog shows it. <paramref name="CanGoLive"/> is false for a
/// connector that reaches a real system while this server allows no real traffic (D5): such a connection stays in test.
/// <paramref name="Mapped"/> is true when its messages go through a mapping the agency makes, which set-up then includes.
/// <paramref name="TakesKeys"/> is true when the other system calls in with a key the agency gives it (D25), and <paramref name="NeedsKey"/> when the
/// connection is for nothing until it does: one that sends as well works without.
/// <paramref name="SignsRequests"/> is true when what it sends is signed with a secret the other party gives the agency (D30).
/// </summary>
public sealed record InterfaceConnectorDto(
    string Key,
    string Name,
    string Description,
    InterfaceSystemKind SystemKind,
    InterfaceDirection Direction,
    IReadOnlyList<InterfaceMessageTypeDto> MessageTypes,
    InterfaceTransport Transport,
    InterfaceDestinationKind DestinationKind,
    string DestinationKindLabel,
    string? State,
    bool ReachesRealSystem,
    bool NeedsAgreement,
    bool CanGoLive,
    string Carries,
    bool Mapped,
    bool TakesKeys,
    bool NeedsKey,
    bool SignsRequests);

/// <summary>One of the agency's connections, as the list shows it.</summary>
public sealed record InterfaceConnectionSummaryDto(
    Guid Id,
    string Name,
    string ConnectorKey,
    string ConnectorName,
    InterfaceConnectionStatus Status,
    string StatusLabel,
    DateOnly? AgreementReviewDue,
    bool AgreementReviewIsDue,
    long Version);

/// <summary>The agreement a connection runs under (D3), as recorded.</summary>
public sealed record InterfaceAgreementDto(
    string? OtherParty,
    string? OtherPartyOri,
    InterfaceDestinationKind DestinationKind,
    string? KindConfirmedBy,
    DateOnly? SignedOn,
    DateOnly? ReviewDue,
    bool VendorCloud,
    bool SecurityAddendumSigned,
    bool NoOtherUseOfData);

/// <summary>
/// One connection in full: its connector, status, agreement and, in plain words, what it still needs before it can start
/// testing (<paramref name="OutstandingSteps"/>) and before it can go live (<paramref name="BeforeLive"/>).
/// </summary>
/// <param name="ConnectorAvailable">False when its connector is no longer in this release or not offered to the agency's state.</param>
/// <param name="AgreementMissing">What the agreement lacks, when the connector needs one (D3); empty otherwise.</param>
/// <param name="AgreementReviewIsDue">
/// The agreement's review date has passed (CJIS CA-3 c), on a connection not retired: a live one keeps running and should be
/// reviewed; one whose connector needs an agreement cannot go live again until the review is recorded (<paramref name="BeforeLive"/>).
/// </param>
/// <param name="AcceptsAutomatically">
/// The engine answers this connection's suggestions itself where it can do so cleanly (D17), and leaves the rest in the review queue.
/// </param>
/// <param name="CanAcceptAutomatically">Whether what the connector brings makes suggestions: it receives calls for service.</param>
public sealed record InterfaceConnectionDto(
    Guid Id,
    string Name,
    InterfaceConnectorDto? Connector,
    string ConnectorKey,
    bool ConnectorAvailable,
    InterfaceConnectionStatus Status,
    string StatusLabel,
    InterfaceAgreementDto Agreement,
    IReadOnlyList<string> AgreementMissing,
    bool AgreementReviewIsDue,
    IReadOnlyList<string> OutstandingSteps,
    IReadOnlyList<string> BeforeLive,
    bool SecondPersonRequired,
    long Version,
    bool AcceptsAutomatically = false,
    bool CanAcceptAutomatically = false);

/// <summary>One change in a connection's history (D2): when, by whom, what.</summary>
public sealed record InterfaceConnectionChangeDto(DateTime ChangedAtUtc, Guid ChangedByUserId, string ChangedBy, string Kind, string Summary);

/// <summary>
/// The agreement as a request sends it (D3). A review date left out is three years after the date signed; the date signed is
/// today or earlier and the review date at most three years from today, on the agency's date (CJIS CA-3 c).
/// </summary>
public sealed record InterfaceAgreementInput(
    [property: AuditRedact(AuditMask.FreeText)] string? OtherParty,
    string? OtherPartyOri,
    InterfaceDestinationKind DestinationKind,
    [property: AuditRedact(AuditMask.Omit)] string? KindConfirmedBy,
    DateOnly? SignedOn,
    DateOnly? ReviewDue,
    bool VendorCloud,
    bool SecurityAddendumSigned,
    bool NoOtherUseOfData);

/// <summary>The connectors the agency may set up (D1, D6): every one in this release, but another state's.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceConnectorsQuery : IRequest<IReadOnlyList<InterfaceConnectorDto>>;

/// <summary>The agency's connections, retired ones only when asked.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceConnectionsQuery(bool IncludeRetired = false) : IRequest<IReadOnlyList<InterfaceConnectionSummaryDto>>;

/// <summary>One of the agency's connections; another agency's is "Connection not found.".</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceConnectionQuery(Guid ConnectionId) : IRequest<InterfaceConnectionDto>;

/// <summary>A connection's history, newest first (D2).</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceConnectionHistoryQuery(Guid ConnectionId) : IRequest<IReadOnlyList<InterfaceConnectionChangeDto>>;

/// <summary>Makes a connection of the agency to a connector, in set-up (D2). Returns its id.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record CreateInterfaceConnectionCommand(string ConnectorKey, [property: AuditRedact(AuditMask.FreeText)] string Name) : IRequest<Guid>;

/// <summary>Renames a connection. <paramref name="ExpectedVersion"/> is the version the editor loaded; returns the new one.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record RenameInterfaceConnectionCommand(Guid ConnectionId, [property: AuditRedact(AuditMask.FreeText)] string Name, long ExpectedVersion)
    : IRequest<long>;

/// <summary>Records the agreement a connection runs under (D3). Returns the new version.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record RecordInterfaceAgreementCommand(Guid ConnectionId, InterfaceAgreementInput Agreement, long ExpectedVersion) : IRequest<long>;

/// <summary>Moves a connection from set-up to test once its set-up steps are done (D2). Returns the new version.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record StartTestingInterfaceConnectionCommand(Guid ConnectionId, long ExpectedVersion) : IRequest<long>;

/// <summary>Puts a connection live, from test or paused (D2, D3, D5, D35). Returns the new version.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ActivateInterfaceConnectionCommand(Guid ConnectionId, long ExpectedVersion) : IRequest<long>;

/// <summary>Pauses a live connection. Returns the new version.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record PauseInterfaceConnectionCommand(Guid ConnectionId, long ExpectedVersion) : IRequest<long>;

/// <summary>Retires a connection for good (D2): it keeps its history. Returns the new version.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record RetireInterfaceConnectionCommand(Guid ConnectionId, long ExpectedVersion) : IRequest<long>;

/// <summary>
/// "Accept incoming data automatically" (D17): has the engine answer the connection's suggestions itself, or leaves them to a person again.
/// Returns the new version. With <c>interface.activate</c>, as putting it live: both say what an outside system changes here.
/// </summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record SetAutomaticAcceptanceCommand(Guid ConnectionId, bool On, long ExpectedVersion) : IRequest<long>;

public sealed class CreateInterfaceConnectionValidator : AbstractValidator<CreateInterfaceConnectionCommand>
{
    public CreateInterfaceConnectionValidator()
    {
        RuleFor(x => x.ConnectorKey).NotEmpty().WithMessage("Choose a connector.")
            .MaximumLength(InterfaceConnection.ConnectorKeyMaxLength);
        RuleFor(x => x.Name).NotEmpty().WithMessage("Give the connection a name.")
            .MaximumLength(InterfaceConnection.NameMaxLength)
            .Must(name => name is null || InterfaceConnection.UnsafeInName(name.Trim()) is null)
            .WithMessage(x => $"A connection's name cannot hold {InterfaceConnection.UnsafeInName(x.Name.Trim())}.");
    }
}

public sealed class RenameInterfaceConnectionValidator : AbstractValidator<RenameInterfaceConnectionCommand>
{
    public RenameInterfaceConnectionValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().WithMessage("Give the connection a name.")
            .MaximumLength(InterfaceConnection.NameMaxLength)
            .Must(name => name is null || InterfaceConnection.UnsafeInName(name.Trim()) is null)
            .WithMessage(x => $"A connection's name cannot hold {InterfaceConnection.UnsafeInName(x.Name.Trim())}.");
    }
}

public sealed class RecordInterfaceAgreementValidator : AbstractValidator<RecordInterfaceAgreementCommand>
{
    public RecordInterfaceAgreementValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Agreement).NotNull();
        RuleFor(x => x.Agreement.OtherParty).MaximumLength(InterfaceConnection.OtherPartyMaxLength).When(x => x.Agreement is not null);
        RuleFor(x => x.Agreement.KindConfirmedBy).MaximumLength(InterfaceConnection.ConfirmedByMaxLength).When(x => x.Agreement is not null);
        RuleFor(x => x.Agreement.OtherPartyOri)
            .Must(ori => string.IsNullOrWhiteSpace(ori) || NibrsSettings.IsValidOri(ori))
            .WithMessage("An ORI is nine capital letters and digits.")
            .When(x => x.Agreement is not null);
        RuleFor(x => x.Agreement.DestinationKind).IsInEnum().When(x => x.Agreement is not null);
        RuleFor(x => x.Agreement.ReviewDue)
            .Must((x, due) => due is null || x.Agreement.SignedOn is null || due > x.Agreement.SignedOn)
            .WithMessage("The next review comes after the date signed.")
            .When(x => x.Agreement is not null);
    }
}

public sealed class StartTestingInterfaceConnectionValidator : AbstractValidator<StartTestingInterfaceConnectionCommand>
{
    public StartTestingInterfaceConnectionValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class ActivateInterfaceConnectionValidator : AbstractValidator<ActivateInterfaceConnectionCommand>
{
    public ActivateInterfaceConnectionValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class PauseInterfaceConnectionValidator : AbstractValidator<PauseInterfaceConnectionCommand>
{
    public PauseInterfaceConnectionValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class RetireInterfaceConnectionValidator : AbstractValidator<RetireInterfaceConnectionCommand>
{
    public RetireInterfaceConnectionValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class SetAutomaticAcceptanceValidator : AbstractValidator<SetAutomaticAcceptanceCommand>
{
    public SetAutomaticAcceptanceValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

/// <summary>What the connection handlers share: the agency, the connector, the steps and the DTOs.</summary>
internal static class InterfaceConnectionRules
{
    internal const string NotFound = "Connection not found.";

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before working with its connections.");
        return agencyId;
    }

    /// <summary>The agency's connection, or "Connection not found.": another agency's is never found.</summary>
    public static async Task<InterfaceConnection> FindAsync(
        IApplicationDbContext db, Guid agencyId, Guid connectionId, CancellationToken cancellationToken)
        => await db.InterfaceConnections.FirstOrDefaultAsync(c => c.Id == connectionId && c.AgencyId == agencyId, cancellationToken)
           ?? throw new InvalidOperationException(NotFound);

    /// <summary>The agency's connection at <paramref name="expectedVersion"/>; one changed meanwhile is a conflict to reload.</summary>
    public static async Task<InterfaceConnection> FindAtVersionAsync(
        IApplicationDbContext db, Guid agencyId, Guid connectionId, long expectedVersion, CancellationToken cancellationToken)
    {
        var connection = await FindAsync(db, agencyId, connectionId, cancellationToken);
        if (connection.Version != expectedVersion)
            throw new RecordVersionConflictException("connection");
        return connection;
    }

    /// <summary>True when the agency may use <paramref name="connector"/>: any state's, or a state connector of its own state (D6).</summary>
    public static bool OfferedIn(IInterfaceConnector connector, StateProfile state) =>
        connector.Descriptor.OfferedIn(state);

    /// <summary>
    /// The connector of <paramref name="connection"/> when it is in this release and offered to the agency's state (D6);
    /// otherwise a refusal, since nothing can be done with a connector the agency may not use.
    /// </summary>
    public static IInterfaceConnector RequireConnector(IInterfaceConnectorRegistry registry, InterfaceConnection connection, StateProfile state)
        => Available(registry, connection.ConnectorKey, state)
           ?? throw new DomainException("interface.connector.unavailable",
               "This connection's connector is not available to the agency in this release. Retire the connection.");

    public static IInterfaceConnector? Available(IInterfaceConnectorRegistry registry, string key, StateProfile state) =>
        registry.Find(key) is { } connector && OfferedIn(connector, state) ? connector : null;

    /// <summary>
    /// The set-up steps the connector needs that are not done, in plain words (D2): the name is required when it is made, and
    /// a mapped connector needs a mapping live for each message type it receives (PR 4).
    /// </summary>
    public static Task<IReadOnlyList<string>> OutstandingStepsAsync(
        IApplicationDbContext db, IInterfaceConnector connector, InterfaceConnection connection, CancellationToken cancellationToken) =>
        Mapping.InterfaceMappingRules.OutstandingStepsAsync(db, connector, connection, cancellationToken);

    /// <summary>
    /// Whether the agreement's review date has passed, on the agency's date (CJIS CA-3 c): the same test
    /// <see cref="InterfaceConnection.Activate"/> refuses on. Never for a retired connection, which runs under nothing.
    /// </summary>
    public static bool ReviewIsDue(InterfaceConnection connection, DateOnly agencyToday) =>
        connection.Status != InterfaceConnectionStatus.Retired && connection.AgreementReviewDue is { } due && due < agencyToday;

    /// <summary>Today in the agency's time zone.</summary>
    public static DateOnly AgencyToday(AgencySettings settings, TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            clock.GetUtcNow().UtcDateTime, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId))));

    /// <summary>True when what the connector brings makes suggestions (D13), so there is something to accept: it receives calls for service.</summary>
    public static bool MakesSuggestions(IInterfaceConnector connector) =>
        connector.Descriptor.MessageTypes.Any(t => t.Key == CallForServiceMessage.Key && t.Direction != InterfaceDirection.Outbound);

    public static bool SecondPersonRequired(AgencySettings settings) => InterfaceSettings.From(settings).SecondPersonActivates;

    public static InterfaceConnectorDto ToDto(IInterfaceConnector connector, bool liveTraffic)
    {
        var d = connector.Descriptor;
        return new InterfaceConnectorDto(d.Key, d.Name, d.Description, d.SystemKind, d.Direction,
            d.MessageTypes.Select(t => new InterfaceMessageTypeDto(t.Key, t.Version, t.Direction, t.Name, t.Description, t.SentByRule)).ToList(),
            d.Transport, d.DestinationKind, InterfaceKindLabels.Of(d.DestinationKind), d.State, d.ReachesRealSystem, d.NeedsAgreement,
            CanGoLive: !d.ReachesRealSystem || liveTraffic, d.Maximum.Description, d.Mapped, d.TakesKeys, d.NeedsKey, d.SignsRequests);
    }

    /// <summary>
    /// What about the connection itself still stands between it and going live (or going live again), in plain words:
    /// its status, its connector, the host's switch, its agreement and the agreement's review, and what sending on it needs
    /// (<paramref name="sendingNeeds"/>, <see cref="InterfaceSendingSetUp.Needs"/>). Not who may do it: the
    /// second-person rule (<c>secondPersonRequired</c>) depends on the caller, and an activation from live is refused by
    /// its status.
    /// </summary>
    public static IReadOnlyList<string> BeforeLive(
        InterfaceConnection connection, IInterfaceConnector? connector, bool liveTraffic, DateOnly agencyToday, IReadOnlyList<string> sendingNeeds)
    {
        var before = new List<string>();
        if (connection.Status == InterfaceConnectionStatus.Retired)
            return ["it is retired"];
        if (connector is null)
            return [InterfaceSending.ConnectorNotAvailable];
        if (connection.Status == InterfaceConnectionStatus.Setup)
            before.Add("start testing it");
        var d = connector.Descriptor;
        if (d.ReachesRealSystem && !liveTraffic)
            before.Add(InterfaceSending.TrafficNeeded);
        if (d.NeedsAgreement)
        {
            if (connection.Agreement.Missing(d.DestinationKind) is { Count: > 0 } missing)
                before.Add("record the agreement: " + string.Join(", ", missing));
            else if (connection.AgreementReviewDue < agencyToday)
                before.Add("record the agreement's review");
        }
        before.AddRange(sendingNeeds);
        return before;
    }
}

public sealed class GetInterfaceConnectorsHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IOptions<InterfaceHostOptions> host)
    : IRequestHandler<GetInterfaceConnectorsQuery, IReadOnlyList<InterfaceConnectorDto>>
{
    public async Task<IReadOnlyList<InterfaceConnectorDto>> Handle(GetInterfaceConnectorsQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, InterfaceConnectionRules.RequireAgency(tenant), cancellationToken);
        return registry.All
            .Where(c => InterfaceConnectionRules.OfferedIn(c, settings.State))
            .Select(c => InterfaceConnectionRules.ToDto(c, host.Value.LiveTraffic))
            .ToList();
    }
}

public sealed class GetInterfaceConnectionsHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<GetInterfaceConnectionsQuery, IReadOnlyList<InterfaceConnectionSummaryDto>>
{
    public async Task<IReadOnlyList<InterfaceConnectionSummaryDto>> Handle(GetInterfaceConnectionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var today = InterfaceConnectionRules.AgencyToday(settings, clock);
        var connections = await db.InterfaceConnections.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && (request.IncludeRetired || c.Status != InterfaceConnectionStatus.Retired))
            .ToListAsync(cancellationToken);
        return connections
            .OrderBy(c => c.Status == InterfaceConnectionStatus.Retired)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new InterfaceConnectionSummaryDto(c.Id, c.Name, c.ConnectorKey,
                registry.Find(c.ConnectorKey)?.Descriptor.Name ?? c.ConnectorKey, c.Status, InterfaceKindLabels.Of(c.Status),
                c.AgreementReviewDue, InterfaceConnectionRules.ReviewIsDue(c, today), c.Version))
            .ToList();
    }
}

public sealed class GetInterfaceConnectionHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptions<InterfaceHostOptions> host,
    TimeProvider clock)
    : IRequestHandler<GetInterfaceConnectionQuery, InterfaceConnectionDto>
{
    public async Task<InterfaceConnectionDto> Handle(GetInterfaceConnectionQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await db.InterfaceConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.ConnectionId && c.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var today = InterfaceConnectionRules.AgencyToday(settings, clock);
        var liveTraffic = host.Value.LiveTraffic;
        var connector = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State);
        var a = connection.Agreement;
        return new InterfaceConnectionDto(
            connection.Id,
            connection.Name,
            connector is null ? null : InterfaceConnectionRules.ToDto(connector, liveTraffic),
            connection.ConnectorKey,
            connector is not null,
            connection.Status,
            InterfaceKindLabels.Of(connection.Status),
            new InterfaceAgreementDto(a.OtherParty, a.OtherPartyOri, a.DestinationKind, a.KindConfirmedBy, a.SignedOn, a.ReviewDue,
                a.VendorCloud, a.SecurityAddendumSigned, a.NoOtherUseOfData),
            connector is { Descriptor.NeedsAgreement: true } ? a.Missing(connector.Descriptor.DestinationKind) : [],
            InterfaceConnectionRules.ReviewIsDue(connection, today),
            connector is null ? [] : await InterfaceConnectionRules.OutstandingStepsAsync(db, connector, connection, cancellationToken),
            InterfaceConnectionRules.BeforeLive(connection, connector, liveTraffic, today,
                connector is null || connection.Status == InterfaceConnectionStatus.Retired ? [] : (await InterfaceSending.ReadAsync(
                    db.InterfaceSigningSecrets, protector, host.Value, connector.Descriptor, connection.Id, agencyId, clock.GetUtcNow().UtcDateTime, cancellationToken)).Needs),
            InterfaceConnectionRules.SecondPersonRequired(settings),
            connection.Version,
            connection.AcceptsAutomatically,
            connector is not null && InterfaceConnectionRules.MakesSuggestions(connector));
    }
}

public sealed class GetInterfaceConnectionHistoryHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetInterfaceConnectionHistoryQuery, IReadOnlyList<InterfaceConnectionChangeDto>>
{
    public async Task<IReadOnlyList<InterfaceConnectionChangeDto>> Handle(GetInterfaceConnectionHistoryQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        if (!await db.InterfaceConnections.AnyAsync(c => c.Id == request.ConnectionId && c.AgencyId == agencyId, cancellationToken))
            throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var changes = await db.InterfaceConnectionChanges.AsNoTracking()
            .Where(c => c.ConnectionId == request.ConnectionId && c.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var names = await users.GetDisplayNamesAsync(changes.Select(c => c.ChangedByUserId).Distinct(), cancellationToken);
        return changes
            .OrderByDescending(c => c.ConnectionVersion)
            .Select(c => new InterfaceConnectionChangeDto(c.ChangedAtUtc, c.ChangedByUserId,
                c.ChangedByUserId == InterfaceConnectionChange.TheSystem
                    ? "The system"
                    : names.GetValueOrDefault(c.ChangedByUserId) ?? "A former user", c.Kind, c.Summary))
            .ToList();
    }
}

public sealed class CreateInterfaceConnectionHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<CreateInterfaceConnectionCommand, Guid>
{
    public async Task<Guid> Handle(CreateInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // D6: a state's connector is offered only to an agency of that state, and the handler holds it, not the screen.
        var connector = InterfaceConnectionRules.Available(registry, request.ConnectorKey.Trim(), settings.State)
            ?? throw new DomainException("interface.connector.unavailable", "That connector is not available to the agency.");
        var connection = InterfaceConnection.Create(tenant.GetJurisdictionId(), agencyId, connector.Descriptor.Key, request.Name,
            tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        db.InterfaceConnections.Add(connection);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Id;
    }
}

public sealed class RenameInterfaceConnectionHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<RenameInterfaceConnectionCommand, long>
{
    public async Task<long> Handle(RenameInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        connection.Rename(request.Name, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}

public sealed class RecordInterfaceAgreementHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<RecordInterfaceAgreementCommand, long>
{
    public async Task<long> Handle(RecordInterfaceAgreementCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // Any state's: a connector withheld from the agency's state now (D6) still holds its live connection to a complete
        // agreement, so changing the state back and forth is no way round D3. Only one gone from the release is not held to it.
        var connector = registry.Find(connection.ConnectorKey);
        var input = request.Agreement;
        connection.RecordAgreement(
            new InterfaceAgreement(input.OtherParty, input.OtherPartyOri, input.DestinationKind, input.KindConfirmedBy, input.SignedOn,
                input.ReviewDue, input.VendorCloud, input.SecurityAddendumSigned, input.NoOtherUseOfData),
            connector is { Descriptor.NeedsAgreement: true } ? connector.Descriptor.DestinationKind : null,
            InterfaceConnectionRules.AgencyToday(settings, clock), tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}

public sealed class StartTestingInterfaceConnectionHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<StartTestingInterfaceConnectionCommand, long>
{
    public async Task<long> Handle(StartTestingInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State);
        connection.StartTesting(
            await InterfaceConnectionRules.OutstandingStepsAsync(db, connector, connection, cancellationToken), tenant.GetUserId(),
            clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}

public sealed class ActivateInterfaceConnectionHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptions<InterfaceHostOptions> host,
    TimeProvider clock)
    : IRequestHandler<ActivateInterfaceConnectionCommand, long>
{
    public async Task<long> Handle(ActivateInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State).Descriptor;
        connection.Activate(new InterfaceActivation(
            connector.ReachesRealSystem,
            connector.DestinationKind,
            connector.NeedsAgreement,
            LiveTrafficAllowed: host.Value.LiveTraffic,
            SecondPersonRequired: InterfaceConnectionRules.SecondPersonRequired(settings),
            tenant.GetUserId(),
            InterfaceConnectionRules.AgencyToday(settings, clock),
            clock.GetUtcNow().UtcDateTime)
        {
            SendingNeeds = (await InterfaceSending.ReadAsync(
                db.InterfaceSigningSecrets, protector, host.Value, connector, connection.Id, agencyId, clock.GetUtcNow().UtcDateTime, cancellationToken)).Needs,
        });
        await db.SaveChangesAsync(cancellationToken);
        await InterfaceSendAgain.TryNowAsync(db, connection.Id, clock.GetUtcNow().UtcDateTime, cancellationToken);
        return connection.Version;
    }
}

public sealed class PauseInterfaceConnectionHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<PauseInterfaceConnectionCommand, long>
{
    public async Task<long> Handle(PauseInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        connection.Pause(tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}

public sealed class RetireInterfaceConnectionHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<RetireInterfaceConnectionCommand, long>
{
    public async Task<long> Handle(RetireInterfaceConnectionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        connection.Retire(tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        // Its secret signs nothing again, and is kept nowhere (PR 13; CJIS IA-5).
        if (await db.InterfaceSigningSecrets.FirstOrDefaultAsync(s => s.ConnectionId == connection.Id && s.AgencyId == agencyId, cancellationToken) is { } secret)
            db.InterfaceSigningSecrets.Remove(secret);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}

public sealed class SetAutomaticAcceptanceHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<SetAutomaticAcceptanceCommand, long>
{
    public async Task<long> Handle(SetAutomaticAcceptanceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAtVersionAsync(db, agencyId, request.ConnectionId, request.ExpectedVersion, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // Turning it off never waits for a connector: a person can always have the queue back.
        if (request.On && !InterfaceConnectionRules.MakesSuggestions(InterfaceConnectionRules.RequireConnector(registry, connection, settings.State)))
            throw new DomainException("interface.connection.nothing-to-accept", "What this connection brings in changes no record, so there is nothing to accept.");
        connection.AcceptAutomatically(
            request.On, InterfaceConnectionRules.SecondPersonRequired(settings), tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return connection.Version;
    }
}

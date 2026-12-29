using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Acceptance;

/// <summary>One option of a kind as the page shows it: what it is, its bounds, and the value in force.</summary>
public sealed record InterfaceAcceptanceOptionDto(string Key, string Name, string Unit, int Value, int Default, int Minimum, int Maximum);

/// <summary>
/// A change to a rule that waits for a second person (A13).
/// </summary>
/// <param name="Options">The options as proposed, every one of the kind's.</param>
/// <param name="ProposedByMe">True for the proposer, who can take it back and cannot confirm it.</param>
/// <param name="LapsesUtc">When it is read as absent (7 days after it was proposed).</param>
/// <param name="MatchingChanged">
/// True when another matching went live for the kind's messages since it was proposed: it can no longer be confirmed, only taken back
/// and made again.
/// </param>
public sealed record InterfaceAcceptanceProposalDto(
    InterfaceAcceptancePosition Position,
    IReadOnlyList<InterfaceAcceptanceOptionDto> Options,
    string ProposedBy,
    bool ProposedByMe,
    DateTime ProposedAtUtc,
    DateTime LapsesUtc,
    bool MatchingChanged);

/// <summary>
/// One kind of incoming data the connection's connector offers, with the connection's rule for it (A1, A2). A kind nobody set a rule for
/// is <see cref="InterfaceAcceptancePosition.Off"/> at revision 0.
/// </summary>
/// <param name="Revision">The rule's own revision, which a change names; 0 while there is no rule.</param>
/// <param name="ChangedBy">Who last set it; null where nobody of this release has (no rule, one carried over, or one the system turned off).</param>
/// <param name="CarriedOverFrom">What the upgrade carried it over from (<see cref="InterfaceAcceptanceCarriedOver"/>), until someone changes it or puts the note away.</param>
public sealed record InterfaceAcceptanceRuleDto(
    string Kind,
    string Name,
    string Sentence,
    InterfaceAcceptancePosition Position,
    IReadOnlyList<InterfaceAcceptanceOptionDto> Options,
    int Revision,
    string? ChangedBy,
    DateTime? ChangedAtUtc,
    string? CarriedOverFrom,
    InterfaceAcceptanceProposalDto? Proposal);

/// <summary>
/// What a connection accepts without a person, by kind of incoming data (roadmap 1G.0 PR 22, automatic acceptance).
/// </summary>
/// <param name="Kinds">The kinds the connector offers, in the order they are declared. Empty for a connection that brings in nothing to accept.</param>
/// <param name="SecondPersonRequired">The agency's setting (D35): a change that accepts more waits for a second person.</param>
/// <param name="Stopped">Automatic acceptance is stopped on this connection: nothing is accepted, whatever the rules say (A16).</param>
/// <param name="Retired">A retired connection takes no rule.</param>
/// <param name="Limits">The limits that stop the connection's acceptance (PR 23).</param>
/// <param name="Stop">What stopped it and what the stop left; null while it is not stopped (PR 23).</param>
/// <param name="Files">How large a file may be before a person confirms its count (PR 23, A28).</param>
/// <param name="Week">The last seven days in three numbers, of what the reader may see (PR 23).</param>
public sealed record InterfaceAcceptanceDto(
    Guid ConnectionId,
    IReadOnlyList<InterfaceAcceptanceRuleDto> Kinds,
    bool SecondPersonRequired,
    bool Stopped,
    DateTime? StoppedUtc,
    bool Retired,
    InterfaceAcceptanceLimitsDto Limits,
    InterfaceAcceptanceStopDto? Stop,
    InterfaceFileRuleDto Files,
    InterfaceAcceptanceWeekDto Week);

/// <summary>What a connection accepts without a person: its rule for each kind its connector offers, a proposal that waits, and a stop.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceAcceptanceQuery(Guid ConnectionId) : IRequest<InterfaceAcceptanceDto>;

/// <summary>
/// Sets a connection's rule for one kind of incoming data (A2): a person decides, or the engine accepts what is clean. With
/// <c>interface.activate</c>, as putting the connection live: both say what an outside system changes here. Where the agency requires a
/// second person, a change that accepts more is only proposed (the answer says which). <paramref name="ExpectedRevision"/> is the rule's
/// revision as its page read it, 0 for a kind with no rule yet. <paramref name="Options"/> left out keeps the options as they stand.
/// </summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record SetInterfaceAcceptanceCommand(
    Guid ConnectionId, [property: AuditKeep] string Kind, InterfaceAcceptancePosition Position, IReadOnlyDictionary<string, int>? Options, int ExpectedRevision)
    : IRequest<InterfaceAcceptanceChange>;

/// <summary>The second person's confirmation of what was proposed for a kind (A13): it takes effect now. Never the proposer's.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceAcceptanceCommand(Guid ConnectionId, [property: AuditKeep] string Kind, int ExpectedRevision) : IRequest;

/// <summary>Takes back what was proposed for a kind: the rule stands as it was.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record TakeBackInterfaceAcceptanceProposalCommand(Guid ConnectionId, [property: AuditKeep] string Kind, int ExpectedRevision) : IRequest;

/// <summary>
/// Puts away the page's note on what became stricter for the rules the upgrade carried over (A24): a person who may set the rules has read
/// it. The rules stand as they are.
/// </summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record PutAwayInterfaceAcceptanceNoteCommand(Guid ConnectionId) : IRequest;

public sealed class SetInterfaceAcceptanceValidator : AbstractValidator<SetInterfaceAcceptanceCommand>
{
    public SetInterfaceAcceptanceValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().WithMessage("Choose a kind of incoming data.").MaximumLength(InterfaceConnectionAcceptance.KindMaxLength);
        RuleFor(x => x.Position).IsInEnum().WithMessage("Choose that a person decides, or that clean ones are accepted.");
        RuleFor(x => x.ExpectedRevision).GreaterThanOrEqualTo(0);
    }
}

public sealed class ConfirmInterfaceAcceptanceValidator : AbstractValidator<ConfirmInterfaceAcceptanceCommand>
{
    public ConfirmInterfaceAcceptanceValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().MaximumLength(InterfaceConnectionAcceptance.KindMaxLength);
    }
}

public sealed class TakeBackInterfaceAcceptanceProposalValidator : AbstractValidator<TakeBackInterfaceAcceptanceProposalCommand>
{
    public TakeBackInterfaceAcceptanceProposalValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().MaximumLength(InterfaceConnectionAcceptance.KindMaxLength);
    }
}

public sealed class PutAwayInterfaceAcceptanceNoteValidator : AbstractValidator<PutAwayInterfaceAcceptanceNoteCommand>
{
    public PutAwayInterfaceAcceptanceNoteValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

/// <summary>What the handlers of a connection's rules share.</summary>
internal static class InterfaceAcceptanceRules
{
    public const string UnknownKindCode = "interface.acceptance.kind";
    public const string NothingToAcceptCode = "interface.connection.nothing-to-accept";
    public const string OptionsCode = "interface.acceptance.options";

    /// <summary>The kind with <paramref name="key"/>; one this release does not declare is refused, whatever is asked of it.</summary>
    public static InterfaceAcceptanceKind RequireKind(string key) =>
        InterfaceAcceptanceRegistry.Find(key?.Trim())
        ?? throw new DomainException(UnknownKindCode, "This is not a kind of incoming data this version of the software can accept.");

    /// <summary>
    /// Refused unless the connection's connector, in this release and offered to the agency's state, brings <paramref name="kind"/>. Asked
    /// for a rule that would accept: setting one to "a person decides" never waits for a connector.
    /// </summary>
    public static void EnsureOffered(IInterfaceConnectorRegistry registry, InterfaceConnection connection, AgencySettings settings, InterfaceAcceptanceKind kind)
    {
        var connector = InterfaceConnectionRules.RequireConnector(registry, connection, settings.State);
        if (InterfaceAcceptanceRegistry.OfferedBy(connector.Descriptor).All(k => k.Key != kind.Key))
            throw new DomainException(NothingToAcceptCode, "What this connection brings in changes no record this way, so there is nothing to accept.");
    }

    /// <summary>All the connection's rules, tracked: the connection's methods take them together, as they take its keys.</summary>
    public static Task<List<InterfaceConnectionAcceptance>> RulesAsync(IApplicationDbContext db, InterfaceConnection connection, CancellationToken cancellationToken) =>
        db.InterfaceConnectionAcceptances.Where(r => r.ConnectionId == connection.Id && r.AgencyId == connection.AgencyId).ToListAsync(cancellationToken);

    /// <summary>
    /// The matching that is live for the kind's messages on the connection, or null when none is: a proposal is confirmed only while it is
    /// the one it was made against (A13).
    /// </summary>
    public static async Task<Guid?> LiveMappingIdAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceAcceptanceKind kind, CancellationToken cancellationToken)
    {
        var messageType = InterfaceAcceptanceRegistry.MessageTypeOf(kind);
        return await db.InterfaceMappings.AsNoTracking()
            .Where(m => m.ConnectionId == connection.Id && m.AgencyId == connection.AgencyId && m.MessageTypeKey == messageType
                        && m.Status == InterfaceMappingStatus.Live)
            .Select(m => (Guid?)m.Id).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>The options <paramref name="kind"/> is on with, or null when it is not on: what is read before a change, for <see cref="AcceptsMoreThan"/>.</summary>
    public static string? InForce(IEnumerable<InterfaceConnectionAcceptance> rules, InterfaceAcceptanceKind kind) =>
        rules.SingleOrDefault(r => r.Kind == kind.Key) is { IsOn: true } rule ? rule.OptionsJson : null;

    /// <summary>
    /// Whether <paramref name="kind"/> accepts more now than it did <paramref name="before"/>. Then it answers nothing of what came earlier (A14), and a file
    /// still being worked through asks a person about the rest of it.
    /// </summary>
    public static bool AcceptsMoreThan(string? before, IEnumerable<InterfaceConnectionAcceptance> rules, InterfaceAcceptanceKind kind) =>
        InForce(rules, kind) is { } now && (before is null || kind.AcceptsMore(before, now));

    public static IReadOnlyList<InterfaceAcceptanceOptionDto> OptionsOf(InterfaceAcceptanceKind kind, string? json)
    {
        var values = kind.ReadOptions(json);
        return [.. kind.Options.Select(o => new InterfaceAcceptanceOptionDto(o.Key, o.Name, o.Unit, values[o.Key], o.Default, o.Minimum, o.Maximum))];
    }
}

public sealed class GetInterfaceAcceptanceHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IUserLookupService users, TimeProvider clock)
    : IRequestHandler<GetInterfaceAcceptanceQuery, InterfaceAcceptanceDto>
{
    public async Task<InterfaceAcceptanceDto> Handle(GetInterfaceAcceptanceQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await db.InterfaceConnections.AsNoTracking()
                             .FirstOrDefaultAsync(c => c.Id == request.ConnectionId && c.AgencyId == agencyId, cancellationToken)
                         ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var rules = await db.InterfaceConnectionAcceptances.AsNoTracking()
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == agencyId).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        // A connector this release or the agency's state does not have offers nothing, and its rules that are off are kept and not shown.
        // One that is not off, or has a proposal waiting, is shown all the same: a person can always have the queue back (setting a kind
        // to "a person decides" and taking a proposal back never wait for a connector).
        IReadOnlyList<InterfaceAcceptanceKind> offered = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State) is { } connector
            ? InterfaceAcceptanceRegistry.OfferedBy(connector.Descriptor)
            : [];
        offered =
        [
            .. offered,
            .. rules.Where(r => r.PositionNow != InterfaceAcceptancePosition.Off || r.ProposalAt(now) is not null)
                .Select(r => InterfaceAcceptanceRegistry.Find(r.Kind)).OfType<InterfaceAcceptanceKind>()
                .Where(k => offered.All(o => o.Key != k.Key)),
        ];
        var names = await users.GetDisplayNamesAsync(
            rules.SelectMany(r => new[] { r.ChangedByUserId, r.ProposedByUserId }).Append(connection.LimitsProposedByUserId)
                .Append(connection.FileRuleProposedByUserId).OfType<Guid>().Distinct(),
            cancellationToken);
        var me = tenant.GetUserId();

        List<InterfaceAcceptanceRuleDto> kinds = [];
        foreach (var kind in offered)
        {
            var rule = rules.SingleOrDefault(r => r.Kind == kind.Key);
            InterfaceAcceptanceProposalDto? waiting = null;
            if (rule?.ProposalAt(now) is { } proposal)
                waiting = new InterfaceAcceptanceProposalDto(
                    proposal.Position, InterfaceAcceptanceRules.OptionsOf(kind, proposal.OptionsJson),
                    names.GetValueOrDefault(proposal.ProposedByUserId) ?? "A former user", proposal.ProposedByUserId == me,
                    proposal.ProposedAtUtc, proposal.LapsesUtc,
                    MatchingChanged: rule.ProposedAtMappingId != await InterfaceAcceptanceRules.LiveMappingIdAsync(db, connection, kind, cancellationToken));
            kinds.Add(new InterfaceAcceptanceRuleDto(
                kind.Key, kind.Name, kind.Sentence, rule?.PositionNow ?? InterfaceAcceptancePosition.Off,
                InterfaceAcceptanceRules.OptionsOf(kind, rule?.OptionsJson), rule?.Revision ?? 0,
                rule?.ChangedByUserId is { } by ? names.GetValueOrDefault(by) ?? "A former user" : null, rule?.ChangedAtUtc,
                rule?.CarriedOverFrom, waiting));
        }
        return new InterfaceAcceptanceDto(
            connection.Id, kinds, InterfaceConnectionRules.SecondPersonRequired(settings), connection.AcceptanceIsStopped,
            connection.AcceptanceStoppedUtc, connection.Status == InterfaceConnectionStatus.Retired,
            InterfaceAcceptanceStopReading.LimitsOf(
                connection, connection.LimitsProposedByUserId is { } proposer ? names.GetValueOrDefault(proposer) : null, me, now),
            await InterfaceAcceptanceStopReading.StopOfAsync(db, connection, settings, now, cancellationToken),
            InterfaceAcceptanceStopReading.FilesOf(
                connection, connection.FileRuleProposedByUserId is { } filesBy ? names.GetValueOrDefault(filesBy) : null, me, now),
            await InterfaceAcceptanceStopReading.WeekOfAsync(db, connection, now, cancellationToken));
    }
}

public sealed class SetInterfaceAcceptanceHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<SetInterfaceAcceptanceCommand, InterfaceAcceptanceChange>
{
    public async Task<InterfaceAcceptanceChange> Handle(SetInterfaceAcceptanceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var kind = InterfaceAcceptanceRules.RequireKind(request.Kind);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // Setting it to "a person decides" never waits for a connector: a person can always have the queue back.
        if (request.Position != InterfaceAcceptancePosition.Off)
            InterfaceAcceptanceRules.EnsureOffered(registry, connection, settings, kind);

        var rules = await InterfaceAcceptanceRules.RulesAsync(db, connection, cancellationToken);
        var standing = rules.SingleOrDefault(r => r.Kind == kind.Key)?.OptionsJson;
        var options = kind.Canonical(request.Options, standing, out var problem)
                      ?? throw new DomainException(InterfaceAcceptanceRules.OptionsCode, problem ?? "An option of this kind is not valid.");
        var held = rules.Count;
        var before = InterfaceAcceptanceRules.InForce(rules, kind);
        var change = connection.SetAcceptance(
            rules,
            new InterfaceAcceptanceSetting(
                kind.Key, kind.Name, request.Position, options, kind.DefaultOptionsJson, kind.AcceptsMore(standing, options), kind.InWords(options),
                request.ExpectedRevision, InterfaceConnectionRules.SecondPersonRequired(settings),
                await InterfaceAcceptanceRules.LiveMappingIdAsync(db, connection, kind, cancellationToken)),
            tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        // A kind's first rule is new: the connection added it to the list.
        db.InterfaceConnectionAcceptances.AddRange(rules.Skip(held));
        // What already waits stays for a person (A14): setting a rule asks the engine for nothing, and the rest of a file is asked about again.
        if (InterfaceAcceptanceRules.AcceptsMoreThan(before, rules, kind))
            await AcceptanceBatches.AskAgainAsync(db, connection, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return change;
    }
}

public sealed class ConfirmInterfaceAcceptanceHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<ConfirmInterfaceAcceptanceCommand>
{
    public async Task Handle(ConfirmInterfaceAcceptanceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var kind = InterfaceAcceptanceRules.RequireKind(request.Kind);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var rules = await InterfaceAcceptanceRules.RulesAsync(db, connection, cancellationToken);
        // What is confirmed accepts: as when it is set, the connector must still bring this kind.
        if (connection.Status != InterfaceConnectionStatus.Retired)
            InterfaceAcceptanceRules.EnsureOffered(registry, connection, settings, kind);
        var before = InterfaceAcceptanceRules.InForce(rules, kind);
        connection.ConfirmAcceptance(
            rules, kind.Key, kind.Name, request.ExpectedRevision,
            await InterfaceAcceptanceRules.LiveMappingIdAsync(db, connection, kind, cancellationToken),
            // The options as the page showed them to the second person.
            kind.Canonical(null, rules.SingleOrDefault(r => r.Kind == kind.Key)?.ProposedOptionsJson, out _) ?? kind.DefaultOptionsJson,
            tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        if (InterfaceAcceptanceRules.AcceptsMoreThan(before, rules, kind))
            await AcceptanceBatches.AskAgainAsync(db, connection, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class TakeBackInterfaceAcceptanceProposalHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<TakeBackInterfaceAcceptanceProposalCommand>
{
    public async Task Handle(TakeBackInterfaceAcceptanceProposalCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var kind = InterfaceAcceptanceRules.RequireKind(request.Kind);
        var rules = await InterfaceAcceptanceRules.RulesAsync(db, connection, cancellationToken);
        connection.TakeBackAcceptanceProposal(rules, kind.Key, kind.Name, request.ExpectedRevision, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class PutAwayInterfaceAcceptanceNoteHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<PutAwayInterfaceAcceptanceNoteCommand>
{
    public async Task Handle(PutAwayInterfaceAcceptanceNoteCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var rules = await InterfaceAcceptanceRules.RulesAsync(db, connection, cancellationToken);
        connection.PutCarriedOverNoteAway(rules, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }
}

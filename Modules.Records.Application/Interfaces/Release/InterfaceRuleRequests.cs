using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

// The rules that say what a connection is sent (roadmap 1G.0 PR 12b, D26, D35). Reading them takes interface.read; a draft and
// giving it up interface.configure; putting one live and turning one off interface.activate, with the agency's second-person setting (D35). A
// rule names a trigger, a jail and fields of ours, never a record or a person, so reads are audited as reference reads and
// every change as administration.

/// <summary>What can start a message, to follow "When" (D26).</summary>
/// <param name="Note">What the agency's own settings make of it, where that is not plain from the name; otherwise null.</param>
public sealed record InterfaceTriggerDto(string Key, string Name, string? Note);

/// <summary>A field of a message we send, which a rule may hold back unless the message cannot go without it.</summary>
public sealed record InterfaceSentFieldDto(string Key, string Name, bool Required);

/// <summary>A message type a rule of the connection can send.</summary>
/// <param name="NeverSent">What is held back whatever a rule says: by the state's law, by a court's order or because the agency restricted the record.</param>
public sealed record InterfaceSentTypeDto(
    string Key, int Version, string Name, string Description, IReadOnlyList<InterfaceTriggerDto> Triggers, IReadOnlyList<InterfaceSentFieldDto> Fields,
    IReadOnlyList<InterfaceReasonDto> NeverSent);

/// <summary>One version of a rule: when, only if, send what, less what.</summary>
/// <param name="Number">Its number in the connection's series for its message.</param>
/// <param name="Trigger">Its trigger's key; <paramref name="TriggerName"/> says it in words, to follow "When".</param>
/// <param name="FacilityId">Only a person taken to this jail; null for any.</param>
/// <param name="HeldBackFields">The keys of the fields the agency holds back.</param>
/// <param name="EndedBy">Who replaced it, turned it off or discarded it.</param>
/// <param name="Revision">What a change of it must name.</param>
public sealed record InterfaceRuleDto(
    Guid Id, string MessageTypeKey, int MessageTypeVersion, string MessageTypeName, int Number, InterfaceRuleStatus Status,
    string Trigger, string TriggerName, Guid? FacilityId, string? FacilityName, IReadOnlyList<string> HeldBackFields,
    string LastEditedBy, DateTime LastEditedUtc, string? WentLiveBy, DateTime? WentLiveUtc, string? EndedBy, DateTime? EndedUtc, long Revision);

/// <summary>A connection's rules.</summary>
/// <param name="SecondPersonRequired">The agency has the last editor of a draft kept from putting it live (D35).</param>
/// <param name="MessageTypes">What a rule of it can send; empty for a connection that sends nothing about a record.</param>
/// <param name="Rules">Every version, newest first for each message.</param>
public sealed record InterfaceRulesDto(
    bool SecondPersonRequired, IReadOnlyList<InterfaceSentTypeDto> MessageTypes, IReadOnlyList<InterfaceRuleDto> Rules);

/// <summary>A connection's rules, every version of them, and what a new one can say.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceRulesQuery(Guid ConnectionId) : IRequest<InterfaceRulesDto>;

/// <summary>
/// Saves the draft of a connection's rule for one message: the first save makes it, with <paramref name="ExpectedRevision"/> left out, and each
/// later one replaces what it says, naming the revision the editor loaded. It sends nothing. Returns its revision.
/// </summary>
/// <param name="HeldBackFields">Fields of the message, by key, that this connection is not sent (D19): the agency may hold back more than the law, never less.</param>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record SaveInterfaceRuleDraftCommand(
    Guid ConnectionId, string MessageTypeKey, int MessageTypeVersion, string Trigger, Guid? FacilityId, IReadOnlyList<string> HeldBackFields,
    long? ExpectedRevision) : IRequest<long>;

/// <summary>
/// Puts a draft live (D35): from then on each record it is for is sent as it changes, while the connection is live, and the
/// version live before it ends. It sends nothing that happened before. Refused to the draft's last editor when the agency requires a second person.
/// </summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record PutInterfaceRuleLiveCommand(Guid ConnectionId, Guid RuleId, long ExpectedRevision) : IRequest<long>;

/// <summary>Turns the live rule off: the connection is sent nothing more by it, what waits included.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record TurnOffInterfaceRuleCommand(Guid ConnectionId, Guid RuleId, long ExpectedRevision) : IRequest<long>;

/// <summary>Gives a draft up; it is kept, discarded.</summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record DiscardInterfaceRuleDraftCommand(Guid ConnectionId, Guid RuleId, long ExpectedRevision) : IRequest<long>;

public sealed class SaveInterfaceRuleDraftValidator : AbstractValidator<SaveInterfaceRuleDraftCommand>
{
    /// <summary>More than any message has.</summary>
    private const int MaxFields = 100;

    public SaveInterfaceRuleDraftValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.MessageTypeKey).NotEmpty().WithMessage("Choose the message to send.").MaximumLength(InterfaceMessage.MessageTypeKeyMaxLength);
        RuleFor(x => x.MessageTypeVersion).GreaterThan(0);
        RuleFor(x => x.Trigger).NotEmpty().WithMessage("Choose when the message is sent.").MaximumLength(InterfaceRule.TriggerMaxLength);
        RuleFor(x => x.FacilityId).NotEqual(Guid.Empty);
        RuleFor(x => x.HeldBackFields).NotNull().Must(f => f is null || f.Count <= MaxFields).WithMessage($"Choose at most {MaxFields} fields.");
        RuleForEach(x => x.HeldBackFields).NotEmpty().MaximumLength(InterfaceMessageField.KeyMaxLength);
    }
}

public sealed class PutInterfaceRuleLiveValidator : AbstractValidator<PutInterfaceRuleLiveCommand>
{
    public PutInterfaceRuleLiveValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.RuleId).NotEmpty();
    }
}

public sealed class TurnOffInterfaceRuleValidator : AbstractValidator<TurnOffInterfaceRuleCommand>
{
    public TurnOffInterfaceRuleValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.RuleId).NotEmpty();
    }
}

public sealed class DiscardInterfaceRuleDraftValidator : AbstractValidator<DiscardInterfaceRuleDraftCommand>
{
    public DiscardInterfaceRuleDraftValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.RuleId).NotEmpty();
    }
}

/// <summary>What the rule handlers share.</summary>
internal static class InterfaceRules
{
    internal const string NotFound = "Rule not found.";

    /// <summary>The message types a rule can send through a connector: those it sends about a record that something can start.</summary>
    public static IReadOnlyList<InterfaceMessageType> SentTypes(IInterfaceConnector connector) =>
        connector is IInterfaceSender || connector.Descriptor.Direction is InterfaceDirection.Outbound or InterfaceDirection.Both
            ? connector.Descriptor.MessageTypes.Where(t => t.SentByRule).ToList()
            : [];

    /// <summary>An agency that does not review arrest reports approves none: its arrests need no approval from when they are opened.</summary>
    public static string? NoteOn(string trigger, AgencySettings settings) =>
        trigger == nameof(ArrestForBookingTrigger.Approved) && !ReviewsArrests(settings)
            ? "This agency does not review arrest reports, so the message goes when the arrest is opened."
            : null;

    public static bool ReviewsArrests(AgencySettings settings) =>
        ReportApprovalTypes.FromConfigValue(settings.Effective(ConfigurationKeys.ReportApprovalRequired)).Contains(ReportApprovalTypes.Arrest);

    /// <summary>The message type, which the connection's connector must be available and send.</summary>
    public static InterfaceMessageType RequireSentType(
        IInterfaceConnectorRegistry registry, InterfaceConnection connection, StateProfile state, string key, int version) =>
        SentTypes(InterfaceConnectionRules.RequireConnector(registry, connection, state)).FirstOrDefault(t => t.Key == key && t.Version == version)
        ?? throw new DomainException("interface.rule.message-type", "This connection does not send that message.");

    /// <summary>Refuses terms the message type, or the agency's list of jails, does not have.</summary>
    public static async Task CheckAsync(
        IApplicationDbContext db, Guid agencyId, InterfaceMessageType type, string trigger, Guid? facilityId, IEnumerable<string> heldBackFields,
        CancellationToken cancellationToken)
    {
        if (!type.Triggers.Any(t => t.Key == trigger))
            throw new DomainException("interface.rule.trigger", "Choose when the message is sent from the list.");
        foreach (var key in heldBackFields)
        {
            if (type.Field(key) is not { } field)
                throw new DomainException("interface.rule.fields", "The message has no such field to hold back.");
            if (field.Required)
                throw new DomainException("interface.rule.fields", $"The message cannot go without {field.Name}, so it cannot be held back. Leave the rule off instead.");
        }
        if (facilityId is { } id && !await db.PicklistItems.AnyAsync(
                p => p.Id == id && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.BookingFacility && p.IsActive, cancellationToken))
            throw new DomainException("interface.rule.facility", "That jail is not an active choice in this agency's list.");
    }

    /// <summary>The agency's rule on the connection at <paramref name="expectedRevision"/>, tracked, for a change of it: two at once conflict on the connection.</summary>
    public static async Task<(InterfaceConnection Connection, InterfaceRule Rule)> ForChangeAsync(
        IApplicationDbContext db, Guid agencyId, Guid connectionId, Guid ruleId, long expectedRevision, CancellationToken cancellationToken)
    {
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, connectionId, cancellationToken);
        var rule = await db.InterfaceRules.FirstOrDefaultAsync(r => r.Id == ruleId && r.ConnectionId == connectionId && r.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(NotFound);
        if (rule.Revision != expectedRevision)
            throw new RecordVersionConflictException("rule");
        return (connection, rule);
    }
}

public sealed class GetInterfaceRulesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, IInterfaceConnectorRegistry registry)
    : IRequestHandler<GetInterfaceRulesQuery, InterfaceRulesDto>
{
    public async Task<InterfaceRulesDto> Handle(GetInterfaceRulesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var rules = await db.InterfaceRules.AsNoTracking()
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == agencyId)
            .OrderBy(r => r.MessageTypeKey).ThenByDescending(r => r.Number).ToListAsync(cancellationToken);

        var people = await users.GetDisplayNamesAsync(
            rules.SelectMany(r => new[] { r.LastEditedByUserId, r.WentLiveByUserId, r.EndedByUserId }).OfType<Guid>().Distinct(), cancellationToken);
        var jailIds = rules.Select(r => r.FacilityId).OfType<Guid>().Distinct().ToList();
        // One taken off the list since is still what the rule says.
        var jails = await db.PicklistItems.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(p => jailIds.Contains(p.Id) && p.AgencyId == agencyId).ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        string? Person(Guid? id) => id is { } known ? people.GetValueOrDefault(known) ?? "A former user" : null;

        var connector = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, settings.State);
        return new InterfaceRulesDto(
            InterfaceConnectionRules.SecondPersonRequired(settings),
            connector is null ? [] : InterfaceRules.SentTypes(connector).Select(t => new InterfaceSentTypeDto(
                t.Key, t.Version, t.Name, t.Description,
                t.Triggers.Select(x => new InterfaceTriggerDto(x.Key, x.Name, InterfaceRules.NoteOn(x.Key, settings))).ToList(),
                t.Fields.Select(f => new InterfaceSentFieldDto(f.Key, f.Name, f.Required)).ToList(),
                InterfaceReleaseReading.Reasons(InterfaceOutbound.NeverSends(connector, t, settings.State)))).ToList(),
            rules.Select(r =>
            {
                var type = InterfaceMessageTypes.Find(r.MessageTypeKey, r.MessageTypeVersion);
                return new InterfaceRuleDto(
                    r.Id, r.MessageTypeKey, r.MessageTypeVersion, type?.Name ?? r.MessageTypeKey, r.Number, r.Status,
                    r.Trigger, type?.Triggers.FirstOrDefault(t => t.Key == r.Trigger)?.Name ?? r.Trigger,
                    r.FacilityId, r.FacilityId is { } jail ? jails.GetValueOrDefault(jail) ?? "A jail no longer on the list" : null,
                    r.HeldBackFields.Order(StringComparer.Ordinal).ToList(), Person(r.LastEditedByUserId)!, r.LastEditedUtc,
                    Person(r.WentLiveByUserId), r.WentLiveUtc, Person(r.EndedByUserId), r.EndedUtc, r.Revision);
            }).ToList());
    }
}

public sealed class SaveInterfaceRuleDraftHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<SaveInterfaceRuleDraftCommand, long>
{
    public async Task<long> Handle(SaveInterfaceRuleDraftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceMappingRules.ConnectionForChangeAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var type = InterfaceRules.RequireSentType(registry, connection, settings.State, request.MessageTypeKey, request.MessageTypeVersion);
        await InterfaceRules.CheckAsync(db, agencyId, type, request.Trigger, request.FacilityId, request.HeldBackFields, cancellationToken);

        var series = db.InterfaceRules.Where(r => r.ConnectionId == connection.Id && r.AgencyId == agencyId && r.MessageTypeKey == type.Key);
        var draft = await series.FirstOrDefaultAsync(r => r.Status == InterfaceRuleStatus.Draft, cancellationToken);
        var terms = new InterfaceRuleTerms(request.Trigger, request.FacilityId, request.HeldBackFields.ToList());
        var now = clock.GetUtcNow().UtcDateTime;
        if (draft is null)
        {
            // Put live or discarded since the editor loaded it.
            if (request.ExpectedRevision is not null)
                throw new RecordVersionConflictException("rule");
            var last = await series.MaxAsync(r => (int?)r.Number, cancellationToken) ?? 0;
            db.InterfaceRules.Add(draft = InterfaceRule.Draft(connection, type.Key, type.Version, last + 1, terms, tenant.GetUserId(), now));
        }
        else if (request.ExpectedRevision is null)
        {
            throw new DomainException("interface.rule.draft-open", "A draft of this rule is already open. Change that one, or discard it first.");
        }
        else if (draft.Revision != request.ExpectedRevision)
        {
            throw new RecordVersionConflictException("rule");
        }
        else
        {
            draft.Save(terms, tenant.GetUserId(), now);
        }
        await db.SaveChangesAsync(cancellationToken);
        return draft.Revision;
    }
}

public sealed class PutInterfaceRuleLiveHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<PutInterfaceRuleLiveCommand, long>
{
    public async Task<long> Handle(PutInterfaceRuleLiveCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (connection, rule) = await InterfaceRules.ForChangeAsync(db, agencyId, request.ConnectionId, request.RuleId, request.ExpectedRevision, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // What the draft said when it was saved must still hold: a jail may have left the list, and a release may have dropped the message.
        var type = InterfaceRules.RequireSentType(registry, connection, settings.State, rule.MessageTypeKey, rule.MessageTypeVersion);
        await InterfaceRules.CheckAsync(db, agencyId, type, rule.Trigger, rule.FacilityId, rule.HeldBackFields, cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        rule.PutLive(InterfaceConnectionRules.SecondPersonRequired(settings), tenant.GetUserId(), now);
        foreach (var before in await db.InterfaceRules
                     .Where(r => r.ConnectionId == connection.Id && r.AgencyId == agencyId && r.MessageTypeKey == rule.MessageTypeKey
                                 && r.Status == InterfaceRuleStatus.Live && r.Id != rule.Id).ToListAsync(cancellationToken))
            before.Supersede(tenant.GetUserId(), now);
        await db.SaveChangesAsync(cancellationToken);
        return rule.Revision;
    }
}

public sealed class TurnOffInterfaceRuleHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<TurnOffInterfaceRuleCommand, long>
{
    public async Task<long> Handle(TurnOffInterfaceRuleCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (_, rule) = await InterfaceRules.ForChangeAsync(db, agencyId, request.ConnectionId, request.RuleId, request.ExpectedRevision, cancellationToken);
        rule.TurnOff(tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return rule.Revision;
    }
}

public sealed class DiscardInterfaceRuleDraftHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<DiscardInterfaceRuleDraftCommand, long>
{
    public async Task<long> Handle(DiscardInterfaceRuleDraftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (_, rule) = await InterfaceRules.ForChangeAsync(db, agencyId, request.ConnectionId, request.RuleId, request.ExpectedRevision, cancellationToken);
        rule.Discard(tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return rule.Revision;
    }
}

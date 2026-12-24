using System.Text.Json.Serialization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>What a live rule makes of an arrest, for the arrest's own page (roadmap 1G.0 PR 14).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArrestSendingAnswer>))]
public enum ArrestSendingAnswer
{
    /// <summary>It goes, and goes again when it changes.</summary>
    Goes = 0,

    /// <summary>It goes once it has what it still lacks (<see cref="ArrestSendingNeed"/>).</summary>
    Waits,

    /// <summary>It does not go as it is, for the reasons given.</summary>
    HeldBack,
}

/// <summary>What an arrest lacks before a rule sends it, in the order an officer comes to them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArrestSendingNeed>))]
public enum ArrestSendingNeed
{
    /// <summary>The arrested person.</summary>
    Person = 0,

    /// <summary>A charge.</summary>
    Charge,

    /// <summary>Where the person was taken: the rule sends only an arrest whose answer is the jail.</summary>
    Custody,

    /// <summary>Which jail: the rule is for one of them.</summary>
    Jail,

    /// <summary>The approval of its report.</summary>
    Approval,

    /// <summary>To be opened, in an agency that approves no arrest reports.</summary>
    Opening,
}

/// <summary>One system that a live rule sends arrests such as this one to.</summary>
/// <param name="Party">Whose system: the other party of the connection's agreement, else the connection's name.</param>
/// <param name="Jail">The jail the rule is for, by the agency's list; null for any.</param>
/// <param name="Needs">What it lacks, when it <see cref="ArrestSendingAnswer.Waits"/>.</param>
/// <param name="Reasons">Why it is <see cref="ArrestSendingAnswer.HeldBack"/>, as far as the reader may be told.</param>
/// <param name="Stopped">Nothing goes to that system now, this arrest or any other: the connection is paused or lacks something, the system does not answer, or everything waits for the check after a restore.</param>
public sealed record ArrestDestinationDto(
    Guid ConnectionId, string Party, string? Jail, ArrestSendingAnswer Answer, IReadOnlyList<ArrestSendingNeed> Needs, IReadOnlyList<InterfaceReasonDto> Reasons, bool Stopped);

/// <summary>Where the agency's live rules send an arrest, and what stands in the way.</summary>
/// <param name="Destinations">Empty where no rule is for it: no connection sends arrests, or the person was not taken to a jail. Empty also for an arrest that carries a court's mark, where the reader is not told of that order.</param>
/// <param name="CourtOrdersLeftOut">
/// The reader does not both carry court orders out and read the register, so an order can hold an arrest back without this saying so. True for such a
/// reader on every arrest, whether or not there is an order, so that it tells them nothing.
/// </param>
public sealed record ArrestSendingDto(IReadOnlyList<ArrestDestinationDto> Destinations, bool CourtOrdersLeftOut);

/// <summary>
/// What the agency's live rules do with an arrest as it stands (roadmap 1G.0 PR 14, D26): "goes to County Jail", "goes once it is approved" or "is held
/// back", for its page and for the review of its report. Null when the arrest is not found.
/// </summary>
/// <remarks>
/// It states the rule and never what became of this arrest: that it was sent, waits, failed or was looked at and held back is the ledger's, for whom that
/// is shown to. Somebody who may not be told of a court order would learn of one from any of them (D23). For the same reason it is answered on the facts
/// as they may be told to the reader, as the dry run is (<see cref="GetWouldBeSentQuery"/>).
/// </remarks>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestSendingQuery(Guid ArrestId) : IRequest<ArrestSendingDto?>;

public sealed class GetArrestSendingHandler(
    IApplicationDbContext db, IInterfaceConnectorRegistry registry, IAgencyModules modules, IAgencyDirectory agencies, IFieldProtector protector,
    IOptionsMonitor<InterfaceHostOptions> host, InterfaceDeliveryWatch watch, TimeProvider clock)
    : IRequestHandler<GetArrestSendingQuery, ArrestSendingDto?>
{
    public async Task<ArrestSendingDto?> Handle(GetArrestSendingQuery request, CancellationToken cancellationToken)
    {
        // As the arrest's own read finds it: visible to the caller (the agency, tenant and record-restriction filters apply).
        var access = db.Access;
        var arrest = await db.Arrests.AsNoTracking().WhereVisibleTo(access)
            .Where(a => a.Id == request.ArrestId).Select(a => new { a.Id, a.AgencyId, a.Status, a.ReviewStatus }).FirstOrDefaultAsync(cancellationToken);
        if (arrest is null)
            return null;

        var destinations = arrest.Status is RecordStatus.Draft or RecordStatus.Open or RecordStatus.Closed
            ? await DestinationsAsync(arrest.Id, arrest.AgencyId, arrest.Status, arrest.ReviewStatus, access, cancellationToken)
            // An archived arrest changes no more, so no rule has anything to send of it.
            : [];
        return new ArrestSendingDto(destinations, InterfaceReleaseReading.LeavesOutCourtOrders(access));
    }

    private async Task<IReadOnlyList<ArrestDestinationDto>> DestinationsAsync(
        Guid arrestId, Guid agencyId, RecordStatus status, string reviewStatus, RecordAccess access, CancellationToken cancellationToken)
    {
        // What the delivery worker asks before it sends anything for an agency.
        if (!modules.IsEnabled(agencyId, ModuleCatalog.Interfaces) || await agencies.FindAsync(agencyId, cancellationToken) is not { IsActive: true })
            return [];
        var live = await db.InterfaceRules.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.Status == InterfaceRuleStatus.Live && r.MessageTypeKey == ArrestForBookingMessage.Key)
            .Join(db.InterfaceConnections.AsNoTracking().Where(c => c.AgencyId == agencyId
                      && (c.Status == InterfaceConnectionStatus.Live || c.Status == InterfaceConnectionStatus.Paused)),
                r => r.ConnectionId, c => c.Id, (r, c) => new { Rule = r, Connection = c })
            .ToListAsync(cancellationToken);
        if (live.Count == 0)
            return [];

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var rules = live
            .Select(l => (l.Rule, l.Connection, Connector: InterfaceConnectionRules.Available(registry, l.Connection.ConnectorKey, settings.State)))
            .Where(l => l.Connector?.Descriptor.MessageTypes.Contains(ArrestForBookingMessage.Type) == true)
            .OrderBy(l => l.Connection.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Connection.Id)
            .ToList();
        if (await InterfaceOutbound.DecideOnAsync(db, agencyId, settings, rules.Select(l => (l.Connector!, l.Rule)).ToList(), arrestId,
                facts => InterfaceReleaseReading.AsToldTo(access, facts), cancellationToken) is not { } decided
            // Nothing is said of an arrest that a court has marked, to whoever is not told of that order: neither why it is held back, nor that it goes.
            || !InterfaceReleaseReading.MayBeToldOf(access, decided.Arrest.Facts))
            return [];

        var approval = NeededApproval(status, reviewStatus, settings);
        var found = rules.Zip(decided.Releases, (l, release) => (l.Rule, l.Connection, l.Connector, Answer: AnswerOf(decided.Arrest, ArrestForBookingConditions.Of(l.Rule), release, approval)))
            .Where(l => l.Answer is not null).ToList();
        if (found.Count == 0)
            return [];

        var jailIds = found.Select(l => l.Rule.FacilityId).OfType<Guid>().Distinct().ToList();
        // One taken off the list since is still what the rule says.
        var jails = await db.PicklistItems.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking()
            .Where(p => jailIds.Contains(p.Id) && p.AgencyId == agencyId).ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        var stopped = await StoppedAsync(agencyId, settings, found.Select(l => l.Connection).ToList(), cancellationToken);
        return found.Select(l => new ArrestDestinationDto(
            l.Connection.Id, InterfaceLedger.DestinationOf(l.Connection, l.Connector!.Descriptor).Party,
            l.Rule.FacilityId is { } jail ? jails.GetValueOrDefault(jail) : null,
            l.Answer!.Value.Answer, l.Answer.Value.Needs, InterfaceReleaseReading.Reasons(l.Answer.Value.Reasons), stopped.Contains(l.Connection.Id))).ToList();
    }

    /// <summary>What the rule makes of the arrest; null when it is not for it and will not be by anything the arrest still lacks.</summary>
    private static (ArrestSendingAnswer Answer, IReadOnlyList<ArrestSendingNeed> Needs, IReadOnlyList<InterfaceWithheldReason> Reasons)? AnswerOf(
        ArrestForBookingState arrest, ArrestForBookingConditions conditions, InterfaceRelease release, ArrestSendingNeed? approval)
    {
        // Taken elsewhere, or to another jail than the rule's.
        if (arrest.CustodyAnswer is not (null or ArrestCustodyAnswers.Jail)
            || (arrest.FacilityId is { } taken && conditions.FacilityId is { } only && taken != only))
            return null;

        var needs = new List<ArrestSendingNeed>();
        if (!arrest.HasPerson)
            needs.Add(ArrestSendingNeed.Person);
        if (arrest.Charges == 0)
            needs.Add(ArrestSendingNeed.Charge);
        if (arrest.CustodyAnswer is null)
            needs.Add(ArrestSendingNeed.Custody);
        else if (conditions.FacilityId is not null && arrest.FacilityId is null)
            needs.Add(ArrestSendingNeed.Jail);
        if (release.Withheld.Contains(InterfaceWithheldReason.NotApproved) || (conditions.Trigger == ArrestForBookingTrigger.Approved && !arrest.Facts.Approved))
        {
            if (approval is not { } needed)
                return null;
            needs.Add(needed);
        }

        // What it lacks is a need and no reason: its approval, and the date of birth of a person who is not there yet.
        var reasons = release.Withheld
            .Where(r => r != InterfaceWithheldReason.NotApproved && (r != InterfaceWithheldReason.AgeNotKnown || arrest.HasPerson)).ToList();
        return reasons.Count > 0 ? (ArrestSendingAnswer.HeldBack, [], reasons)
            : needs.Count > 0 ? (ArrestSendingAnswer.Waits, needs, [])
            : (ArrestSendingAnswer.Goes, [], []);
    }

    /// <summary>
    /// How an arrest that is not approved comes to be: by its approval, or by being opened in an agency that does not review arrest reports. Null for
    /// one that was closed without either: its report cannot be submitted any more.
    /// </summary>
    private static ArrestSendingNeed? NeededApproval(RecordStatus status, string reviewStatus, AgencySettings settings) => status switch
    {
        RecordStatus.Draft when !InterfaceRules.ReviewsArrests(settings) && reviewStatus != ReviewStatuses.Pending => ArrestSendingNeed.Opening,
        RecordStatus.Draft or RecordStatus.Open => ArrestSendingNeed.Approval,
        _ => null,
    };

    /// <summary>
    /// The connections nothing goes on now, whatever waits: paused, without something it takes to send, or not answered by its other system; and all of them
    /// while the check after a restore has not ended well. Nothing of it depends on the arrest, so it says nothing of it.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> StoppedAsync(
        Guid agencyId, AgencySettings settings, IReadOnlyList<InterfaceConnection> connections, CancellationToken cancellationToken)
    {
        var ids = connections.Select(c => c.Id).ToList();
        if (watch.IsAllHeldUp)
            return ids.ToHashSet();
        var now = clock.GetUtcNow().UtcDateTime;
        var lacking = await InterfaceSendReading.StoppedAsync(db, registry, protector, host.CurrentValue, settings.State, agencyId,
            connections.Select(c => new InterfaceMessageReading.Connection(c.Id, c.Name, c.Status, c.ConnectorKey)), now, cancellationToken);
        var silent = await db.InterfaceConnectionHealth.AsNoTracking().Where(h => h.AgencyId == agencyId && ids.Contains(h.ConnectionId))
            .NotAnswering(db, now.AddDays(-InterfaceSettings.From(settings).AlertDays)).Select(h => h.ConnectionId).ToListAsync(cancellationToken);
        return connections.Where(c => c.Status == InterfaceConnectionStatus.Paused).Select(c => c.Id).Concat(lacking.Keys).Concat(silent).ToHashSet();
    }
}

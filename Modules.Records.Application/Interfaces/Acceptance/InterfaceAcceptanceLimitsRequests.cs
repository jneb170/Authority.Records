using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Acceptance;

/// <summary>Limits that wait for a second person (A13, A16).</summary>
/// <param name="ProposedByMe">True for the proposer, who can take them back and cannot confirm them.</param>
public sealed record InterfaceAcceptanceLimitsProposalDto(
    int HourlyLimit, int OverruledLimit, string ProposedBy, bool ProposedByMe, DateTime ProposedAtUtc, DateTime LapsesUtc);

/// <summary>
/// The limits that stop a connection's acceptance (roadmap 1G.0 PR 23, A16), with their bounds. Two are the connection's own; the count
/// they are taken over and the errors in a row are fixed.
/// </summary>
/// <param name="HourlyLimit">More automatic acceptances of live data than this within an hour stop acceptance.</param>
/// <param name="OverruledLimit">This many of the latest <paramref name="OverruledOfLatest"/> undone or overruled by a person stop it.</param>
/// <param name="ErrorsInARow">This many tries that fail on our side, one after another, stop it. Fixed.</param>
/// <param name="Revision">Which version of the two limits this is; a change names the one its maker read.</param>
public sealed record InterfaceAcceptanceLimitsDto(
    int HourlyLimit, int HourlyMinimum, int HourlyMaximum, int HourlyDefault,
    int OverruledLimit, int OverruledMinimum, int OverruledMaximum, int OverruledDefault,
    int OverruledOfLatest, int ErrorsInARow, int Revision, InterfaceAcceptanceLimitsProposalDto? Proposal);

/// <summary>A change of what a connection takes in files without asking, which waits for a second person.</summary>
public sealed record InterfaceFileRuleProposalDto(
    bool AnySize, int LargestUnasked, string ProposedBy, bool ProposedByMe, DateTime ProposedAtUtc, DateTime LapsesUtc);

/// <summary>How large a file, or another batch, may be before a person confirms its count (A28).</summary>
/// <param name="AnySize">Files of any size are accepted with nobody asked.</param>
/// <param name="LargestUnasked">The most records a batch may hold and be accepted with nobody asked. While files of any size are, it still holds for the others.</param>
public sealed record InterfaceFileRuleDto(
    bool AnySize, int LargestUnasked, int Minimum, int Maximum, int Default, int Revision, InterfaceFileRuleProposalDto? Proposal);

/// <summary>
/// The last seven days of a connection's automatic acceptance, of the suggestions the reader may see. One left with nothing said is in no number.
/// </summary>
/// <param name="Accepted">Accepted by the engine, those undone since among them.</param>
/// <param name="LeftToPerson">Left to a person with a reason, by a kind that was on.</param>
/// <param name="Undone">Of those accepted, undone by a person since.</param>
public sealed record InterfaceAcceptanceWeekDto(DateTime FromUtc, int Accepted, int LeftToPerson, int Undone);

/// <summary>One of the latest automatic acceptances before a stop, for who starts it again (A17).</summary>
/// <param name="Undone">A person undid it since.</param>
public sealed record InterfaceLatestAcceptanceDto(Guid SuggestionId, InterfaceSuggestionKind Kind, DateTime AcceptedUtc, bool Undone);

/// <summary>A reason a person gives for starting acceptance again (A17), with the words the history says it in.</summary>
public sealed record InterfaceAcceptanceResumeReasonDto(string Key, string Words);

/// <summary>
/// A connection's acceptance is stopped (A16): what stopped it, since when, and what the stop left.
/// </summary>
/// <param name="Reason">
/// One of <see cref="InterfaceAcceptanceStopReasons"/>, or another word a later release stored: the stop holds whatever it says.
/// </param>
/// <param name="AgreementDue">The agreement's review date is past: acceptance cannot be started again until it is recorded.</param>
/// <param name="LeftWaiting">
/// How many changes the engine found clean since the stop and left for a person, that still wait. A count and no record; a change left
/// with nothing said is in it never.
/// </param>
/// <param name="MatchingChangedSince">
/// A new version of the matching of incoming data was put live since the stop. Nothing asked then whether acceptance goes on under it, so
/// whoever starts it again is told.
/// </param>
/// <param name="ResumeReasons">The reasons a person may give for starting again.</param>
/// <param name="Latest">The latest the engine accepted, of those the reader may see: what to look at before starting again (A17).</param>
public sealed record InterfaceAcceptanceStopDto(
    DateTime? StoppedUtc, string? Reason, bool AgreementDue, DateOnly? AgreementReviewDue, int LeftWaiting, bool MatchingChangedSince,
    IReadOnlyList<InterfaceAcceptanceResumeReasonDto> ResumeReasons, IReadOnlyList<InterfaceLatestAcceptanceDto> Latest);

/// <summary>
/// Sets the two limits that stop a connection's acceptance (A16). A higher limit accepts more: where the agency requires a second person
/// (<c>InterfaceSecondPersonActivates</c>) it is only proposed, and the answer says so. A lower one holds at once.
/// </summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record SetInterfaceAcceptanceLimitsCommand(Guid ConnectionId, int HourlyLimit, int OverruledLimit, int ExpectedRevision)
    : IRequest<InterfaceAcceptanceChange>;

/// <summary>The second person's confirmation of the limits that were proposed: they hold from now. Never the proposer's.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceAcceptanceLimitsCommand(Guid ConnectionId, int ExpectedRevision) : IRequest;

/// <summary>Takes back the limits that were proposed: they stand as they were.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record TakeBackInterfaceAcceptanceLimitsProposalCommand(Guid ConnectionId, int ExpectedRevision) : IRequest;

/// <summary>
/// Starts a connection's acceptance again after a stop (A17): the stop is cleared and the limits count from now. What waited meanwhile
/// becomes a batch, whose count a person confirms or leaves (A28). Refused while the agreement's review date is past. It needs no second person, whatever the agency's setting: it
/// restores what was agreed before.
/// </summary>
/// <param name="Reason">One of <see cref="InterfaceAcceptanceResumeReasons"/>.</param>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ResumeInterfaceAcceptanceCommand(Guid ConnectionId, [property: AuditKeep] string Reason) : IRequest<InterfaceAcceptanceResumedDto>;

/// <summary>Automatic acceptance started again.</summary>
/// <param name="AcceptanceBatchId">
/// The batch of what the stop left (A17, A28): its count is shown, and a person confirms it before the engine takes it. Null when it left nothing.
/// </param>
public sealed record InterfaceAcceptanceResumedDto(Guid? AcceptanceBatchId);

public sealed class SetInterfaceAcceptanceLimitsValidator : AbstractValidator<SetInterfaceAcceptanceLimitsCommand>
{
    public SetInterfaceAcceptanceLimitsValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.HourlyLimit).InclusiveBetween(InterfaceConnection.HourlyLimitMin, InterfaceConnection.HourlyLimitMax)
            .WithMessage($"Enter a number from {InterfaceConnection.HourlyLimitMin} to {InterfaceConnection.HourlyLimitMax:N0}.");
        RuleFor(x => x.OverruledLimit).InclusiveBetween(InterfaceConnection.OverruledLimitMin, InterfaceConnection.OverruledLimitMax)
            .WithMessage($"Enter a number from {InterfaceConnection.OverruledLimitMin} to {InterfaceConnection.OverruledLimitMax}.");
        RuleFor(x => x.ExpectedRevision).GreaterThanOrEqualTo(0);
    }
}

public sealed class ConfirmInterfaceAcceptanceLimitsValidator : AbstractValidator<ConfirmInterfaceAcceptanceLimitsCommand>
{
    public ConfirmInterfaceAcceptanceLimitsValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class TakeBackInterfaceAcceptanceLimitsProposalValidator : AbstractValidator<TakeBackInterfaceAcceptanceLimitsProposalCommand>
{
    public TakeBackInterfaceAcceptanceLimitsProposalValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class ResumeInterfaceAcceptanceValidator : AbstractValidator<ResumeInterfaceAcceptanceCommand>
{
    public ResumeInterfaceAcceptanceValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Reason).Must(r => r is not null && InterfaceAcceptanceResumeReasons.InWords.ContainsKey(r))
            .WithMessage("Choose why acceptance is started again.");
    }
}

/// <summary>What the page reads of a connection's limits and its stop.</summary>
internal static class InterfaceAcceptanceStopReading
{
    public static InterfaceAcceptanceLimitsDto LimitsOf(InterfaceConnection connection, string? proposedBy, Guid me, DateTime nowUtc) =>
        new(connection.AcceptanceHourlyLimit, InterfaceConnection.HourlyLimitMin, InterfaceConnection.HourlyLimitMax, InterfaceConnection.HourlyLimitDefault,
            connection.AcceptanceOverruledLimit, InterfaceConnection.OverruledLimitMin, InterfaceConnection.OverruledLimitMax,
            InterfaceConnection.OverruledLimitDefault, InterfaceConnection.OverruledOfLatest, InterfaceConnection.ErrorsInARowLimit,
            connection.AcceptanceLimitsRevision,
            connection.LimitsProposalAt(nowUtc) is { } proposal
                ? new(proposal.HourlyLimit, proposal.OverruledLimit, proposedBy ?? "A former user", proposal.ProposedByUserId == me,
                    proposal.ProposedAtUtc, proposal.LapsesUtc)
                : null);

    /// <summary>The stop as it stands, or null while acceptance is not stopped.</summary>
    public static async Task<InterfaceAcceptanceStopDto?> StopOfAsync(
        IApplicationDbContext db, InterfaceConnection connection, AgencySettings settings, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!connection.AcceptanceIsStopped)
            return null;
        // What the engine found clean since the stop and left, and that waits as it was decided: only of a kind that is on, since what one on trial
        // decides waits with or without the stop.
        var since = connection.AcceptanceStoppedUtc ?? DateTime.MinValue;
        var rules = await InterfaceAcceptanceRules.RulesAsync(db, connection, cancellationToken);
        var left = await AcceptanceBatches.LeftByTheStop(db, connection, [.. rules.Where(r => r.IsOn).Select(r => r.Kind)]).AsNoTracking().CountAsync(cancellationToken);
        var read = InterfaceAcceptanceRegistry.All.Select(k => k.MessageTypeKey).Distinct().ToList();
        var matchingChanged = await db.InterfaceMappings.AsNoTracking()
            .AnyAsync(m => m.ConnectionId == connection.Id && m.AgencyId == connection.AgencyId && m.Status == InterfaceMappingStatus.Live
                           && m.WentLiveUtc > since && read.Contains(m.MessageTypeKey), cancellationToken);
        return new InterfaceAcceptanceStopDto(
            connection.AcceptanceStoppedUtc, connection.AcceptanceStopReason, connection.AgreementIsDue(AgencyToday(settings, nowUtc)),
            connection.AgreementReviewDue, left, matchingChanged,
            [.. InterfaceAcceptanceResumeReasons.InWords.Select(r => new InterfaceAcceptanceResumeReasonDto(r.Key, r.Value))],
            await AcceptedByTheEngine(db, connection).OrderByDescending(s => s.AnsweredUtc).ThenBy(s => s.Id).Take(LatestShown)
                .Select(s => new InterfaceLatestAcceptanceDto(s.Id, s.Kind, s.AnsweredUtc!.Value, s.Status == InterfaceSuggestionStatus.Undone))
                .ToListAsync(cancellationToken));
    }

    /// <summary>How many of the latest acceptances the page of a stop shows.</summary>
    private const int LatestShown = 5;

    /// <summary>What the engine accepted on the connection, undone since or not, of the suggestions the reader may see.</summary>
    private static IQueryable<InterfaceSuggestion> AcceptedByTheEngine(IApplicationDbContext db, InterfaceConnection connection) =>
        db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db)
            .Where(s => s.ConnectionId == connection.Id && s.AnsweredUtc != null && s.AnsweredByUserId == null
                        && (s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Undone));

    public static InterfaceFileRuleDto FilesOf(InterfaceConnection connection, string? proposedBy, Guid me, DateTime nowUtc) =>
        new(connection.AcceptsFilesOfAnySize, connection.LargestFileUnasked, InterfaceConnection.LargestFileUnaskedMin, InterfaceConnection.LargestFileUnaskedMax,
            InterfaceConnection.LargestFileUnaskedDefault, connection.FileRuleRevision,
            connection.FileRuleProposalAt(nowUtc) is { } proposal
                ? new(proposal.AnySize, proposal.LargestUnasked, proposedBy ?? "A former user", proposal.ProposedByUserId == me, proposal.ProposedAtUtc, proposal.LapsesUtc)
                : null);

    /// <summary>The week in three numbers. By the suggestions the reader may see, so no number tells of a call or a report they may not.</summary>
    public static async Task<InterfaceAcceptanceWeekDto> WeekOfAsync(
        IApplicationDbContext db, InterfaceConnection connection, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var from = nowUtc.AddDays(-7);
        var accepted = await AcceptedByTheEngine(db, connection).Where(s => s.AnsweredUtc >= from).GroupBy(s => s.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var left = await db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db)
            // One the engine accepted after all, once what stood in its way was gone, is among the accepted and not here.
            .CountAsync(s => s.ConnectionId == connection.Id
                             && !(s.AnsweredUtc != null && s.AnsweredByUserId == null
                                  && (s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Undone))
                             && db.InterfaceAcceptanceDecisions.Any(d => d.SuggestionId == s.Id && d.AgencyId == s.AgencyId && d.DecidedUtc >= from
                                                                          && d.Outcome == InterfaceAcceptanceOutcomes.Left && d.Position == nameof(InterfaceAcceptancePosition.On)
                                                                          && d.SuggestionRevision == s.Revision), cancellationToken);
        return new(from, accepted.Sum(a => a.Count), left, accepted.Where(a => a.Key == InterfaceSuggestionStatus.Undone).Sum(a => a.Count));
    }

    /// <summary>The agency's day at <paramref name="nowUtc"/>: an agreement's review date is a day of its calendar.</summary>
    public static DateOnly AgencyToday(AgencySettings settings, DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId))));
}

public sealed class SetInterfaceAcceptanceLimitsHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<SetInterfaceAcceptanceLimitsCommand, InterfaceAcceptanceChange>
{
    public async Task<InterfaceAcceptanceChange> Handle(SetInterfaceAcceptanceLimitsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // The agency's setting and nothing else says whether a higher limit waits for a second person (the owner, 28 December 2026).
        var change = connection.SetAcceptanceLimits(
            request.HourlyLimit, request.OverruledLimit, request.ExpectedRevision, InterfaceConnectionRules.SecondPersonRequired(settings),
            tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return change;
    }
}

public sealed class ConfirmInterfaceAcceptanceLimitsHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<ConfirmInterfaceAcceptanceLimitsCommand>
{
    public async Task Handle(ConfirmInterfaceAcceptanceLimitsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        connection.ConfirmAcceptanceLimits(request.ExpectedRevision, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class TakeBackInterfaceAcceptanceLimitsProposalHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<TakeBackInterfaceAcceptanceLimitsProposalCommand>
{
    public async Task Handle(TakeBackInterfaceAcceptanceLimitsProposalCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        connection.TakeBackAcceptanceLimitsProposal(request.ExpectedRevision, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ResumeInterfaceAcceptanceHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<ResumeInterfaceAcceptanceCommand, InterfaceAcceptanceResumedDto>
{
    public async Task<InterfaceAcceptanceResumedDto> Handle(ResumeInterfaceAcceptanceCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var rules = await InterfaceAcceptanceRules.RulesAsync(db, connection, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        // What the stop left waits together for a person to confirm its count (A17, A28), or to answer each: starting again accepts none of it. Read before the
        // stop is taken away, since it is what was left since then. A file that is still being worked through asks about all that is left of it itself.
        var unfinished = await AcceptanceBatches.AskAgainAsync(db, connection, cancellationToken);
        var left = (await AcceptanceBatches.LeftByTheStop(db, connection, [.. rules.Where(r => r.IsOn).Select(r => r.Kind)]).ToListAsync(cancellationToken))
            .Where(s => s.AcceptanceBatchId is not { } batchId || !unfinished.Contains(batchId)).ToList();
        connection.ResumeAcceptance(rules, request.Reason, InterfaceAcceptanceStopReading.AgencyToday(settings, now), tenant.GetUserId(), now);
        var batch = await AcceptanceBatches.MakeAsync(
            db, connection, InterfaceAcceptanceBatchOrigins.StartedAgain, left.Count, tenant.GetUserId(), now, cancellationToken);
        if (batch is not null)
            left.ForEach(s => s.JoinBatch(batch));
        await db.SaveChangesAsync(cancellationToken);
        return new(batch?.Id);
    }
}

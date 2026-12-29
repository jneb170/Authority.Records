using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Acceptance;

// Files, and whatever else comes to a connection together, accepted together by a count (roadmap 1G.0 PR 23, automatic acceptance, A28;
// Documents/specs/1G.0-automatic-acceptance.md, "As built: PR 23, second part").

/// <summary>Where a batch stands.</summary>
public enum InterfaceAcceptanceBatchState
{
    /// <summary>Its messages are being processed, or the engine is still deciding: the count is not known yet.</summary>
    Counting = 0,

    /// <summary>The count is known and waits for a person to confirm it.</summary>
    WaitsForConfirmation,

    /// <summary>Nothing of it is accepted automatically: what needs an answer waits in the review queue.</summary>
    NothingToAccept,

    /// <summary>It was let through, and the engine is at work on it.</summary>
    Accepting,

    /// <summary>The engine has answered all of it that it will.</summary>
    Done,
}

/// <summary>
/// A batch as its sender and the connection's page read it: counts, and no record (A28). It says how many wait and never why one was left with nothing said.
/// </summary>
/// <param name="Origin">One of <see cref="InterfaceAcceptanceBatchOrigins"/>.</param>
/// <param name="Size">How many records it brought.</param>
/// <param name="Reports">While it waits: the reports it would start now. Once confirmed: those that were confirmed. Null where nobody was asked.</param>
/// <param name="Corrections">The same for corrections of reports.</param>
/// <param name="ReportsMade">The reports the engine has started of it, those undone since among them.</param>
/// <param name="CorrectionsMade">The corrections it has written of it, the same.</param>
/// <param name="ToDo">Messages still to be processed and changes still to be decided.</param>
/// <param name="ForAPerson">
/// Every other change of it that waits: the engine is done with it and it is not in the count to confirm. One left with nothing said is among them and is not
/// told apart, or what is missing here would tell of a court order beside the number of messages that proposed something ("Counts never tell of a court order").
/// So is one the queue no longer lists, its call having a report since: this is no count of what Incoming review shows.
/// </param>
/// <param name="LetThrough">One of <see cref="InterfaceAcceptanceLetThrough"/>, or null while it waits.</param>
/// <param name="MayConfirm">The reader holds the permission that sends such a batch, and may confirm its count.</param>
/// <param name="ConnectionLive">False while the connection is paused or retired: nothing of the batch moves, and its count cannot be confirmed.</param>
/// <param name="AcceptanceStopped">Automatic acceptance is stopped on the connection: a count cannot be confirmed until somebody starts it again.</param>
public sealed record InterfaceAcceptanceBatchDto(
    Guid Id, string Origin, string MadeBy, DateTime MadeUtc, int Size, InterfaceAcceptanceBatchState State,
    int? Reports, int? Corrections, int ReportsMade, int CorrectionsMade, int ToDo, int ForAPerson,
    string? LetThrough, DateTime? LetThroughUtc, string? ConfirmedBy, bool MayConfirm, bool ConnectionLive, bool AcceptanceStopped);

/// <summary>A connection's batches: every one that waits for a person to confirm its count or is being worked through, and the latest of the others.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceAcceptanceBatchesQuery(Guid ConnectionId) : IRequest<IReadOnlyList<InterfaceAcceptanceBatchDto>>;

/// <summary>One batch of a connection; null when it has none with that id.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceAcceptanceBatchQuery(Guid ConnectionId, Guid BatchId) : IRequest<InterfaceAcceptanceBatchDto?>;

/// <summary>
/// Confirms the count of an uploaded file: the engine may start those reports and write those corrections, and no more (A28). With the
/// permission that uploads a file. Each is decided afresh, and what the uploader may not change themselves waits for a person as ever (A15).
/// </summary>
/// <param name="Reports">The reports it would start, as read. Another count now is a conflict to read again.</param>
/// <param name="Corrections">The corrections it would write, as read.</param>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceFileCountCommand(Guid BatchId, int Reports, int Corrections) : IRequest;

/// <summary>The same for messages that were processed again, with the permission that sends them back.</summary>
[RequiresPermission(Permissions.InterfaceReplay)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceReplayCountCommand(Guid BatchId, int Reports, int Corrections) : IRequest;

/// <summary>The same for what a paused connection held when it was put live, and for what a stop left (A17), with the permission that does either.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceBacklogCountCommand(Guid ConnectionId, Guid BatchId, int Reports, int Corrections) : IRequest;

/// <summary>
/// Sets how large a file may be before a person confirms its count (the owner, 28 and 29 December 2026). What lets larger files through accepts more: where the
/// agency requires a second person (<c>InterfaceSecondPersonActivates</c>) it is only proposed, and the answer says so. What accepts less holds at once.
/// </summary>
/// <param name="AnySize">Files of any size are accepted without asking anyone.</param>
/// <param name="LargestUnasked">Otherwise, the most records a file may hold and be accepted with nobody asked.</param>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record SetInterfaceFileRuleCommand(Guid ConnectionId, bool AnySize, int LargestUnasked, int ExpectedRevision) : IRequest<InterfaceAcceptanceChange>;

/// <summary>The second person's confirmation of what was proposed for files. Never the proposer's.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record ConfirmInterfaceFileRuleCommand(Guid ConnectionId, int ExpectedRevision) : IRequest;

/// <summary>Takes back what was proposed for files: what holds stands.</summary>
[RequiresPermission(Permissions.InterfaceActivate)]
[Audited(AuditKind.Admin)]
public sealed record TakeBackInterfaceFileRuleProposalCommand(Guid ConnectionId, int ExpectedRevision) : IRequest;

public sealed class ConfirmInterfaceFileCountValidator : AbstractValidator<ConfirmInterfaceFileCountCommand>
{
    public ConfirmInterfaceFileCountValidator()
    {
        RuleFor(x => x.BatchId).NotEmpty();
        RuleFor(x => x.Reports).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Corrections).GreaterThanOrEqualTo(0);
    }
}

public sealed class ConfirmInterfaceReplayCountValidator : AbstractValidator<ConfirmInterfaceReplayCountCommand>
{
    public ConfirmInterfaceReplayCountValidator()
    {
        RuleFor(x => x.BatchId).NotEmpty();
        RuleFor(x => x.Reports).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Corrections).GreaterThanOrEqualTo(0);
    }
}

public sealed class ConfirmInterfaceBacklogCountValidator : AbstractValidator<ConfirmInterfaceBacklogCountCommand>
{
    public ConfirmInterfaceBacklogCountValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.BatchId).NotEmpty();
        RuleFor(x => x.Reports).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Corrections).GreaterThanOrEqualTo(0);
    }
}

public sealed class SetInterfaceFileRuleValidator : AbstractValidator<SetInterfaceFileRuleCommand>
{
    public SetInterfaceFileRuleValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.LargestUnasked).InclusiveBetween(InterfaceConnection.LargestFileUnaskedMin, InterfaceConnection.LargestFileUnaskedMax)
            .WithMessage($"Enter a number from {InterfaceConnection.LargestFileUnaskedMin} to {InterfaceConnection.LargestFileUnaskedMax:N0}.");
        RuleFor(x => x.ExpectedRevision).GreaterThanOrEqualTo(0);
    }
}

public sealed class ConfirmInterfaceFileRuleValidator : AbstractValidator<ConfirmInterfaceFileRuleCommand>
{
    public ConfirmInterfaceFileRuleValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

public sealed class TakeBackInterfaceFileRuleProposalValidator : AbstractValidator<TakeBackInterfaceFileRuleProposalCommand>
{
    public TakeBackInterfaceFileRuleProposalValidator() => RuleFor(x => x.ConnectionId).NotEmpty();
}

/// <summary>Making a batch, counting it and confirming its count (A28).</summary>
internal static class AcceptanceBatches
{
    public const string NotFound = "Batch not found.";
    public const string CountingCode = "interface.acceptance.batch-counting";
    public const string StoppedCode = "interface.acceptance.stopped";
    public const string NotLiveCode = "interface.acceptance.not-live";
    public const string DemoCode = "interface.acceptance.demo";

    /// <summary>
    /// The batch of <paramref name="size"/> records that came to the live connection <paramref name="connection"/> together, added to the context for the
    /// caller to save with them; or null when the engine considers nothing the connection brings (no kind is on or on trial), and there is nothing to
    /// count. What such a file proposes waits for a person, also where a kind is switched on while it is being processed (A14).
    /// </summary>
    /// <param name="id">For a file, the id its messages share.</param>
    /// <param name="waitedSinceUtc">
    /// For what waited, when the first of it came. A kind that was switched on or changed after that answers none of it by its size: a person confirms the
    /// count (A14).
    /// </param>
    public static async Task<InterfaceAcceptanceBatch?> MakeAsync(
        IApplicationDbContext db, InterfaceConnection connection, string origin, int size, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken,
        Guid? id = null, DateTime? waitedSinceUtc = null)
    {
        var rules = await db.InterfaceConnectionAcceptances.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == connection.AgencyId).ToListAsync(cancellationToken);
        if (size < 1 || !rules.Exists(r => r.IsAsked && InterfaceAcceptanceRegistry.Find(r.Kind) is not null))
            return null;
        var batch = InterfaceAcceptanceBatch.Of(connection, origin, size, byUserId, nowUtc, id);
        if (rules.Exists(r => r.IsOn && r.ChangedAtUtc > waitedSinceUtc))
            batch.AskAgain();
        db.InterfaceAcceptanceBatches.Add(batch);
        // Nobody was asked though it is large: the audit log says so, and by which choice (the owner's any-size files). A trial accepts nothing, and nor
        // does a stop: what comes meanwhile is asked about once somebody starts acceptance again (A17).
        if (batch.LetThrough == InterfaceAcceptanceLetThrough.NoPersonNeeded && rules.Exists(r => r.IsOn) && !connection.AcceptanceIsStopped)
        {
            connection.BatchLetThrough(batch);
            db.TouchConcurrencyToken(connection);
        }
        return batch;
    }

    /// <summary>
    /// What <paramref name="connection"/> held while it was paused becomes one batch as it goes live again: messages not processed yet, and changes the engine
    /// was asked about and had not answered. What is of a batch already keeps to that. It asks a person, however small it is, where a kind was switched on or
    /// changed since the first of it came. The caller saves.
    /// </summary>
    public static async Task OfWhatWaitedAsync(
        IApplicationDbContext db, InterfaceConnection connection, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var messages = await db.InterfaceMessages
            .Where(m => m.ConnectionId == connection.Id && m.AgencyId == connection.AgencyId && m.Direction == InterfaceDirection.Inbound && !m.TestMode
                        && m.Outcome == InterfaceMessageOutcome.Waiting && m.AcceptanceBatchId == null).ToListAsync(cancellationToken);
        var suggestions = await db.InterfaceSuggestions
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == connection.AgencyId && s.DraftDueUtc != null && s.AcceptanceBatchId == null
                        && (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted)).ToListAsync(cancellationToken);
        var came = messages.Select(m => m.ReceivedUtc).Concat(suggestions.Select(s => s.RefreshedUtc ?? s.MadeUtc)).DefaultIfEmpty(nowUtc).Min();
        if (await MakeAsync(db, connection, InterfaceAcceptanceBatchOrigins.PutLive, messages.Count + suggestions.Count, byUserId, nowUtc, cancellationToken,
                waitedSinceUtc: came) is not { } batch)
            return;
        messages.ForEach(m => m.JoinBatch(batch));
        suggestions.ForEach(s => s.JoinBatch(batch));
    }

    /// <summary>
    /// The connection's batches that were let through and are not worked through yet ask a person again, about what is left of them: when acceptance is started
    /// again after a stop (A17), and when a kind of data comes to accept more (A14). Written on the batch alone: the engine asks it before each act. Returns
    /// their ids. The caller saves.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> AskAgainAsync(IApplicationDbContext db, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var unfinished = await db.InterfaceAcceptanceBatches
            .Where(b => b.ConnectionId == connection.Id && b.AgencyId == connection.AgencyId && b.LetThrough != null
                        && (db.InterfaceMessages.Any(m => m.AgencyId == b.AgencyId && m.AcceptanceBatchId == b.Id && m.Outcome == InterfaceMessageOutcome.Waiting)
                            || db.InterfaceSuggestions.Any(s => s.AgencyId == b.AgencyId && s.AcceptanceBatchId == b.Id && s.DraftDueUtc != null
                                                                && (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted))))
            .ToListAsync(cancellationToken);
        unfinished.ForEach(b => b.AskAgain());
        return [.. unfinished.Select(b => b.Id)];
    }

    /// <summary>
    /// The suggestions of the connection's batches that the engine found clean, would act on if a person confirmed them (nobody has, or their batch asks
    /// again: <see cref="InterfaceAcceptanceBatch.AskAgain"/>), and that wait as they were decided: the latest decision about that revision says so, under a kind that was on then and is now, and nobody has answered it or settled it
    /// another way. Whoever may see them: a count is of all of them, since that is what is confirmed.
    /// </summary>
    private static async Task<IQueryable<InterfaceSuggestion>> CleanAsync(IApplicationDbContext db, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var on = (await db.InterfaceConnectionAcceptances.AsNoTracking()
                .Where(r => r.ConnectionId == connection.Id && r.AgencyId == connection.AgencyId).ToListAsync(cancellationToken))
            .Where(r => r.IsOn).Select(r => r.Kind).ToList();
        return db.InterfaceSuggestions.WhereOpen(db.Access, db)
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == connection.AgencyId && s.AcceptanceBatchId != null
                        && (s.BatchConfirmedUtc == null || db.InterfaceAcceptanceBatches.Any(b => b.Id == s.AcceptanceBatchId && b.LetThrough == null))
                        && s.Status == InterfaceSuggestionStatus.Waiting && s.DraftDueUtc == null)
            .WhereFoundClean(db, on);
    }

    /// <summary>
    /// Those of the connection's <paramref name="batches"/> that are not finished: they wait for a person to confirm a count, are still being counted, or were
    /// let through and are still being accepted.
    /// </summary>
    public static async Task<IQueryable<InterfaceAcceptanceBatch>> WhereUnfinishedAsync(
        IQueryable<InterfaceAcceptanceBatch> batches, IApplicationDbContext db, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        var clean = await CleanAsync(db, connection, cancellationToken);
        return batches.Where(b =>
            db.InterfaceMessages.Any(m => m.AgencyId == b.AgencyId && m.AcceptanceBatchId == b.Id && m.Outcome == InterfaceMessageOutcome.Waiting)
            || db.InterfaceSuggestions.Any(s => s.AgencyId == b.AgencyId && s.AcceptanceBatchId == b.Id && s.DraftDueUtc != null
                                                && (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted))
            || (b.LetThrough == null && clean.Any(s => s.AcceptanceBatchId == b.Id)));
    }

    /// <summary>
    /// Those of which the engine's latest decision, of the revision that waits, is that it would accept them, under a kind of <paramref name="kinds"/> that was on.
    /// One left with nothing said has no decision, so it is in no count (the specification, "Counts never tell of a court order"): nor is one that a person
    /// confirmed and the engine then left so, whose decision is from before the confirmation.
    /// </summary>
    public static IQueryable<InterfaceSuggestion> WhereFoundClean(
        this IQueryable<InterfaceSuggestion> query, IApplicationDbContext db, IReadOnlyCollection<string> kinds, DateTime? sinceUtc = null)
    {
        var since = sinceUtc ?? DateTime.MinValue;
        return query.Where(s => db.InterfaceAcceptanceDecisions.Any(d =>
            d.SuggestionId == s.Id && d.AgencyId == s.AgencyId && d.SuggestionRevision == s.Revision
            && d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept && d.Position == nameof(InterfaceAcceptancePosition.On) && kinds.Contains(d.Kind)
            && d.DecidedUtc >= since && (s.BatchConfirmedUtc == null || d.DecidedUtc >= s.BatchConfirmedUtc) && d.PersonDid == null
            && !db.InterfaceAcceptanceDecisions.Any(later => later.SuggestionId == s.Id && later.AgencyId == s.AgencyId
                                                             && later.SuggestionRevision == s.Revision && later.DecidedUtc > d.DecidedUtc)));
    }

    /// <summary>
    /// What the stop of the connection's acceptance left (A17): found clean since the stop, and waiting as decided. One the
    /// engine is still to look at is not left yet, and one of a batch that waits for its own count is not among them: its batch keeps offering that.
    /// </summary>
    public static IQueryable<InterfaceSuggestion> LeftByTheStop(IApplicationDbContext db, InterfaceConnection connection, IReadOnlyCollection<string> kindsOn) =>
        db.InterfaceSuggestions.WhereOpen(db.Access, db)
            .Where(s => s.ConnectionId == connection.Id && s.AgencyId == connection.AgencyId && s.DraftDueUtc == null
                        && (s.AcceptanceBatchId == null
                            || db.InterfaceAcceptanceBatches.Any(b => b.Id == s.AcceptanceBatchId
                                                                      && (b.LetThrough == InterfaceAcceptanceLetThrough.Small
                                                                          || b.LetThrough == InterfaceAcceptanceLetThrough.NoPersonNeeded
                                                                          || (b.LetThrough == InterfaceAcceptanceLetThrough.Confirmed && s.BatchConfirmedUtc != null)))))
            .WhereFoundClean(db, kindsOn, connection.AcceptanceStoppedUtc);

    /// <summary>The <paramref name="batches"/> of <paramref name="connection"/> with their counts, in the order given.</summary>
    public static async Task<IReadOnlyList<InterfaceAcceptanceBatchDto>> ReadAsync(
        IApplicationDbContext db, InterfaceConnection connection, IReadOnlyList<InterfaceAcceptanceBatch> batches, IUserLookupService users,
        ICurrentUserContext currentUser, CancellationToken cancellationToken)
    {
        if (batches.Count == 0)
            return [];
        var ids = batches.Select(b => (Guid?)b.Id).ToList();
        var toProcess = await db.InterfaceMessages.AsNoTracking()
            .Where(m => m.AgencyId == connection.AgencyId && ids.Contains(m.AcceptanceBatchId) && m.Outcome == InterfaceMessageOutcome.Waiting)
            .GroupBy(m => m.AcceptanceBatchId).Select(g => new { Batch = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var suggestions = await db.InterfaceSuggestions.AsNoTracking()
            .Where(s => s.AgencyId == connection.AgencyId && ids.Contains(s.AcceptanceBatchId))
            .GroupBy(s => new
            {
                s.AcceptanceBatchId, s.Kind,
                Waits = s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted,
                Due = s.DraftDueUtc != null,
                ByEngine = s.AnsweredUtc != null && s.AnsweredByUserId == null
                           && (s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Undone),
            })
            .Select(g => new { g.Key.AcceptanceBatchId, g.Key.Kind, g.Key.Waits, g.Key.Due, g.Key.ByEngine, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var clean = await (await CleanAsync(db, connection, cancellationToken)).AsNoTracking().Where(s => ids.Contains(s.AcceptanceBatchId))
            .GroupBy(s => new { s.AcceptanceBatchId, s.Kind }).Select(g => new { g.Key.AcceptanceBatchId, g.Key.Kind, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            batches.SelectMany(b => new[] { b.MadeByUserId, b.ConfirmedByUserId }).OfType<Guid>().Distinct(), cancellationToken);

        return batches.Select(b =>
        {
            var mine = suggestions.Where(s => s.AcceptanceBatchId == b.Id).ToList();
            int Clean(InterfaceSuggestionKind kind) => clean.Where(c => c.AcceptanceBatchId == b.Id && c.Kind == kind).Sum(c => c.Count);
            int Made(InterfaceSuggestionKind kind) => mine.Where(s => s.ByEngine && s.Kind == kind).Sum(s => s.Count);
            var (reports, corrections) = (Clean(InterfaceSuggestionKind.NewReport), Clean(InterfaceSuggestionKind.ReportChange));
            var toDo = toProcess.Where(m => m.Batch == b.Id).Sum(m => m.Count) + mine.Where(s => s is { Waits: true, Due: true }).Sum(s => s.Count);
            var asked = b.LetThrough is null;
            var state = toDo > 0 ? (asked ? InterfaceAcceptanceBatchState.Counting : InterfaceAcceptanceBatchState.Accepting)
                : !asked ? InterfaceAcceptanceBatchState.Done
                : reports + corrections > 0 ? InterfaceAcceptanceBatchState.WaitsForConfirmation
                : InterfaceAcceptanceBatchState.NothingToAccept;
            return new InterfaceAcceptanceBatchDto(
                b.Id, b.Origin, names.GetValueOrDefault(b.MadeByUserId) ?? "A former user", b.MadeUtc, b.Size, state,
                asked ? reports : b.ReportsShown, asked ? corrections : b.CorrectionsShown,
                Made(InterfaceSuggestionKind.NewReport), Made(InterfaceSuggestionKind.ReportChange), toDo,
                mine.Where(s => s is { Waits: true, Due: false }).Sum(s => s.Count) - (asked ? reports + corrections : 0),
                b.LetThrough, b.LetThroughUtc, b.ConfirmedByUserId is { } by ? names.GetValueOrDefault(by) ?? "A former user" : null,
                MayConfirm: asked && !currentUser.IsDemoUser && currentUser.HasPermission(PermissionFor(b.Origin)),
                connection.Status == InterfaceConnectionStatus.Live, connection.AcceptanceIsStopped);
        }).ToList();
    }

    /// <summary>The permission that sends a batch of <paramref name="origin"/>, which is the one that confirms its count (the specification, "Permissions").</summary>
    private static string PermissionFor(string origin) => origin switch
    {
        InterfaceAcceptanceBatchOrigins.File => Permissions.InterfaceReview,
        InterfaceAcceptanceBatchOrigins.ProcessedAgain => Permissions.InterfaceReplay,
        _ => Permissions.InterfaceActivate,
    };

    /// <summary>
    /// A person confirms the count of a batch of one of <paramref name="origins"/> (A28): exactly the suggestions they were shown are asked for again, in
    /// one save with the batch, its audit row and a look at the connection as it stands. A count that is another by now is a conflict to read again.
    /// </summary>
    public static async Task ConfirmAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, TimeProvider clock, Guid batchId,
        IReadOnlyCollection<string> origins, int reports, int corrections, CancellationToken cancellationToken, Guid? connectionId = null)
    {
        // As the upload of a file: a day's file is thousands of records, and the demo counts a visitor's records one at a time.
        if (currentUser.IsDemoUser)
            throw new DomainException(DemoCode, "The demo accepts no batch of incoming data.");
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var batch = await db.InterfaceAcceptanceBatches.FirstOrDefaultAsync(
                        b => b.Id == batchId && b.AgencyId == agencyId && origins.Contains(b.Origin) && (connectionId == null || b.ConnectionId == connectionId),
                        cancellationToken)
                    ?? throw new InvalidOperationException(NotFound);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, batch.ConnectionId, cancellationToken);
        if (connection.Status != InterfaceConnectionStatus.Live)
            throw new DomainException(NotLiveCode, "This connection is not live, so nothing of it is accepted. Put it live first.");
        if (connection.AcceptanceIsStopped)
            throw new DomainException(StoppedCode, "Automatic acceptance is stopped on this connection. Someone has to start it again first.");
        if (batch.LetThrough is null
            && (await db.InterfaceMessages.AnyAsync(m => m.AgencyId == agencyId && m.AcceptanceBatchId == batchId && m.Outcome == InterfaceMessageOutcome.Waiting, cancellationToken)
                || await db.InterfaceSuggestions.AnyAsync(s => s.AgencyId == agencyId && s.AcceptanceBatchId == batchId && s.DraftDueUtc != null
                                                               && (s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted), cancellationToken)))
            throw new DomainException(CountingCode, "This is still being processed, so its count is not known yet. Try again in a moment.");

        var clean = await (await CleanAsync(db, connection, cancellationToken)).Where(s => s.AcceptanceBatchId == batchId).ToListAsync(cancellationToken);
        if (batch.LetThrough is null
            && (clean.Count(s => s.Kind == InterfaceSuggestionKind.NewReport) != reports || clean.Count(s => s.Kind == InterfaceSuggestionKind.ReportChange) != corrections))
            throw new RecordVersionConflictException("count", "The count changed since you read it. Read it again, then confirm it.");
        var now = clock.GetUtcNow().UtcDateTime;
        batch.Confirm(reports, corrections, tenant.GetUserId(), now);
        clean.ForEach(s => s.ConfirmWithBatch(batchId, now));
        connection.BatchLetThrough(batch);
        // The connection takes part in the save: one paused or stopped in the same moment makes this a conflict, and nothing is asked for.
        db.TouchConcurrencyToken(connection);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class GetInterfaceAcceptanceBatchesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, ICurrentUserContext currentUser)
    : IRequestHandler<GetInterfaceAcceptanceBatchesQuery, IReadOnlyList<InterfaceAcceptanceBatchDto>>,
        IRequestHandler<GetInterfaceAcceptanceBatchQuery, InterfaceAcceptanceBatchDto?>
{
    /// <summary>How many the page shows of those that wait for nobody, the latest.</summary>
    internal const int Latest = 5;

    /// <summary>The most unfinished ones that are read at once, the latest: a year of files nobody confirmed is not a page.</summary>
    internal const int MostUnfinished = 50;

    public async Task<IReadOnlyList<InterfaceAcceptanceBatchDto>> Handle(GetInterfaceAcceptanceBatchesQuery request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionAsync(request.ConnectionId, cancellationToken);
        var batches = db.InterfaceAcceptanceBatches.AsNoTracking().Where(b => b.ConnectionId == connection.Id && b.AgencyId == connection.AgencyId);
        // One with nothing to accept waits for nobody: it is one of the latest, or not shown, and takes no place of one that is not finished.
        var unfinished = await (await AcceptanceBatches.WhereUnfinishedAsync(batches, db, connection, cancellationToken))
            .OrderByDescending(b => b.MadeUtc).ThenBy(b => b.Id).Take(MostUnfinished).ToListAsync(cancellationToken);
        var shown = unfinished.Select(b => b.Id).ToList();
        var others = await batches.Where(b => !shown.Contains(b.Id)).OrderByDescending(b => b.MadeUtc).ThenBy(b => b.Id).Take(Latest).ToListAsync(cancellationToken);
        var read = await AcceptanceBatches.ReadAsync(db, connection, [.. unfinished, .. others], users, currentUser, cancellationToken);
        var asks = read.Where(b => b.State is InterfaceAcceptanceBatchState.WaitsForConfirmation or InterfaceAcceptanceBatchState.Counting).ToList();
        var accepting = read.Where(b => b.State == InterfaceAcceptanceBatchState.Accepting).ToList();
        return [.. asks, .. accepting, .. read.Except(asks).Except(accepting).OrderByDescending(b => b.MadeUtc).Take(Latest)];
    }

    public async Task<InterfaceAcceptanceBatchDto?> Handle(GetInterfaceAcceptanceBatchQuery request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionAsync(request.ConnectionId, cancellationToken);
        var batch = await db.InterfaceAcceptanceBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == request.BatchId && b.ConnectionId == connection.Id && b.AgencyId == connection.AgencyId, cancellationToken);
        return batch is null ? null : (await AcceptanceBatches.ReadAsync(db, connection, [batch], users, currentUser, cancellationToken))[0];
    }

    private async Task<InterfaceConnection> ConnectionAsync(Guid id, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        return await db.InterfaceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.AgencyId == agencyId, cancellationToken)
               ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
    }
}

public sealed class ConfirmInterfaceCountHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, TimeProvider clock)
    : IRequestHandler<ConfirmInterfaceFileCountCommand>, IRequestHandler<ConfirmInterfaceReplayCountCommand>, IRequestHandler<ConfirmInterfaceBacklogCountCommand>
{
    public Task Handle(ConfirmInterfaceFileCountCommand request, CancellationToken cancellationToken) =>
        AcceptanceBatches.ConfirmAsync(db, tenant, currentUser, clock, request.BatchId, [InterfaceAcceptanceBatchOrigins.File],
            request.Reports, request.Corrections, cancellationToken);

    public Task Handle(ConfirmInterfaceReplayCountCommand request, CancellationToken cancellationToken) =>
        AcceptanceBatches.ConfirmAsync(db, tenant, currentUser, clock, request.BatchId, [InterfaceAcceptanceBatchOrigins.ProcessedAgain],
            request.Reports, request.Corrections, cancellationToken);

    public Task Handle(ConfirmInterfaceBacklogCountCommand request, CancellationToken cancellationToken) =>
        AcceptanceBatches.ConfirmAsync(db, tenant, currentUser, clock, request.BatchId,
            [InterfaceAcceptanceBatchOrigins.PutLive, InterfaceAcceptanceBatchOrigins.StartedAgain],
            request.Reports, request.Corrections, cancellationToken, request.ConnectionId);
}

public sealed class InterfaceFileRuleHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<SetInterfaceFileRuleCommand, InterfaceAcceptanceChange>, IRequestHandler<ConfirmInterfaceFileRuleCommand>,
        IRequestHandler<TakeBackInterfaceFileRuleProposalCommand>
{
    public async Task<InterfaceAcceptanceChange> Handle(SetInterfaceFileRuleCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var settings = await Configurations.Settings.AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        // The agency's setting and nothing else says whether it waits for a second person (the owner, 28 December 2026).
        var change = connection.SetFileRule(
            request.AnySize, request.LargestUnasked, request.ExpectedRevision, InterfaceConnectionRules.SecondPersonRequired(settings),
            tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return change;
    }

    public async Task Handle(ConfirmInterfaceFileRuleCommand request, CancellationToken cancellationToken)
    {
        var connection = await InterfaceConnectionRules.FindAsync(db, InterfaceConnectionRules.RequireAgency(tenant), request.ConnectionId, cancellationToken);
        connection.ConfirmFileRule(request.ExpectedRevision, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(TakeBackInterfaceFileRuleProposalCommand request, CancellationToken cancellationToken)
    {
        var connection = await InterfaceConnectionRules.FindAsync(db, InterfaceConnectionRules.RequireAgency(tenant), request.ConnectionId, cancellationToken);
        connection.TakeBackFileRuleProposal(request.ExpectedRevision, tenant.GetUserId(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>
/// The answers to one's own lookup as they stand (roadmap 1G.1, D12, D17): for the person who ran it, in the session and the agency they ran it in, while they are held.
/// With <paramref name="After"/> it waits for the next change, for 25 seconds at most, so a lookup takes a handful of reads and not one a second.
/// </summary>
/// <remarks>
/// A reference read: that somebody looked at their own answers again says nothing new. The first showing of each source's answer is recorded in the log, and the first of them
/// also as a view in the audit trail, before anything is handed over; if that cannot be written, nothing is.
/// </remarks>
/// <param name="After">The version the reader has; null for whatever stands now.</param>
[RequiresPermission(Permissions.LookupRun)]
[Audited(AuditKind.Reference, Subject = AuditSubjects.Lookup, SubjectKey = nameof(Id))]
public sealed record GetLookupQuery(Guid Id, int? After = null) : IRequest<LookupAnswersDto>;

/// <param name="Version">To ask for the next change with.</param>
/// <param name="Waiting">Whether a source is still waited for.</param>
/// <param name="WaitEndsAtUtc">When the sources that are silent then read "no answer in time".</param>
/// <param name="HeldUntilUtc">When the answers go; null while a source is waited for.</param>
/// <param name="Message">What to do about how it ended, in the words of the specification; null where the sources say it all.</param>
/// <param name="StateReason">The switch's own reason, whole, where it refused the ask as it was written.</param>
public sealed record LookupAnswersDto(
    Guid Id, LookupKind Kind, DateTime AskedAtUtc, int Version, bool Waiting, DateTime WaitEndsAtUtc, DateTime? HeldUntilUtc, LookupOutcome Outcome, string? Message,
    string? StateReason, IReadOnlyList<LookupSourceDto> Sources)
{
    public override string ToString() => $"(the answers to lookup {Id})";
}

public sealed record LookupSourceDto(string Key, string Name, LookupSourceState State, DateTime? EndedAtUtc, IReadOnlyList<LookupAnswerDto> Answers);

/// <param name="Files">The files it came from, by the names people know; empty where it is on no list, which is why it is protected.</param>
/// <param name="NeedsConfirmation">It is a record of a file whose hits are confirmed with the agency that entered them (D21).</param>
/// <param name="Text">The source's text, whole and as sent.</param>
/// <param name="ArrivedLate">It came after its source's time was up (D25).</param>
public sealed record LookupAnswerDto(
    int Number, LookupReading Reading, LookupAnswerClass Class, IReadOnlyList<string> Files, bool NeedsConfirmation, string Text, IReadOnlyList<LookupAnswerFieldDto> Fields,
    DateTime ReceivedAtUtc, bool ArrivedLate)
{
    public override string ToString() => $"(answer {Number})";
}

public sealed record LookupAnswerFieldDto(string Name, string Value)
{
    public override string ToString() => $"({Name})";
}

public sealed class GetLookupHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, ISessionGate gate, IUserLookupService users, LookupHold hold, TimeProvider clock,
    ILogger<GetLookupHandler> logger)
    : IRequestHandler<GetLookupQuery, LookupAnswersDto>
{
    public const string NotFound = "Lookup not found.";

    /// <summary>The event type of the audit row of the first answer shown: the same for a record and for "no record".</summary>
    public const string AnswerShownAction = "LookupAnswerShown";

    public async Task<LookupAnswersDto> Handle(GetLookupQuery request, CancellationToken cancellationToken)
    {
        var owner = Owner();
        var held = hold.Find(request.Id);
        if (held?.For(owner, Now) is not { } view)
            throw await GoneAsync(request.Id, owner, cancellationToken);

        // Only for the version that stands: a later one was never given out, and waiting for it would hold the request for nothing.
        if (request.After is { } after && view.Version == after)
        {
            await WaitAsync(held, after, cancellationToken);
            // Much may have happened meanwhile: signed out, locked, another agency, a permission taken away. Nothing is handed over that would be refused now.
            await gate.EnsureOpenAsync(cancellationToken);
            if (!user.HasPermission(Permissions.LookupRun))
                throw new UnauthorizedAccessException("You don't have permission to run lookups.");
            owner = Owner();
        }

        await held.Showing.WaitAsync(cancellationToken);
        try
        {
            view = held.For(owner, Now) ?? throw await GoneAsync(request.Id, owner, cancellationToken);
            if (held.NotShownYet(view) is { Count: > 0 } first)
            {
                await RecordShownAsync(held, first, cancellationToken);
                held.NowShown(first);
            }
        }
        finally
        {
            held.Showing.Release();
        }
        return ToDto(held, view);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private LookupOwner Owner() => new(tenant.GetUserId(), user.SessionId ?? string.Empty, tenant.GetAgencyId());

    /// <summary>One's own whose answers are gone says so; anybody else's, and none, is not found.</summary>
    private async Task<Exception> GoneAsync(Guid id, LookupOwner owner, CancellationToken cancellationToken) =>
        await db.Lookups.AsNoTracking().AnyAsync(l => l.Id == id && l.AgencyId == owner.AgencyId && l.AskedByUserId == owner.UserId, cancellationToken)
            ? new LookupEndedException()
            : new InvalidOperationException(NotFound);

    private async Task WaitAsync(HeldLookup held, int after, CancellationToken cancellationToken)
    {
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var time = Task.Delay(LookupClocks.LongestRead, clock, enough.Token);
        await Task.WhenAny(held.ChangedSince(after), time);
        await enough.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Says on each source's line when its answer was first shown and, for the first of the lookup, writes the view's audit row, in one save (D17). Without it the answer is not
    /// handed over: an answer nobody can say was seen is the access the policy forbids.
    /// </summary>
    private async Task RecordShownAsync(HeldLookup held, IReadOnlyList<HeldSource> first, CancellationToken cancellationToken)
    {
        // The desk writes the same row as each source ends: one at a time, or the later of the two would be refused.
        await held.Keeping.WaitAsync(cancellationToken);
        try
        {
            var now = Now;
            var lookup = await db.Lookups.Include(l => l.Sources).SingleAsync(l => l.Id == held.Id && l.AgencyId == held.Owner.AgencyId, cancellationToken);
            foreach (var source in first)
            {
                var line = lookup.Source(source.Key, source.Name);
                line.Answered(source.EndedAtUtc ?? now);
                line.ShownAt(now);
            }
            if (!held.AnyShown)
                db.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(new AuditAccessEntry
                {
                    Category = AuditCategories.Of(AuditKind.View),
                    ActionType = AnswerShownAction,
                    EventType = AnswerShownAction,
                    Outcome = AuditOutcomes.Succeeded,
                    Severity = "Information",
                    OccurredOnUtc = now,
                    JurisdictionId = held.JurisdictionId,
                    AgencyId = held.Owner.AgencyId,
                    UserId = held.Owner.UserId,
                    Source = AuditScope.Current?.Source ?? AuditSources.System,
                    ClientAddress = AuditScope.Current?.ClientAddress,
                    SessionId = held.Owner.SessionId,
                    CorrelationId = AuditScope.Current?.CorrelationId,
                    RequestName = nameof(GetLookupQuery),
                    Subjects = [AuditSubject.ById(AuditSubjects.Lookup, held.Id)],
                    Message = $"An answer to a state and national lookup was shown: {LookupLabels.Of(held.Kind)}.",
                }, await users.GetDisplayNameAsync(held.Owner.UserId, cancellationToken)));
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // By its type alone, as for the lookup itself.
            logger.LogError("An answer to lookup {LookupId} was not shown, because that it was could not be saved ({ErrorType}).", held.Id,
                (exception.InnerException ?? exception).GetType().Name);
            throw new AuditUnavailableException("The answer is here, but that you saw it could not be recorded, so it is not shown. Try again in a moment.");
        }
        finally
        {
            held.Keeping.Release();
        }
    }

    private static LookupAnswersDto ToDto(HeldLookup held, HeldView view) => new(
        held.Id, held.Kind, held.AskedAtUtc, view.Version, view.Waiting, held.WaitEndsAtUtc, view.HeldUntilUtc, view.Outcome, LookupWords.Of(view.Outcome), view.StateReason,
        view.Sources.Select(s => new LookupSourceDto(s.Key, s.Name, s.State, s.EndedAtUtc,
            s.Answers.Select(a => new LookupAnswerDto(a.Number, a.Reading, a.Class, a.Files.Select(f => f.Name).ToList(),
                a.Reading == LookupReading.Record && a.Files.Any(f => f.NeedsConfirmation), a.Text,
                a.Fields.Select(f => new LookupAnswerFieldDto(f.Name, f.Value)).ToList(), a.ReceivedAtUtc, a.Late)).ToList())).ToList());
}

/// <summary>What a lookup's ending means for the person who asked (the specification, "Failures in words").</summary>
public static class LookupWords
{
    public static string? Of(LookupOutcome outcome) => outcome switch
    {
        LookupOutcome.NotKnownTaken => "We do not know whether the search was made. Treat this as no answer. Run it again or use your terminal.",
        LookupOutcome.StateRefusedOperator => "The state system refused your operator ID. See your agency's terminal coordinator (TAC).",
        LookupOutcome.StateRefusedConnection => "The state system refused this connection. Use your terminal or ask dispatch.",
        LookupOutcome.StateRefusedRequest => "The state system refused the lookup as it was written. Nothing was searched.",
        _ => null,
    };
}

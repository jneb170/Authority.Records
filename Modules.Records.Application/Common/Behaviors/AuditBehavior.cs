using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Records every MediatR request in the audit trail, from a Blazor page or from <c>/api/v1</c>, without the handler
/// doing anything (roadmap 1.4, <c>Documents/specs/1.4-complete-audit.md</c>). Registered first, so it also sees the
/// attempts <see cref="AuthorizationBehavior{TRequest,TResponse}"/> refuses (CJIS AU-2 c: unsuccessful attempts).
/// </summary>
/// <remarks>
/// <para>What is written follows the request's <see cref="AuditedAttribute"/> (see <see cref="AuditKind"/>):</para>
/// <list type="bullet">
/// <item>a read writes its row before the response is returned, and is refused with
/// <see cref="AuditUnavailableException"/> when the row cannot be written (D9);</item>
/// <item>a change that recorded itself through its domain events writes no second row (D5); one that failed, was
/// refused, or recorded nothing gets an access row, and a failed write of that row is logged but does not undo the
/// committed change (D10);</item>
/// <item>a <see cref="AuditKind.Reference"/> request is recorded only when it fails or is refused;</item>
/// <item>a request sent from inside a handler is covered by the outer request's row (D4);</item>
/// <item>a read identical to one the same session wrote seconds ago is coalesced (D18).</item>
/// </list>
/// </remarks>
public sealed class AuditBehavior<TRequest, TResponse>(
    IAuditWriter writer,
    IAuditOrigin origin,
    ITenantProvider tenant,
    IAuditIdentifierTokenizer tokenizer,
    AuditReadCoalescer coalescer,
    ILogger<AuditBehavior<TRequest, TResponse>>? logger = null)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>How long an audit write may take before the read it records is refused.</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The most records one row lists: a search's first page, an export's rows.</summary>
    public const int MaxSubjects = 10_000;

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        // A request sent from inside a handler is part of the outer request, whose row covers it (D4).
        if (AuditScope.Current is not null)
            return await next(cancellationToken);

        var rule = AuditRequestRule.For(request.GetType());
        if (!rule.Declared)
        {
            _logger.LogWarning("Request {RequestName} has no [Audited] attribute; it is audited as a view with no subject.", rule.RequestName);
        }

        var scope = new AuditScope(Guid.NewGuid(), origin.Source, origin.ClientAddress, origin.SessionId);
        // Who acts, read before the handler runs: a principal revalidated away mid-request must not lose the row its
        // agency or user.
        var actor = Actor();
        var occurredOnUtc = TruncateToMilliseconds(DateTime.UtcNow);
        var stopwatch = Stopwatch.StartNew();

        TResponse response;
        using (AuditScope.Enter(scope))
        {
            try
            {
                response = await next(cancellationToken);
            }
            catch (Exception exception)
            {
                var outcome = RequestExceptionClassifier.Classify(exception);
                await TryWriteAsync(
                    Build(request, rule, scope, actor, occurredOnUtc, stopwatch.Elapsed, outcome, default, exception).Entry,
                    refuseOnFailure: false);
                throw;
            }
        }

        stopwatch.Stop();
        var succeeded = rule.Kind is AuditKind.View or AuditKind.Print && response is null
            ? AuditOutcomes.NotFound
            : AuditOutcomes.Succeeded;

        if (!ShouldWriteSuccess(rule, scope, succeeded))
            return response;

        var (entry, criteria) = Build(request, rule, scope, actor, occurredOnUtc, stopwatch.Elapsed, succeeded, response, exception: null);

        // A Blazor page load runs its queries in prerender and again in the circuit: the second is coalesced (D18).
        var coalesceKey = rule.IsRead && rule.Kind is not (AuditKind.Print or AuditKind.Export) ? CoalesceKey(entry, criteria) : null;
        if (coalesceKey is not null && coalescer.IsRecent(coalesceKey))
            return response;

        bool written;
        try
        {
            written = await TryWriteAsync(entry, refuseOnFailure: rule.IsRead);
        }
        catch (AuditUnavailableException)
        {
            // The read is refused, so its response is never handed on: release what it holds (a mugshot's open file).
            await DisposeAsync(response);
            throw;
        }

        // Only a row that was written lets an identical read be coalesced: one remembered before its write could let a
        // concurrent identical read through unrecorded if that write then failed.
        if (written && coalesceKey is not null)
            coalescer.Remember(coalesceKey);

        return response;
    }

    private static async ValueTask DisposeAsync(TResponse response)
    {
        try
        {
            if (response is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (response is IDisposable disposable)
                disposable.Dispose();
        }
        catch (Exception)
        {
            // Best effort: the refusal is what the caller needs to see.
        }
    }

    private static bool ShouldWriteSuccess(AuditRequestRule rule, AuditScope scope, string outcome) => rule.Kind switch
    {
        AuditKind.Reference => false,
        // A change that wrote its own change rows is already in the trail with what changed (D5).
        AuditKind.Change => !scope.ChangeRowsWritten,
        AuditKind.Admin when !rule.IsQuery => !scope.ChangeRowsWritten,
        _ => true,
    } || outcome != AuditOutcomes.Succeeded;

    /// <returns>The row, and its criteria in full (the row's <c>Payload</c> may be cut short), for coalescing.</returns>
    private (AuditAccessEntry Entry, string Criteria) Build(
        TRequest request,
        AuditRequestRule rule,
        AuditScope scope,
        (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor,
        DateTime occurredOnUtc,
        TimeSpan elapsed,
        string outcome,
        TResponse? response,
        Exception? exception)
    {
        var subjects = new List<AuditSubject>(SafeRequestSubjects(rule, request));
        if (exception is IAuditSubjects disclosed)
        {
            // A refusal that showed the caller records (the name duplicate check's matches) names them, as a search
            // would (roadmap 1.4).
            foreach (var subject in disclosed.GetAuditSubjects().Take(ListPaging.MaxPageSize))
            {
                if (!subjects.Contains(subject))
                    subjects.Add(subject);
            }
        }
        int? resultCount = null;
        if (exception is null && rule.Kind is AuditKind.Search or AuditKind.List or AuditKind.Export or AuditKind.View or AuditKind.AuditRead)
        {
            // A view names extra records only when its response says so (IAuditSubjects); a search's or export's items
            // are the records it returned.
            // A list or an audit read records only how many it returned, so it reads no items.
            // D12: a search names the records of its first page at most; an export every record it holds.
            var cap = rule.Kind == AuditKind.Export ? MaxSubjects : ListPaging.MaxPageSize;
            var (returned, count) = AuditRequestRule.ResponseSubjects(
                response, cap, itemsToo: rule.Kind is AuditKind.Search or AuditKind.Export);
            if (rule.Kind is AuditKind.Search or AuditKind.List or AuditKind.AuditRead)
                resultCount = count;
            if (rule.Kind is AuditKind.Search or AuditKind.Export or AuditKind.View)
            {
                foreach (var subject in returned)
                {
                    if (subjects.Count >= cap)
                        break;
                    if (!subjects.Contains(subject))
                        subjects.Add(subject);
                }
            }
            if (rule.Kind == AuditKind.Export)
                resultCount = count ?? subjects.Count;
        }

        var (jurisdictionId, agencyId, userId) = actor;
        // A refused or failed search keeps its criteria too, redacted as on success: what was tried matters as much.
        var kept = rule.KeepsCriteria ? AuditCriteria.SerializeFull(request, tokenizer) : null;
        string criteria;
        if (exception is null)
        {
            criteria = kept ?? "{}";
        }
        else
        {
            var described = JsonSerializer.SerializeToNode(RequestExceptionClassifier.Describe(exception))!.AsObject();
            if (kept is not null)
                described["Criteria"] = JsonNode.Parse(kept);
            criteria = described.ToJsonString();
        }
        var payload = AuditCriteria.Bound(criteria);

        return (new AuditAccessEntry
        {
            Category = AuditCategories.Of(rule.Kind),
            ActionType = rule.Kind.ToString(),
            EventType = rule.RequestName,
            RequestName = rule.RequestName,
            Outcome = outcome,
            Severity = outcome is AuditOutcomes.Succeeded or AuditOutcomes.NotFound or AuditOutcomes.Cancelled ? "Information" : "Warning",
            OccurredOnUtc = occurredOnUtc,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = scope.Source,
            ClientAddress = scope.ClientAddress,
            SessionId = scope.SessionId,
            CorrelationId = scope.CorrelationId,
            DurationMs = (int)Math.Min(int.MaxValue, elapsed.TotalMilliseconds),
            ResponseBytes = exception is null && rule.Kind is AuditKind.Print or AuditKind.Export ? AuditRequestRule.ResponseBytes(response) : null,
            Subjects = subjects,
            ResultCount = resultCount,
            Message = AuditMessages.For(rule.Kind, rule.RequestName, subjects, resultCount, outcome),
            Payload = payload,
        }, criteria);
    }

    private IReadOnlyList<AuditSubject> SafeRequestSubjects(AuditRequestRule rule, TRequest request)
    {
        try
        {
            return rule.RequestSubjects(request);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read the audit subjects of {RequestName}.", rule.RequestName);
            return [];
        }
    }

    /// <summary>
    /// The actor's jurisdiction, agency and user (D19). An agency user's row always carries their active agency; a
    /// caller with no agency (Super, background work) gets neither jurisdiction nor agency, so the row is never shown
    /// to an agency's administrators as jurisdiction-wide.
    /// </summary>
    private (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) Actor()
    {
        var userId = Try(tenant.GetUserId);
        var agencyId = Try(tenant.GetAgencyId);
        var jurisdictionId = agencyId is null ? null : Try(tenant.GetJurisdictionId);
        return (jurisdictionId, agencyId, userId);
    }

    private static Guid? Try(Func<Guid> read)
    {
        try
        {
            var value = read();
            return value == Guid.Empty ? null : value;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Writes the row; true when it was written. A successful read whose row failed is refused instead.</summary>
    private async Task<bool> TryWriteAsync(AuditAccessEntry entry, bool refuseOnFailure)
    {
        try
        {
            // Not the request's token: a user navigating away must not leave the attempt unrecorded.
            using var timeout = new CancellationTokenSource(WriteTimeout);
            await writer.WriteAsync(entry, timeout.Token);
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogCritical(exception,
                "Audit logging failed for {RequestName} ({Outcome}); correlation {CorrelationId}. CJIS AU-5 requires audit staff to be alerted.",
                entry.RequestName, entry.Outcome, entry.CorrelationId);

            if (refuseOnFailure && entry.Outcome == AuditOutcomes.Succeeded)
                throw new AuditUnavailableException(exception);

            return false;
        }
    }

    private static string CoalesceKey(AuditAccessEntry entry, string criteria)
    {
        // Where from too: the same user on two devices, or the API beside a page, is two reads with a row each, even
        // before sign-in issues a session id (PR 4).
        var who = $"{entry.SessionId ?? entry.UserId?.ToString() ?? "system"}@{entry.Source}:{entry.ClientAddress}";
        var what = string.Join('|', entry.Subjects.Select(s => $"{s.RecordType}:{s.RecordId}:{s.RecordNumber}"));
        // The criteria in full, not the row's payload, which is only a length when they are long.
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(criteria + "\n" + what)));
        // The outcome too: a "not found" must never coalesce the successful read that follows it.
        return $"{who}\n{entry.RequestName}\n{entry.AgencyId}\n{entry.Outcome}\n{digest}";
    }

    private static DateTime TruncateToMilliseconds(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}

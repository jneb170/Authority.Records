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
/// <item>a <see cref="AuditKind.Reference"/> request is recorded only when it fails or is refused, unless the agency records
/// every reference read (<c>AuditRecordReferenceReads</c>, CJIS AU-12 b, PR 5d), when a successful reference read is
/// recorded and coalesced as a view is; one that names its record (<c>Subject</c>) and answers null found no such record, and
/// is recorded as not found;</item>
/// <item>a <see cref="AuditKind.Report"/> keeps its parameters and what its response says about the run
/// (<see cref="IAuditReportSummary"/>), counts the records it counted, and names none (roadmap 1.21, D30);</item>
/// <item>a request sent from inside a handler is covered by the outer request's row (D4);</item>
/// <item>a read identical to one the same session wrote seconds ago is coalesced (D18);</item>
/// <item>an open of a record answered "not found" saves, with its row, the check that later decides whether the record was
/// restricted from the user (1.3, D22; #505), so the answer never waits on that decision.</item>
/// </list>
/// </remarks>
public sealed class AuditBehavior<TRequest, TResponse>(
    IAuditWriter writer,
    IAuditOrigin origin,
    ITenantProvider tenant,
    IAuditIdentifierTokenizer tokenizer,
    AuditReadCoalescer coalescer,
    ILogger<AuditBehavior<TRequest, TResponse>>? logger = null,
    IRestrictedRecordAccessLog? restrictedAccess = null,
    IAuditReferenceReads? referenceReads = null)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    /// <summary>How long an audit write may take before the read it records is refused.</summary>
    public static readonly TimeSpan WriteTimeout = AuditWriteLimits.WriteTimeout;

    /// <summary>The most records one row lists: the largest export an agency may allow, so an export is named whole.</summary>
    public const int MaxSubjects = Modules.Records.Domain.Common.ConfigurationKeys.MaxExportMaxRows;

    /// <summary>
    /// The most records a List names (D12): every page of a paged list, and a case queue or the analytics map whole. An
    /// unbounded picker past it is named in part; <c>ResultCount</c> still says how many it showed.
    /// </summary>
    public const int MaxListSubjects = 5_000;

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

        // Who acts, read before the handler runs: a principal revalidated away mid-request must not lose the row its
        // agency or user. The scope carries it to account changes saved in a scope of their own (AccountAuditContext).
        var actor = AuditActor.Of(tenant);
        var scope = new AuditScope(Guid.NewGuid(), origin.Source, origin.ClientAddress, origin.SessionId, actor);
        var occurredOnUtc = TruncateToMilliseconds(DateTime.UtcNow);
        var stopwatch = Stopwatch.StartNew();

        TResponse response;
        using (AuditScope.Enter(scope))
        {
            try
            {
                response = await next(cancellationToken);
                // An open of a restricted record writes its row before the record is handed on, and fails without it (1.3,
                // D22): the failure is this request's, recorded below as any other.
                await RecordRestrictedOpenAsync(rule, request, response, scope, actor);
            }
            catch (Exception exception)
            {
                // A request whose caller left while it ran (its Blazor circuit closed, a tab closed while the page
                // loaded, and the request outlived the host's wait for it, so Blazor disposed the contexts it was
                // reading through) fails with whatever the disposal broke: a disposed object, or a connection closed
                // under its reader. That is the caller leaving, so what
                // would be Failed is Cancelled. A refusal keeps its outcome (a Denied stays Denied), and the row keeps
                // the exception's type and says the caller left. A cancelled token alone proves nothing (the page may
                // have cancelled a superseded search itself); what it cancels throws OperationCanceledException, which
                // is Cancelled anyway.
                var callerLeft = CallerLeft();
                var outcome = RequestExceptionClassifier.Classify(exception);
                if (callerLeft && outcome == AuditOutcomes.Failed)
                    outcome = AuditOutcomes.Cancelled;
                var failed = Build(request, rule, scope, actor, occurredOnUtc, stopwatch.Elapsed, outcome, default, exception, callerLeft);
                if (outcome == AuditOutcomes.NotFound)
                    failed = WithRefusalCheck(failed, rule, request, scope, actor);
                await TryWriteAsync(failed, refuseOnFailure: false);
                throw;
            }
        }

        stopwatch.Stop();
        // A view or print that found nothing, or a search about one record that answers null rather than a list because
        // that record is not there (a name's warrants or protection orders, a vehicle's or an item's cross-references),
        // found nothing too. So did a list of what is on such a record (a name's field contacts), and a reference read that names
        // its record (a field contact's lock): asking after a record one may not see is recorded as opening it would be.
        var succeeded = response is null && (rule.Kind is AuditKind.View or AuditKind.Print or AuditKind.Search or AuditKind.List
                                             || (IsReferenceRead(rule) && rule.Subject is not null))
            ? AuditOutcomes.NotFound
            : AuditOutcomes.Succeeded;

        // An output this request prepared (1.7's output log) is handed over only with its row, so that row is always
        // written, never coalesced, and its failure refuses the request whatever its kind.
        var confirmsOutputs = scope.OutputsToConfirm.Count > 0;
        // A successful reference read is recorded where the agency records every read (AuditRecordReferenceReads, CJIS
        // AU-12 b). A reference command (a lock renewal) is not a read.
        var referenceRead = IsReferenceRead(rule) && succeeded == AuditOutcomes.Succeeded && await ReferenceReadsRecordedAsync(actor.AgencyId);
        // A request that showed a victim's true name behind a pseudonym (roadmap 1.27) is always in the trail.
        if (!ShouldWriteSuccess(rule, scope, succeeded) && !referenceRead && !ShowsRecords(rule, response) && !confirmsOutputs
            && scope.ProtectedShown.Count == 0)
            return response;

        // Read once: the row and the coalescing key both use it, and a summary that throws is logged once.
        var report = SafeReportSummary(rule, response);
        var entry = Build(request, rule, scope, actor, occurredOnUtc, stopwatch.Elapsed, succeeded, response, exception: null, report: report);
        if (succeeded == AuditOutcomes.NotFound)
            entry = WithRefusalCheck(entry, rule, request, scope, actor);

        // A Blazor page load runs its views and lists in prerender and again in the circuit: the second is coalesced
        // (D18), and a report's run the same way (1.21, D30). A search, an export, an administrative read, an audit read
        // and a command (a media blotter prepared as a List, a public statistics table as a Report, D40) are acts of the
        // user's, each recorded: each stores what it prepared.
        var coalesceKey = ((rule.Kind is AuditKind.View or AuditKind.List && !rule.IsCommand) || (rule.Kind == AuditKind.Report && rule.IsQuery)
                           || IsReferenceRead(rule))
                          && !confirmsOutputs
            ? CoalesceKey(entry, ComparableCriteria(rule, request), ReportShown(report))
            : null;
        if (coalesceKey is not null && coalescer.IsRecent(coalesceKey))
            return response;

        bool written;
        try
        {
            written = await TryWriteAsync(entry, refuseOnFailure: rule.IsRead || confirmsOutputs);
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

    /// <summary>
    /// Writes the row for an open of a restricted record (1.3, D22): the records a marked view or a print was about, or
    /// every record an export holds. Throws <see cref="AuditUnavailableException"/> when the row cannot be written, after
    /// releasing what the response holds, so the open fails.
    /// </summary>
    private async Task RecordRestrictedOpenAsync(
        AuditRequestRule rule, TRequest request, TResponse response, AuditScope scope, (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor)
    {
        if (restrictedAccess is null || !rule.OpensRecord || response is null)
            return;

        var opened = new List<AuditSubject>(SafeRequestSubjects(rule, request));
        if (rule.Kind == AuditKind.Export)
        {
            // What an export holds is in its response; a response it cannot be read from fails closed, below.
            try
            {
                opened.AddRange(AuditRequestRule.ResponseSubjects(response, MaxSubjects, itemsToo: true).Subjects);
            }
            catch (Exception exception)
            {
                await DisposeAsync(response);
                throw new AuditUnavailableException(exception);
            }
        }

        try
        {
            await restrictedAccess.RecordOpenedAsync(Attempt(rule, scope, actor), opened, CancellationToken.None);
        }
        catch (Exception)
        {
            await DisposeAsync(response);
            throw;
        }
    }

    /// <summary>
    /// An open of a record its request names (a view, a print, an export by id such as a filing packet) answered "not
    /// found": its "not found" row carries the check that decides, after the answer, whether that record was restricted from
    /// the user, and so whether its refused row is due (D22). The row and the check are saved together. Nothing about the
    /// record is read here, so a hidden restricted record takes no longer to refuse than a number that does not exist
    /// (owner decision 7 on #505). A list export names no record in its request, so it never refuses: what the user may not
    /// see is not in it (D33).
    /// </summary>
    private AuditAccessEntry WithRefusalCheck(
        AuditAccessEntry entry, AuditRequestRule rule, TRequest request, AuditScope scope, (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor)
    {
        if (restrictedAccess is null || !rule.OpensRecord)
            return entry;
        var asked = SafeRequestSubjects(rule, request);
        if (asked.Count == 0)
            return entry;
        // The 1.4 row's time, which the refused row keeps.
        var check = restrictedAccess.RefusalCheck(Attempt(rule, scope, actor), asked, entry.OccurredOnUtc);
        return check is null ? entry : entry with { QueuesRefusalCheck = check };
    }

    private static RestrictedAccessAttempt Attempt(
        AuditRequestRule rule, AuditScope scope, (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor) =>
        new(rule.RequestName, rule.Kind, actor.JurisdictionId, actor.AgencyId, actor.UserId,
            scope.Source, scope.ClientAddress, scope.SessionId, scope.CorrelationId);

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

    private static bool IsReferenceRead(AuditRequestRule rule) => rule.Kind == AuditKind.Reference && !rule.IsCommand;

    /// <summary>
    /// Whether the actor's agency records its successful reference reads. Read after the answer, so the caller's token is
    /// not used: the read has succeeded and must not fail now on a cancelled page. A setting that cannot be read counts as
    /// on, so the read is recorded, or refused if its row cannot be written either (D9), rather than passed unrecorded.
    /// </summary>
    private async ValueTask<bool> ReferenceReadsRecordedAsync(Guid? agencyId)
    {
        if (referenceReads is null || agencyId is not { } agency || agency == Guid.Empty)
            return false;
        try
        {
            return await referenceReads.RecordedForAsync(agency, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Whether agency {AgencyId} records reference reads could not be read; this one is recorded.", agency);
            return true;
        }
    }

    private static bool IsCommand(AuditRequestRule rule) =>
        rule.Kind == AuditKind.Change || (rule.Kind == AuditKind.Admin && !rule.IsQuery);

    /// <summary>
    /// A command whose response shows records besides the one it changed (a property save's cross-references): its
    /// change rows say what changed, not what was shown, so its access row is written too (D5).
    /// </summary>
    private static bool ShowsRecords(AuditRequestRule rule, TResponse response)
    {
        if (!IsCommand(rule))
            return false;
        try
        {
            return AuditRequestRule.ResponseSubjects(response, 1, itemsToo: true).Subjects.Count > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// True when <typeparamref name="TResponse"/> lists records: it implements <see cref="IAuditSubjects"/>, or its items (the
    /// sequence itself, or its <c>Items</c>) implement <see cref="IAuditSubject"/>.
    /// </summary>
    private static readonly bool ResponseListsRecords = ListsRecords(typeof(TResponse));

    private static bool ListsRecords(Type type)
    {
        if (typeof(IAuditSubjects).IsAssignableFrom(type))
            return true;
        var items = AuditRequestRule.ItemsProperty(type)?.PropertyType;
        return ItemsAreRecords(type) || (items is not null && ItemsAreRecords(items));

        static bool ItemsAreRecords(Type sequence) =>
            sequence != typeof(string)
            && (sequence.IsArray ? [sequence.GetElementType()!] : sequence.GetInterfaces().Append(sequence)
                    .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    .Select(i => i.GetGenericArguments()[0]))
                .Any(typeof(IAuditSubject).IsAssignableFrom);
    }

    private static bool ShouldWriteSuccess(AuditRequestRule rule, AuditScope scope, string outcome) => rule.Kind switch
    {
        AuditKind.Reference => false,
        // A change that wrote its own change rows is already in the trail with what changed (D5).
        AuditKind.Change => !scope.ChangeRowsWritten,
        AuditKind.Admin when !rule.IsQuery => !scope.ChangeRowsWritten,
        _ => true,
    } || outcome != AuditOutcomes.Succeeded;

    private AuditAccessEntry Build(
        TRequest request,
        AuditRequestRule rule,
        AuditScope scope,
        (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor,
        DateTime occurredOnUtc,
        TimeSpan elapsed,
        string outcome,
        TResponse? response,
        Exception? exception,
        bool callerLeft = false,
        AuditReportSummary? report = null)
    {
        var subjects = new List<AuditSubject>(SafeRequestSubjects(rule, request));
        var named = new HashSet<AuditSubject>(subjects);
        void Name(IEnumerable<AuditSubject> more, int cap)
        {
            foreach (var subject in more)
            {
                if (subjects.Count >= cap)
                    break;
                if (named.Add(subject))
                    subjects.Add(subject);
            }
        }

        // A refusal that showed the caller records (the name duplicate check's matches) names every one, as a list does: the questions of a
        // whole report (roadmap 4.13, E21) are those of 50 new people and a place at once, more than a page of a search.
        var shown = 0;
        if (exception is IAuditSubjects disclosed)
        {
            var before = subjects.Count;
            Name(disclosed.GetAuditSubjects(), before + MaxListSubjects);
            shown = subjects.Count - before;
        }

        // A change that showed other records (a property save's cross-references) names them as a search would.
        if (exception is null && IsCommand(rule))
        {
            var (showed, _) = AuditRequestRule.ResponseSubjects(response, ListPaging.MaxPageSize, itemsToo: true);
            var before = subjects.Count;
            Name(showed, before + ListPaging.MaxPageSize);
            shown += subjects.Count - before;
        }

        int? resultCount = null;
        // A report names no record (1.21, D30): it counts thousands and shows none. Its row says how many it counted, and
        // keeps what its response says about the run beside its parameters.
        if (exception is not null)
            report = null;
        if (report is not null)
            resultCount = report.RecordsCounted;
        // An administrative read whose answer lists records (the users an administrator manages, classic B1a: its items
        // implement IAuditSubject) names what it showed as a list does, as the administration proxy's row named each user the
        // Users page read. Other administrative reads (roles, settings) list no record and are recorded as before.
        var listsAsAList = rule.Kind == AuditKind.List || (rule.Kind == AuditKind.Admin && rule.IsQuery && ResponseListsRecords);
        if (exception is null && (listsAsAList || rule.Kind is AuditKind.Search or AuditKind.Export or AuditKind.View or AuditKind.Print or AuditKind.AuditRead))
        {
            // D12: a search or an export names every record it returned or holds (up to the largest export an agency may
            // allow). A list names what it showed: a paged list its page, an unpaged one (a case queue, the analytics map)
            // up to MaxListSubjects, with ResultCount saying how many it showed. Unbounded pickers (the incident picker on
            // the arrest and citation pages) stop there, so a routine page load never writes tens of thousands of rows
            // under SQLite's single write lock. A view, or a print (labels asked for by tag, 1.11 PR 7a), names extra records
            // only when its response names them (IAuditSubjects); an audit read only how many.
            var cap = listsAsAList ? MaxListSubjects : MaxSubjects;
            var (returned, count) = AuditRequestRule.ResponseSubjects(
                response, cap, itemsToo: listsAsAList || rule.Kind is AuditKind.Search or AuditKind.Export);
            if (listsAsAList || rule.Kind is AuditKind.Search or AuditKind.AuditRead)
                resultCount = count;
            if (rule.Kind is not AuditKind.AuditRead)
                Name(returned, cap);
            if (rule.Kind == AuditKind.Export)
                resultCount = count ?? subjects.Count;
        }

        // Each pseudonym whose victim's true name the request showed (roadmap 1.27), whatever else the row names: a cap
        // never hides one. The message leaves them out: "Viewed location 10023 and 1 more" would tell a reader of the log who may
        // not know the name that the location holds a protected one.
        // A refusal that showed records shows their names too (a possible duplicate's place is known by one).
        var told = subjects.ToList();
        if (exception is null or IAuditSubjects)
            Name(scope.ProtectedShown, int.MaxValue);

        var (jurisdictionId, agencyId, userId) = actor;
        // A refused or failed search keeps its criteria too, redacted as on success: what was tried matters as much.
        // Bounded on their own, so a refusal's error codes are never cut away with long criteria.
        var kept = rule.KeepsCriteria ? SafeCriteria(rule, request, scope.TypedCriteriaWithheld) : null;
        // A request that failed or was cancelled after its change was saved: its change rows are committed, so its row
        // says so, rather than reading as if nothing happened. The outcome stays what the caller got. A request whose
        // only change row records its own refusal (an over-cap export) saved no change.
        var changesCommitted = exception is not null && scope.ChangeRowsWritten && !scope.OwnRefusalRecorded;
        string payload;
        if (exception is null && rule.Kind == AuditKind.Report)
        {
            payload = ReportPayload(kept, report);
        }
        else if (exception is null)
        {
            payload = kept ?? "{}";
        }
        else
        {
            var described = JsonSerializer.SerializeToNode(RequestExceptionClassifier.Describe(exception))!.AsObject();
            if (callerLeft)
                described["CallerLeft"] = true;
            if (changesCommitted)
                described["ChangesCommitted"] = true;
            if (kept is not null)
                described["Criteria"] = JsonNode.Parse(kept);
            payload = described.ToJsonString();
        }
        // An outside system's row names the connection it called for, a refusal's too, which names no message (roadmap 1G.0,
        // D33): its key's identifier is the session's.
        if (origin.InterfaceConnectionId is { } connectionId)
        {
            var withConnection = JsonNode.Parse(payload)!.AsObject();
            withConnection["ConnectionId"] = connectionId; // as the rows of the systems routes' door have it
            payload = withConnection.ToJsonString();
        }

        return new AuditAccessEntry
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
            // Records the refusal showed are not what the request was about: "Rejected: change (CreateName). Showed …".
            Message = (shown > 0 && AuditMessages.Shown(rule.RequestName, told[^shown..]) is { Length: > 0 } sentence
                    ? AuditMessages.For(rule.Kind, rule.RequestName, told[..^shown], resultCount, outcome, exception) + " " + sentence
                    : AuditMessages.For(rule.Kind, rule.RequestName, told, resultCount, outcome, exception))
                + (changesCommitted ? " " + AuditMessages.ChangesCommitted : ""),
            Payload = payload,
            // Only a request that succeeded handed its outputs over; any other row leaves them Prepared.
            ConfirmsOutputs = exception is null && outcome == AuditOutcomes.Succeeded ? scope.OutputsToConfirm : [],
        };
    }

    /// <summary>
    /// The criteria as the row keeps them; a request they cannot be read from must not lose its row. Read after the handler
    /// ran, so a search that showed a victim's true name behind a pseudonym keeps its typed text as tokens only (D16 of
    /// roadmap 1.14, <see cref="AuditScope.TypedCriteriaWithheld"/>).
    /// </summary>
    private string SafeCriteria(AuditRequestRule rule, TRequest request, bool withholdTypedText)
    {
        try
        {
            return AuditCriteria.Serialize(request, tokenizer, withholdTypedText);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read the audit criteria of {RequestName}.", rule.RequestName);
            return """{"Unreadable":true}""";
        }
    }

    /// <summary>
    /// What two reads are compared by: their criteria in full, with each redacted value as an in-memory keyed digest
    /// rather than "provided", so two searches for different numbers, or different free text, are never one read.
    /// </summary>
    private string ComparableCriteria(AuditRequestRule rule, TRequest request)
    {
        // A reference read keeps no criteria on its row and names no record, so only its values tell two apart (one picklist
        // from another): compared here, never stored.
        if (!rule.KeepsCriteria && !IsReferenceRead(rule))
            return "{}";
        try
        {
            return AuditCriteria.SerializeForComparison(request);
        }
        catch (Exception)
        {
            // Never coalesced, then: a unique key.
            return Guid.NewGuid().ToString();
        }
    }

    /// <summary>What a report's response says about its run; a response it cannot be read from must not lose the row.</summary>
    private AuditReportSummary? SafeReportSummary(AuditRequestRule rule, TResponse? response)
    {
        if (rule.Kind != AuditKind.Report)
            return null;
        try
        {
            return AuditRequestRule.ReportSummary(response);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read the report summary of {RequestName}.", rule.RequestName);
            return null;
        }
    }

    private static readonly JsonSerializerOptions ReportJson = new() { WriteIndented = false };

    /// <summary>
    /// A report's payload: its parameters as <c>Criteria</c>, as a failed request's row keeps them, and its run as
    /// <c>Report</c> (D30), apart so that no parameter's name can collide with the summary's.
    /// </summary>
    private static string ReportPayload(string? kept, AuditReportSummary? report)
    {
        var payload = new JsonObject
        {
            ["Criteria"] = JsonNode.Parse(kept ?? "{}"),
            ["Report"] = report is null ? null : JsonSerializer.SerializeToNode(report, ReportJson),
        };
        return payload.ToJsonString();
    }

    /// <summary>
    /// What a report showed, for telling two runs apart when coalescing: everything in its summary but the as-of time,
    /// which differs on every run. Two runs with the same parameters that counted different figures, or covered another
    /// period (a relative period on either side of midnight), are two rows.
    /// </summary>
    private static string ReportShown(AuditReportSummary? report) =>
        report is null ? string.Empty
        : $"{report.DefinitionKey}|{report.SavedReportId}|{report.DefinitionVersion}|{report.Audience}|{report.From:O}|{report.To:O}|" +
          $"{report.RecordsCounted}|{report.Cells}|{report.CellsSuppressed}";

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

    /// <summary>Whether the origin says the caller has gone; an origin that cannot say is taken to mean it has not.</summary>
    private bool CallerLeft()
    {
        try
        {
            return origin.CallerLeft;
        }
        catch (Exception)
        {
            return false;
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

    private static string CoalesceKey(AuditAccessEntry entry, string criteria, string reportShown)
    {
        // Where from too: the same user on two devices, or the API beside a page, is two reads with a row each, even
        // before sign-in issues a session id (PR 4).
        var who = $"{entry.SessionId ?? entry.UserId?.ToString() ?? "system"}@{entry.Source}:{entry.ClientAddress}";
        // What an outside system asks for and does not find is one read whatever it named and from where: a program that asks
        // by wrong or guessed ids would otherwise add a row with every call (roadmap 1G.0 PR 11).
        if (entry.Source == AuditSources.Interface && entry.Outcome == AuditOutcomes.NotFound)
            return $"{entry.SessionId}@{entry.Source}\n{entry.RequestName}\n{entry.AgencyId}\n{entry.Outcome}";
        var what = string.Join('|', entry.Subjects.Select(s => $"{s.RecordType}:{s.RecordId}:{s.RecordNumber}")) + "\n" + reportShown;
        // The criteria in full, not the row's payload, which is only a length when they are long and "provided" for
        // every redacted value.
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(criteria + "\n" + what)));
        // The outcome too: a "not found" must never coalesce the successful read that follows it.
        return $"{who}\n{entry.RequestName}\n{entry.AgencyId}\n{entry.Outcome}\n{digest}";
    }

    private static DateTime TruncateToMilliseconds(DateTime utc) =>
        new(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}

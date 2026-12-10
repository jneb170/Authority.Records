using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Audit;

/// <summary>One call to an administration service made outside MediatR, as the recorder writes it (D15).</summary>
/// <param name="RequestName">The service and method, e.g. <c>UserManagementService.Update</c>.</param>
/// <param name="IsRead">A read: refused when its row cannot be written (D9), as a MediatR read is.</param>
/// <param name="Arguments">The call's arguments by parameter name, masked by <see cref="AuditCriteria.SerializeArguments"/>.</param>
/// <param name="Subjects">The records the call was about or returned.</param>
/// <param name="ErrorCodes">The codes of a refused result (never its descriptions, which can quote what was typed).</param>
/// <param name="ResultCount">How many records a read returned.</param>
/// <param name="Actor">Who called, read before the call (<see cref="AdminCallAuditRecorder.ReadActor"/>), as the
/// pipeline reads it before the handler: a call that changes the caller's own account must not lose its attribution.</param>
/// <param name="AccountAction">Set for a call about the caller's own account that the account layer did not record (a
/// user's own password change refused before it reached Identity): the row is then an <c>Account</c> row with this
/// action and <paramref name="Message"/>, not an <c>Admin</c> one (PR 4b part 2).</param>
/// <param name="Message">The row's message, in place of the one built from the request name.</param>
/// <param name="IsReference">A read that names no record and returns none (<c>GetAvailableRoles</c>,
/// <c>GetManageableAgencyIds</c>): a <see cref="AuditKind.Reference"/> lookup, recorded only when it is refused or fails
/// (roadmap 1.4 PR 4c, QA's round 10 on #330).</param>
public sealed record AdminCallAudit(
    string RequestName,
    bool IsRead,
    IReadOnlyList<(string Name, object? Value)> Arguments,
    IReadOnlyList<AuditSubject> Subjects,
    string Outcome,
    DateTime OccurredOnUtc,
    TimeSpan Elapsed,
    IReadOnlyList<string>? ErrorCodes = null,
    int? ResultCount = null,
    Exception? Exception = null,
    (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId)? Actor = null,
    string? AccountAction = null,
    string? Message = null,
    Guid? CorrelationId = null,
    bool IsReference = false);

/// <summary>
/// Writes the <see cref="AuditKind.Admin"/> row for a call to an administration service that reads and writes
/// <c>AuthDbContext</c> without MediatR (roadmap 1.4, D15; CJIS AU-2 c (4)): the user, agency and jurisdiction
/// management services, wrapped by a recording proxy in the UI host. Every call is recorded, reads and refusals
/// included, attributed like any access row (D19).
/// </summary>
/// <remarks>
/// <para>
/// A read whose row cannot be written is refused with <see cref="AuditUnavailableException"/>, as a MediatR read is
/// (D9). A change, a refusal or a failure whose row cannot be written is logged and the call's result stands.
/// </para>
/// <para>
/// A page load reads twice, in prerender and again in the circuit (roadmap 1.4 PR 4c, QA's round 10 on #330: opening
/// <c>/admin/users</c> wrote four rows, twice). So a read that answered (found or not) is coalesced with an identical
/// one the same session made from the same place within <see cref="AuditReadCoalescer.Window"/> (D18), and a lookup that names no
/// record (<see cref="AdminCallAudit.IsReference"/>) is a <see cref="AuditKind.Reference"/> read, recorded only when it
/// is refused or fails. A change, a refusal and a failure are each always one row of their own.
/// </para>
/// </remarks>
public sealed class AdminCallAuditRecorder(
    IAuditWriter writer,
    IAuditOrigin origin,
    ITenantProvider tenant,
    IAuditIdentifierTokenizer tokenizer,
    AuditReadCoalescer coalescer,
    ILogger<AdminCallAuditRecorder> logger)
{
    private static readonly AsyncLocal<bool> ReadingAuditLog = new();

    /// <summary>True inside a MediatR request, whose own row already covers what it calls (D4).</summary>
    public static bool InsideRequest => AuditScope.Current is not null;

    /// <summary>
    /// For the audit log viewer: the reads made while it loads (its user and jurisdiction lists) are recorded as
    /// <see cref="AuditKind.AuditRead"/>, not <see cref="AuditKind.Admin"/>. A change made inside the scope stays an
    /// Admin row, so the scope can never hide an administrator's act. An Admin row would be visible to every
    /// <c>audit.read</c> holder, and would show when someone opened the log, which AuditRead rows are hidden to prevent
    /// (D20, AU-9(4)).
    /// </summary>
    public static IDisposable RecordAsAuditRead()
    {
        var previous = ReadingAuditLog.Value;
        ReadingAuditLog.Value = true;
        return new Restore(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => ReadingAuditLog.Value = previous;
    }

    /// <summary>The caller's jurisdiction, agency and user (D19), to read before the call.</summary>
    public (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) ReadActor() => AuditActor.Of(tenant);

    /// <summary>
    /// Makes the caller's actor and origin, read here in the caller's scope, those of every account change the call
    /// saves (<see cref="AccountAuditContext"/>), under the call's own correlation id.
    /// </summary>
    public IDisposable BeginCaller((Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor, Guid correlationId) =>
        AccountAuditContext.Begin(new AccountAuditContext.Caller(actor, origin.Source, origin.ClientAddress, origin.SessionId, correlationId));

    public async Task RecordAsync(AdminCallAudit call)
    {
        var kind = KindOf(call);
        var succeeded = call.Outcome == AuditOutcomes.Succeeded && call.Exception is null;

        // A lookup that names no record holds nothing to audit when it succeeds, as a MediatR Reference request does.
        if (kind == AuditKind.Reference && succeeded)
            return;

        AuditAccessEntry entry;
        try
        {
            entry = Build(call);
        }
        catch (Exception exception)
        {
            // A row that cannot be built is a row that cannot be written: the same rule applies.
            entry = Fallback(call);
            logger.LogWarning(exception, "Could not build the audit row for {RequestName}.", call.RequestName);
        }

        // Only an administrative read that answered is coalesced (D18), found or not, as a view is: never a change, a
        // refusal or a failure, nor a read of the audit log, which D18 never coalesces. The outcome is in the key.
        var answered = call.Exception is null && call.Outcome is AuditOutcomes.Succeeded or AuditOutcomes.NotFound;
        var coalesceKey = kind == AuditKind.Admin && call.IsRead && answered && call.AccountAction is null
            ? CoalesceKey(call, entry)
            : null;
        if (coalesceKey is not null && coalescer.IsRecent(coalesceKey))
            return;

        try
        {
            // The behavior's bound, never a caller's token: a page navigated away from does not skip its row.
            using var timeout = new CancellationTokenSource(AuditWriteLimits.WriteTimeout);
            await writer.WriteAsync(entry, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "Audit logging failed for {RequestName} ({Outcome}). CJIS AU-5 requires audit staff to be alerted.",
                entry.RequestName, entry.Outcome);
            if (call.IsRead && succeeded)
                throw new AuditUnavailableException(exception);
            return;
        }

        // Remembered only once written, so a failed write never lets an identical read through unrecorded.
        if (coalesceKey is not null)
            coalescer.Remember(coalesceKey);
    }

    /// <summary>
    /// What two reads are compared by: who and from where, the call, the agency and outcome, the records the row names,
    /// and every argument in full as an in-memory keyed digest (never "provided"), as the pipeline compares requests.
    /// A call whose arguments cannot be compared is never coalesced.
    /// </summary>
    private static string? CoalesceKey(AdminCallAudit call, AuditAccessEntry entry)
    {
        string arguments;
        try
        {
            arguments = AuditCriteria.SerializeArgumentsForComparison(call.Arguments);
        }
        catch (Exception)
        {
            return null;
        }

        var who = $"{entry.SessionId ?? entry.UserId?.ToString() ?? "system"}@{entry.Source}:{entry.ClientAddress}";
        var what = string.Join('|', entry.Subjects.Select(s => $"{s.RecordType}:{s.RecordId}:{s.RecordNumber}"));
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(arguments + "\n" + what + "\n" + entry.ResultCount)));
        return $"admin-call\n{who}\n{entry.RequestName}\n{entry.AgencyId}\n{entry.Outcome}\n{digest}";
    }

    /// <summary>
    /// A read inside <see cref="RecordAsAuditRead"/> is part of reading the audit log; a change never is. Otherwise a
    /// lookup that names no record is a Reference read, and anything else an Admin call.
    /// </summary>
    private static AuditKind KindOf(AdminCallAudit call) =>
        ReadingAuditLog.Value && call.IsRead ? AuditKind.AuditRead
        : call.IsRead && call.IsReference ? AuditKind.Reference
        : AuditKind.Admin;

    private AuditAccessEntry Build(AdminCallAudit call)
    {
        var criteria = AuditCriteria.SerializeArguments(call.Arguments, tokenizer);
        string payload;
        if (call.Exception is not null)
        {
            var described = JsonSerializer.SerializeToNode(RequestExceptionClassifier.Describe(call.Exception))!.AsObject();
            described["Criteria"] = JsonNode.Parse(criteria);
            payload = described.ToJsonString();
        }
        else if (call.ErrorCodes is { Count: > 0 } codes)
        {
            payload = new JsonObject
            {
                ["Errors"] = new JsonArray(codes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
                ["Criteria"] = JsonNode.Parse(criteria),
            }.ToJsonString();
        }
        else
        {
            payload = criteria;
        }

        return Entry(call, payload, call.Message ?? AuditMessages.For(KindOf(call), call.RequestName, call.Subjects, call.ResultCount, call.Outcome, call.Exception));
    }

    private AuditAccessEntry Fallback(AdminCallAudit call) =>
        Entry(call with { Subjects = [] }, """{"Unreadable":true}""",
            call.Message ?? AuditMessages.For(KindOf(call), call.RequestName, [], null, call.Outcome, call.Exception));

    private AuditAccessEntry Entry(AdminCallAudit call, string payload, string message)
    {
        var (jurisdictionId, agencyId, userId) = call.Actor ?? AuditActor.Of(tenant);
        return new AuditAccessEntry
        {
            Category = call.AccountAction is null ? AuditCategories.Of(KindOf(call)) : AuditCategories.Account,
            ActionType = call.AccountAction ?? KindOf(call).ToString(),
            EventType = call.RequestName,
            RequestName = call.RequestName,
            Outcome = call.Outcome,
            Severity = call.Outcome is AuditOutcomes.Succeeded or AuditOutcomes.NotFound or AuditOutcomes.Cancelled ? "Information" : "Warning",
            OccurredOnUtc = new DateTime(call.OccurredOnUtc.Ticks - call.OccurredOnUtc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = origin.Source,
            ClientAddress = origin.ClientAddress,
            SessionId = origin.SessionId,
            CorrelationId = call.CorrelationId ?? Guid.NewGuid(),
            DurationMs = (int)Math.Min(int.MaxValue, call.Elapsed.TotalMilliseconds),
            Subjects = call.Subjects,
            ResultCount = call.ResultCount,
            Message = message,
            Payload = payload,
        };
    }
}

using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// The short sentence on an access row: "Viewed incident 10023.", "Searched names: 12 results.", "Refused: view incident
/// 10023." It never quotes criteria, which may hold identifiers; they are in the row's redacted payload.
/// </summary>
public static class AuditMessages
{
    /// <summary>Added to the row of a request that failed or was cancelled after its change was saved.</summary>
    public const string ChangesCommitted = "Its change had already been saved.";

    private const string ReceivedFromASystem = nameof(Interfaces.Systems.ReceiveInterfaceMessageCommand);

    /// <param name="exception">
    /// What refused the request, when one did: a session locked for inactivity, and a privileged function whose password was not
    /// confirmed, are said so, not "no permission" (roadmap 1.5 PR 3a and 7b).
    /// </param>
    public static string For(
        AuditKind kind, string requestName, IReadOnlyList<AuditSubject> subjects, int? resultCount, string outcome, Exception? exception = null)
    {
        var what = Describe(kind, requestName, subjects, resultCount);
        return outcome switch
        {
            AuditOutcomes.Succeeded => what + ".",
            AuditOutcomes.Denied when exception is Exceptions.SessionLockedException => $"Refused (session locked): {Lower(what)}.",
            AuditOutcomes.Denied when exception is Exceptions.SessionEndedException => $"Refused (session ended): {Lower(what)}.",
            AuditOutcomes.Denied when exception is Exceptions.ReauthenticationRequiredException =>
                $"Refused (password not confirmed): {Lower(what)}.",
            AuditOutcomes.Denied => $"Refused (no permission): {Lower(what)}.",
            AuditOutcomes.NotFound => $"Not found: {Lower(what)}.",
            AuditOutcomes.Rejected => $"Rejected: {Lower(what)}.",
            AuditOutcomes.Conflict => $"Conflict (changed by someone else): {Lower(what)}.",
            AuditOutcomes.Cancelled => $"Cancelled: {Lower(what)}.",
            _ => $"Failed: {Lower(what)}.",
        };
    }

    /// <summary>How the sentence of <see cref="Shown"/> begins, and no other: the audit log tells by it a row that names what it showed.</summary>
    internal const string Showed = "Showed ";

    /// <summary>"Showed name 1001 and 2 more." for records a refusal showed the caller (the name duplicate check).</summary>
    /// <param name="requestName">
    /// An outside system's message is shown to nobody: the row that says it was received names it, and that is all (1G.0 PR 11).
    /// </param>
    public static string Shown(string requestName, IReadOnlyList<AuditSubject> subjects) =>
        subjects.Count == 0 || requestName == ReceivedFromASystem ? string.Empty
        : $"{Showed}{Name(subjects[0])}{(subjects.Count > 1 ? $" and {subjects.Count - 1} more" : "")}.";

    private static string Describe(AuditKind kind, string requestName, IReadOnlyList<AuditSubject> subjects, int? resultCount)
    {
        var subject = subjects.Count > 0 ? Name(subjects[0]) : null;
        var more = subjects.Count > 1 ? $" and {subjects.Count - 1} more" : "";
        var count = resultCount is { } n ? $": {n} result{(n == 1 ? "" : "s")}" : "";
        var request = Humanize(requestName);

        return kind switch
        {
            AuditKind.View => subject is null ? $"Viewed ({request})" : $"Viewed {subject}{more} ({request})",
            AuditKind.Search => $"Searched ({request}){count}",
            AuditKind.List => $"Listed ({request}){count}",
            AuditKind.Print => subject is null ? $"Printed ({request})" : $"Printed {subject} ({request})",
            AuditKind.Export => $"Exported {resultCount ?? subjects.Count} record{((resultCount ?? subjects.Count) == 1 ? "" : "s")} ({request})",
            // The integrity requests (roadmap 1.4 PR 5e) say what they did: neither reads the log's entries, and a verification
            // or an acknowledgement is not a change of how the log is kept.
            AuditKind.AuditRead when requestName is "GetAuditStatusQuery" or "GetSuperAuditStatusQuery" =>
                $"Read the audit log's integrity status ({request})",
            AuditKind.AuditRead when requestName == "VerifyAuditIntegrityCommand" => $"Verified the audit log's integrity ({request})",
            AuditKind.AuditRead when requestName is "AcknowledgeAuditAlertCommand" or "AcknowledgeSuperAuditAlertCommand" =>
                $"Acknowledged an audit alert ({request})",
            // A command of the audit log (its settings, roadmap 1.4 PR 5c) changes how the log is kept: not a read (AU-2 c (5)).
            AuditKind.AuditRead when requestName.EndsWith("Command", StringComparison.Ordinal) => $"Managed the audit log ({request})",
            AuditKind.AuditRead => $"Read the audit log ({request}){count}",
            AuditKind.Admin => subject is null ? $"Administration ({request})" : $"Administration of {subject} ({request})",
            AuditKind.Reference => $"Reference lookup ({request})",
            AuditKind.Report => $"Ran a report ({request}){(resultCount is { } counted ? $": {counted} record{(counted == 1 ? "" : "s")} counted" : "")}",
            _ when requestName == ReceivedFromASystem => $"Received a message from an outside system ({request})",
            _ => subject is null ? $"Change ({request})" : $"Change to {subject}{more} ({request})",
        };
    }

    private static string Name(AuditSubject subject) =>
        subject.RecordNumber is { } number
            ? $"{RestrictableRecordTypes.Noun(subject.RecordType)} {number}"
            : RestrictableRecordTypes.Noun(subject.RecordType);

    private static string Humanize(string requestName)
    {
        foreach (var suffix in new[] { "Query", "Command" })
        {
            if (requestName.EndsWith(suffix, StringComparison.Ordinal) && requestName.Length > suffix.Length)
                return requestName[..^suffix.Length];
        }
        return requestName;
    }

    private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
}

namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// The <c>Category</c> of an audit row: <see cref="Change"/> for a row written from a domain event, an access kind
/// (<see cref="AuditKind"/>) for an access row, or one of the others. An access row for an <see cref="AuditKind.Change"/>
/// request (refused, failed, or one that recorded nothing) is <see cref="Command"/>, never <see cref="Change"/>: a change
/// row records a change that happened, and a refusal must not read as one.
/// </summary>
public static class AuditCategories
{
    public const string Change = "Change";
    public const string Command = "Command";
    public const string Authentication = "Authentication";
    public const string Account = "Account";
    public const string Integrity = "Integrity";

    /// <summary>A read of the audit log itself (<see cref="AuditKind.AuditRead"/>).</summary>
    public const string AuditRead = nameof(AuditKind.AuditRead);

    public static string Of(AuditKind kind) => kind == AuditKind.Change ? Command : kind.ToString();
}

/// <summary>The <c>Outcome</c> of an audited attempt (CJIS AU-3: the outcome of the event).</summary>
public static class AuditOutcomes
{
    public const string Succeeded = "Succeeded";
    public const string Denied = "Denied";
    public const string Rejected = "Rejected";
    public const string NotFound = "NotFound";
    public const string Conflict = "Conflict";
    public const string Cancelled = "Cancelled";
    public const string Failed = "Failed";
}

/// <summary>Where a request came from (CJIS AU-3: the source of the event).</summary>
public static class AuditSources
{
    public const string Web = "Web";
    public const string Api = "Api";
    public const string System = "System";
}

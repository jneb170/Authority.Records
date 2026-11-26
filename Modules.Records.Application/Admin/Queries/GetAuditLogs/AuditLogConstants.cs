namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

public static class AuditLogSeverities
{
    public const string Information = "Information";
    public const string Warning = "Warning";
}

public static class AuditLogSortFields
{
    public const string OccurredOnUtc = "OccurredOnUtc";
    public const string Severity = "Severity";
    public const string RecordType = "RecordType";
    public const string ActionType = "ActionType";
    public const string EventType = "EventType";
}

/// <summary>
/// Which rows the audit search shows by category (roadmap 1.4): the changes to records, the access rows (views,
/// searches, prints, refusals, ...), or all. Null is all.
/// </summary>
public static class AuditLogCategoryFilters
{
    public const string Changes = "Change";
    public const string Access = "Access";
}

public static class AuditLogScopes
{
    public const string All = "All";
    public const string Jurisdiction = "Jurisdiction";
    public const string System = "System";
}

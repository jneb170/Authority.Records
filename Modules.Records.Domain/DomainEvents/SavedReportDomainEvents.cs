using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.DomainEvents;

// The custom report builder's saved reports and code groups (roadmap 1.28, D25, D26, D31). Each change is an event, which
// AppDbContext writes as the change's audit row: the message names the report or group, never a record, since a definition
// holds no criminal justice information. The payload keeps the definition or the codes as saved, so the trail says what
// each version of a report counted. The name is typed text (D25), so it is ReportName or GroupName, which the audit row
// scrubs as it scrubs a reason. None has a handler.

/// <summary>A saved report was created, or its name, description or definition changed.</summary>
/// <param name="Created">True for the first save (a new report, or a "Save as" copy).</param>
public sealed record SavedReportSavedDomainEvent(
    Guid SavedReportId, Guid AgencyId, string ReportName, SavedReportDefinition Definition, bool Created) : DomainEvent;

/// <summary>Who a saved report is shared with changed (D25).</summary>
public sealed record SavedReportSharedDomainEvent(
    Guid SavedReportId, Guid AgencyId, string ReportName, string Sharing, IReadOnlyList<Guid> UnitIds, bool ByOwner) : DomainEvent;

/// <summary>A saved report was deleted (soft: it no longer runs).</summary>
public sealed record SavedReportDeletedDomainEvent(Guid SavedReportId, Guid AgencyId, string ReportName, bool ByOwner) : DomainEvent;

/// <summary>An agency code group was created, or its name or codes changed (D26).</summary>
public sealed record ReportCodeGroupSavedDomainEvent(
    Guid CodeGroupId, Guid AgencyId, string GroupName, string Kind, IReadOnlyList<string> Codes, bool Created) : DomainEvent;

/// <summary>Who a code group is shared with changed.</summary>
public sealed record ReportCodeGroupSharedDomainEvent(
    Guid CodeGroupId, Guid AgencyId, string GroupName, string Sharing, IReadOnlyList<Guid> UnitIds, bool ByOwner) : DomainEvent;

/// <summary>A code group was deleted (soft).</summary>
public sealed record ReportCodeGroupDeletedDomainEvent(Guid CodeGroupId, Guid AgencyId, string GroupName, bool ByOwner) : DomainEvent;

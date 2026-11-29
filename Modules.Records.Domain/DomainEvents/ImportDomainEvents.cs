namespace Modules.Records.Domain.DomainEvents;

// Legacy import (roadmap 3.2). These events carry ids, the names of projects, tables and files, counts and hashes.
// None carries a value from a staged row: staging holds criminal justice information as text, and an event is
// written to the outbox and the audit trail.

/// <summary>An import project was created for a legacy system.</summary>
public sealed record ImportProjectCreatedDomainEvent(Guid ProjectId, string Name, string LegacySystem) : DomainEvent;

/// <summary>An import project's name or notes changed.</summary>
public sealed record ImportProjectUpdatedDomainEvent(Guid ProjectId, string Name) : DomainEvent;

/// <summary>The exclusion rules of one source table were replaced. Says how many rules, not what they match.</summary>
public sealed record ImportExclusionRulesChangedDomainEvent(Guid ProjectId, string SourceTable, int RuleCount) : DomainEvent;

/// <summary>An extract was started: what was read from the legacy system at one time.</summary>
public sealed record ImportExtractCreatedDomainEvent(Guid ExtractId, Guid ProjectId, string Label, DateTime AsOfUtc) : DomainEvent;

/// <summary>An extract's last file is in.</summary>
public sealed record ImportExtractCompletedDomainEvent(Guid ExtractId, Guid ProjectId, string Label, int TableCount) : DomainEvent;

/// <summary>A completed extract was opened again.</summary>
public sealed record ImportExtractReopenedDomainEvent(Guid ExtractId, Guid ProjectId, string Label) : DomainEvent;

/// <summary>An extract file was staged in full.</summary>
public sealed record ImportFileStagedDomainEvent(
    Guid FileId,
    Guid ProjectId,
    string SourceTable,
    string FileName,
    string Sha256,
    long SizeBytes,
    long RowCount,
    long ExcludedRowCount,
    long MalformedRowCount) : DomainEvent;

/// <summary>An extract file could not be read. <paramref name="FailureCode"/> is the reader's code, never file content.</summary>
public sealed record ImportFileStagingFailedDomainEvent(
    Guid FileId, Guid ProjectId, string SourceTable, string FileName, string? FailureCode) : DomainEvent;

/// <summary>A file was removed from its project and its staged rows deleted.</summary>
public sealed record ImportFileRemovedDomainEvent(Guid FileId, Guid ProjectId, string SourceTable, string FileName) : DomainEvent;

/// <summary>Staged rows of a file were emptied after staging: by an exclusion rule added later, or by hand.</summary>
/// <param name="ReasonCode">One of the fixed exclusion reasons, never text someone typed.</param>
public sealed record ImportStagedRowsEmptiedDomainEvent(
    Guid FileId, Guid ProjectId, string SourceTable, long Count, string ReasonCode) : DomainEvent;

using Modules.Records.Domain.Warrants;

namespace Modules.Records.Domain.DomainEvents;

// Warrant events (roadmap 1.16) carry ids, enum values and changed field names only. Names, numbers as written, notes
// and the seal's reason stay in the warrant's tables and out of the outbox and audit payloads.

/// <summary>A warrant was entered.</summary>
public sealed record WarrantCreatedDomainEvent(Guid WarrantId, Guid AgencyId, Guid ChangedByUserId) : DomainEvent;

/// <summary>The warrant's facts, charges or cautions changed; <see cref="ChangedFields"/> names which.</summary>
public sealed record WarrantDetailsUpdatedDomainEvent(Guid WarrantId, IReadOnlyList<string> ChangedFields, Guid ChangedByUserId) : DomainEvent;

/// <summary>
/// The incident, citation or case the warrant came from changed (D14): which links, never the records' ids, which would
/// tie a sealed warrant to its case in the audit trail of a reader who may not see it (D21).
/// </summary>
public sealed record WarrantLinksChangedDomainEvent(Guid WarrantId, IReadOnlyList<string> ChangedLinks, Guid ChangedByUserId) : DomainEvent;

/// <summary>The warrant was sealed (D21). The reason stays on the warrant.</summary>
public sealed record WarrantSealedDomainEvent(Guid WarrantId, Guid ChangedByUserId) : DomainEvent;

/// <summary>The warrant was unsealed (D21).</summary>
public sealed record WarrantUnsealedDomainEvent(Guid WarrantId, Guid ChangedByUserId) : DomainEvent;

/// <summary>
/// A name merge, unmerge or relink moved the subject to another name (D27): <paramref name="MergeId"/> for a merge or an
/// unmerge, and for a relink the two names and its reason (typed text, scrubbed in the audit row as every reason is).
/// For a sealed warrant it carries none of them, so the trail does not tie the warrant to a person for a reader who may
/// not see it (D21).
/// </summary>
public sealed record WarrantSubjectMovedDomainEvent(
    Guid WarrantId, Guid? MergeId, Guid ChangedByUserId,
    Guid? FromNameId = null,
    Guid? ToNameId = null,
    string? Reason = null) : DomainEvent;

/// <summary>A warrant entered in error was deleted (D25). The reason stays on the warrant.</summary>
public sealed record WarrantSoftDeletedDomainEvent(Guid WarrantId, Guid DeletedByUserId) : DomainEvent;

public sealed record WarrantRestoredDomainEvent(Guid WarrantId, Guid RestoredByUserId) : DomainEvent;

/// <summary>
/// An entry of the warrant's history was recorded or withdrawn (PR 3). It carries the entry's coded facts, never its
/// text, so the audit trail can tell a recall from a cancellation: <see cref="Outcome"/> is the closing kind, the service
/// method, the confirmation's or validation's outcome or the state file entry's kind; <see cref="Qualifier"/> is the
/// cancellation's reason, whom a confirmation was made with or whom a validation contacted (enum names both). The ids of
/// the arrest that served it and of the warrant that supersedes it are left out when the warrant is sealed (D21), as every
/// warrant event leaves out what ties a sealed warrant to a person or case. A withdrawal carries the kind and id only.
/// </summary>
public sealed record WarrantHistoryRecordedDomainEvent(
    Guid WarrantId, WarrantHistoryKind Kind, Guid EntryId, WarrantHistoryAction Action, Guid ChangedByUserId,
    string? Outcome = null,
    string? Qualifier = null,
    bool LateRecall = false,
    Guid? ArrestId = null,
    Guid? SupersededByWarrantId = null,
    Guid? AttemptResultId = null) : DomainEvent;

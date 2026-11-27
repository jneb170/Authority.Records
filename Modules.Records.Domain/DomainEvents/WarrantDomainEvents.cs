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
/// unmerge. It names neither person nor the relink's reason (the relink request's own audit row records that), so the
/// audit trail never ties a sealed warrant to a person for a reader who may not see it (D21).
/// </summary>
public sealed record WarrantSubjectMovedDomainEvent(Guid WarrantId, Guid? MergeId, Guid ChangedByUserId) : DomainEvent;

/// <summary>A warrant entered in error was deleted (D25). The reason stays on the warrant.</summary>
public sealed record WarrantSoftDeletedDomainEvent(Guid WarrantId, Guid DeletedByUserId) : DomainEvent;

public sealed record WarrantRestoredDomainEvent(Guid WarrantId, Guid RestoredByUserId) : DomainEvent;

/// <summary>
/// An entry of the warrant's history was recorded or withdrawn (PR 3): its kind and id only, never its text, so the audit
/// trail reads "Warrant service recorded."
/// </summary>
public sealed record WarrantHistoryRecordedDomainEvent(
    Guid WarrantId, WarrantHistoryKind Kind, Guid EntryId, WarrantHistoryAction Action, Guid ChangedByUserId) : DomainEvent;

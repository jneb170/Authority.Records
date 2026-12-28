using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Queries.GetMyLocks;

/// <summary>The record locks the signed-in user holds (<see cref="GetMyLocksQuery"/>), the oldest lock first.</summary>
public sealed record MyLocksDto(IReadOnlyList<MyLockDto> Locks) : IAuditSubjects
{
    /// <summary>Every record the answer shows, for its audit row (roadmap 1.4): no more, no fewer.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Locks.Select(l => l.GetAuditSubject());
}

/// <summary>One record the user holds a lock on.</summary>
/// <param name="RecordType">"Incident", "Arrest", "Citation", "Name", "Location", "Narrative", "PropertyItem", "Vehicle", "ProtectionOrder", "Warrant" or "FieldContact".</param>
/// <param name="Identifier">The record's number as the agency writes it, else "#" and its record number; a name's "Last, First"; a location's address; a narrative's title; a warrant's number; a protection order's court case number.</param>
/// <param name="Description">An incident's or citation's description; null for other types.</param>
/// <param name="Status">The record's status, as in the user's recent work; null for types that keep none (a protection order's standing is derived, not stored).</param>
/// <param name="LockedAtUtc">When the user took the lock or last renewed it (working on the record renews it; the time it was first taken is not kept).</param>
/// <param name="ExpiresAtUtc">When the lock lapses unless the user keeps working on the record.</param>
public sealed record MyLockDto(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Identifier,
    string? Description,
    string? Status,
    DateTime LockedAtUtc,
    DateTime ExpiresAtUtc) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.FromOwnerType(RecordType), RecordId, RecordNumber);
}

using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// A file on a record (roadmap 1.8, D4) as a list or its details show it: its reference ("INC-A3"), its label, what its bytes
/// are, who added it and, for a holder of <c>records.delete</c> shown removed ones, who removed it and why. The file itself is
/// never in it, and the original file name is for the people who may see the record (D22: never in an event or a row).
/// </summary>
/// <param name="Version">The attachment's version, to send back with a change to its details; a change over a newer one is refused.</param>
public sealed record AttachmentDto(
    Guid Id,
    string OwnerType,
    Guid OwnerId,
    int Sequence,
    string Reference,
    string? TypeCode,
    string Title,
    string? Description,
    string OriginalFileName,
    string FileKind,
    string ContentType,
    long SizeBytes,
    string Sha256,
    DateTime? TakenAtUtc,
    string ScanStatus,
    Guid AddedByUserId,
    string? AddedByName,
    DateTime AddedAtUtc,
    bool IsRemoved,
    DateTime? RemovedAtUtc,
    Guid? RemovedByUserId,
    string? RemovedByName,
    string? RemovedReason,
    long Version) : IAuditSubject
{
    /// <summary>The attachment, for the audit row of the list that showed it (roadmap 1.8, D21).</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Attachment, Id);

    internal static AttachmentDto From(Attachment a, IReadOnlyDictionary<Guid, string> names) => new(
        a.Id,
        a.OwnerType,
        a.OwnerId,
        a.Sequence,
        a.Reference,
        a.TypeCode,
        a.Title,
        a.Description,
        a.OriginalFileName,
        a.FileKind,
        a.ContentType,
        a.SizeBytes,
        a.Sha256,
        a.TakenAtUtc,
        a.ScanStatus,
        a.CreatedBy,
        names.GetValueOrDefault(a.CreatedBy),
        a.CreatedAt,
        a.IsRemoved,
        a.RemovedAtUtc,
        a.RemovedByUserId,
        a.RemovedByUserId is { } removedBy ? names.GetValueOrDefault(removedBy) : null,
        a.RemovedReason,
        a.Version);
}

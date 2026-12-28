using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// A file on a record (roadmap 1.8, D4) as a list or its details show it: its reference ("INC-A3"), its label, what its bytes
/// are, who added it and, for a holder of <c>records.delete</c> shown removed ones, who removed it and why. The file itself is
/// never in it, and the original file name is for the people who may see the record (D22: never in an event or a row).
/// </summary>
/// <remarks>
/// A file withheld from the caller because it may name or show a protected victim (D12, <see cref="Withheld"/>) is listed with
/// its reference, type, the date it was added and whether it is removed only: every other value is null (its title,
/// description, file name, size, hash, who added, removed or cleared it, and why, and the reference it had before a merge), and
/// <see cref="Version"/> is 0, since the caller may not change it.
/// </remarks>
/// <param name="Version">The attachment's version, to send back with a change to its details; a change over a newer one is refused.</param>
/// <param name="Withheld">The file may name or show a protected victim and the caller may not see it (roadmap 1.8, D12).</param>
/// <param name="MayNameProtectedVictim">
/// The caller sees the file, but a user without <c>records.pseudonym</c> would not: a victim pseudonym is in force on its report,
/// or its name stands for a protected victim, and no clearance stands (D12, D13). A screen marks it, and offers a holder the
/// clearing on an incident's or a case's file.
/// </param>
/// <param name="ClearedAtUtc">When a holder of <c>records.pseudonym</c> cleared the file (D13); it counts only while no pseudonym was recorded after it.</param>
/// <param name="PreviousReference">
/// The reference the file had before a name merge, or its undoing, moved it (D35), for a caller holding
/// <c>records.pseudonym</c> agency-wide only (<c>AttachmentWithholding.MaySeePreviousReferences</c>): null for everyone else,
/// moved or not, since on a name it can tell of files left out.
/// </param>
/// <param name="PseudonymsRecordedUpToUtc">
/// On an incident's or a case's file marked <see cref="MayNameProtectedVictim"/>: when the latest pseudonym in force on its
/// report was recorded. A clearance sends it back, and is refused if one was recorded since (D13).
/// </param>
public sealed record AttachmentDto(
    Guid Id,
    string OwnerType,
    Guid OwnerId,
    int Sequence,
    string Reference,
    string? TypeCode,
    string? Title,
    string? Description,
    string? OriginalFileName,
    string? FileKind,
    string? ContentType,
    long? SizeBytes,
    string? Sha256,
    DateTime? TakenAtUtc,
    string? ScanStatus,
    Guid? AddedByUserId,
    string? AddedByName,
    DateTime AddedAtUtc,
    bool IsRemoved,
    DateTime? RemovedAtUtc,
    Guid? RemovedByUserId,
    string? RemovedByName,
    string? RemovedReason,
    long Version,
    bool Withheld = false,
    bool MayNameProtectedVictim = false,
    DateTime? ClearedAtUtc = null,
    Guid? ClearedByUserId = null,
    string? ClearedByName = null,
    string? PreviousReference = null,
    DateTime? PseudonymsRecordedUpToUtc = null) : IAuditSubject
{
    /// <summary>The attachment, for the audit row of the list that showed it (roadmap 1.8, D21), a withheld one included.</summary>
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Attachment, Id);

    internal static AttachmentDto From(
        Attachment a, IReadOnlyDictionary<Guid, string> names, bool mayNameProtectedVictim, DateTime? pseudonymsRecordedUpToUtc,
        bool showPreviousReference) => new(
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
        a.Version,
        Withheld: false,
        mayNameProtectedVictim,
        a.ClearedOfProtectedNamesAtUtc,
        a.ClearedOfProtectedNamesByUserId,
        a.ClearedOfProtectedNamesByUserId is { } clearedBy ? names.GetValueOrDefault(clearedBy) : null,
        showPreviousReference ? a.PreviousReference : null,
        pseudonymsRecordedUpToUtc);

    /// <summary>
    /// What a caller from whom the file is withheld sees of it (D12): its sequence, type and date, "Withheld: may name a
    /// protected victim" on the screen, never its title, description, file name or size.
    /// </summary>
    internal static AttachmentDto WithheldFrom(Attachment a) => new(
        a.Id,
        a.OwnerType,
        a.OwnerId,
        a.Sequence,
        a.Reference,
        a.TypeCode,
        Title: null,
        Description: null,
        OriginalFileName: null,
        FileKind: null,
        ContentType: null,
        SizeBytes: null,
        Sha256: null,
        TakenAtUtc: null,
        ScanStatus: null,
        AddedByUserId: null,
        AddedByName: null,
        a.CreatedAt,
        a.IsRemoved,
        RemovedAtUtc: null,
        RemovedByUserId: null,
        RemovedByName: null,
        RemovedReason: null,
        Version: 0,
        Withheld: true);
}

/// <summary>
/// The files on a record, in sequence order (roadmap 1.8, "Reads"), and whether a file the caller adds there now would be
/// withheld from them at once, which the upload dialog says before the file is sent (A1, D12).
/// </summary>
/// <param name="Items">The files, a withheld one listed as withheld (<see cref="AttachmentDto.Withheld"/>), never left out.</param>
/// <param name="NewFilesWithheld">True when a victim pseudonym is in force on the record's report (for an arrest, any of its
/// reports; for a case, its incident) and the caller's <c>records.pseudonym</c> does not cover it: a file they add is withheld
/// from them as soon as it is added, so one added in error is removed by a holder of <c>records.pseudonym</c> and
/// <c>records.delete</c>. Never true on a citation.</param>
public sealed record AttachmentListDto(IReadOnlyList<AttachmentDto> Items, bool NewFilesWithheld);

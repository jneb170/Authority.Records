using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.DTOs;

/// <summary>Where a hazard note stands (roadmap 1.12, D17).</summary>
public static class PremiseNoteStates
{
    public const string Current = "Current";

    /// <summary>Its review day is past and nobody has said that it still holds: shown, and marked so.</summary>
    public const string DueForReview = "DueForReview";

    /// <summary>Nobody reviewed it for so long after that it is out of view.</summary>
    public const string Lapsed = "Lapsed";

    /// <summary>Taken out of view with a reason.</summary>
    public const string Removed = "Removed";
}

/// <summary>One of the reader's own agency's hazard notes on a place (roadmap 1.12, D17).</summary>
/// <param name="Category">What the agency's list calls <paramref name="CategoryCode"/>, or the code where the list no longer has it.</param>
/// <param name="SourceType">One of <c>PremiseNoteSources</c>.</param>
/// <param name="SourceOwnerType">The report it was learned from, only when the reader may read that report, and no victim's name is hidden from them on it or on an incident it is linked to: a citation's only where they can open that incident.</param>
/// <param name="LapsesOn">The first day it is out of view unless somebody reviews it before.</param>
/// <param name="State">One of <see cref="PremiseNoteStates"/>.</param>
/// <param name="Version">What a change of the note has to be sent with.</param>
public sealed record PremiseNoteDto(
    Guid Id,
    string CategoryCode,
    string Category,
    string? Remarks,
    string SourceType,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    DateOnly ReviewOn,
    DateOnly LapsesOn,
    string State,
    DateTime WrittenAtUtc,
    Guid WrittenByUserId,
    DateTime? ReviewedAtUtc,
    Guid? ReviewedByUserId,
    DateTime? RemovedAtUtc,
    Guid? RemovedByUserId,
    string? RemovedReason,
    Guid Version);

/// <summary>
/// Another agency's hazard note, as far as that agency shares it: never who wrote it, where it was learned, or its id (roadmap 1.12, D17).
/// </summary>
/// <param name="State"><see cref="PremiseNoteStates.Current"/> or <see cref="PremiseNoteStates.DueForReview"/>, in that agency's own calendar.</param>
public sealed record SharedPremiseNoteDto(string CategoryCode, string Category, string? Remarks, DateOnly ReviewOn, string State, string AgencyName);

/// <summary>The hazard notes on a place, as the reader's agency sees them: its own, the most dangerous kind first, and those other agencies share.</summary>
public sealed record PremiseNotesDto(
    Guid LocationId,
    long RecordNumber,
    IReadOnlyList<PremiseNoteDto> Notes,
    IReadOnlyList<SharedPremiseNoteDto> Shared) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Location, LocationId, RecordNumber);
}

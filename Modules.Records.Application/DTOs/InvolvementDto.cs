namespace Modules.Records.Application.DTOs;

/// <summary>
/// An index entry's involvement in a report, for "every report this entry appears in" and
/// "every entry on this report". The report number and the role label are resolved when queried.
/// </summary>
public sealed record InvolvementDto(
    Guid Id,
    string IndexType,
    Guid IndexEntryId,
    string OwnerType,
    Guid OwnerId,
    long? OwnerRecordNumber,
    string? OwnerNumber,
    Guid RoleId,
    string? RoleValue,
    string? RoleLabel,
    int SequenceNumber,
    DateTime? InvolvedOn,
    DateTime LinkedAtUtc);

using Modules.Records.Application.Abstractions.Audit;
namespace Modules.Records.Application.DTOs;

public sealed record NameSnapshotAddressDto(
    Guid? LocationId,
    long? LocationRecordNumber,
    [property: AuditRedact(AuditMask.Omit)] string? Address);

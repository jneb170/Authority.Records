using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// Who last edited a record, as its read-model row says it: no one until the record is edited after its creation. A
/// record's own <c>ModifiedBy</c> names its creator from the start (the audit interceptor stamps both on creation), but
/// the screens show "Updated … by" only for a record someone has edited, which is how the projections wrote the row
/// before they copied it from the record. A lock step leaves <c>ModifiedAt</c> alone, so it is not an edit, and
/// nor is the verification of a location.
/// </summary>
internal static class RecordEdits
{
    public static Guid? LastEditedBy(AggregateRoot record) =>
        record.ModifiedAt is { } modifiedAt && modifiedAt != record.CreatedAt ? record.ModifiedBy : null;
}

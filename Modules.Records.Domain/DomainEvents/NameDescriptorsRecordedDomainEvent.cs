using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A dated description of a person was recorded. <see cref="BecameCurrent"/> is true when it
/// is now the newest description, so the name's descriptor fields changed. Ids and dates only;
/// projections read the values from the name.
/// </summary>
public sealed record NameDescriptorsRecordedDomainEvent(
    Guid NameId,
    Guid EntryId,
    DateTime EffectiveDate,
    bool BecameCurrent,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    Guid UserId) : DomainEvent;

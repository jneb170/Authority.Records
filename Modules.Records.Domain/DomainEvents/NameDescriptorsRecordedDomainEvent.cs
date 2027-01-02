using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// A dated description of a person was recorded. <see cref="BecameCurrent"/> is true when the
/// name shows any of its values now. Ids and dates only; projections read the values from the name.
/// </summary>
/// <param name="EntryId">The first value's fact (roadmap 1.29); empty for an edit or a merge, whose facts the save writes.</param>
public sealed record NameDescriptorsRecordedDomainEvent(
    Guid NameId,
    Guid EntryId,
    DateTime EffectiveDate,
    bool BecameCurrent,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    Guid UserId) : DomainEvent;

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;

/// <summary>
/// Adds an item to the property index (roadmap 1.10). The item is matched against the jurisdiction's
/// index by serial number and owner-applied number first. Under the agency's
/// <c>PropertyDuplicateMatch</c> setting a strong or very strong candidate stops the create with a
/// <see cref="PossibleDuplicatePropertyException"/> until the request names every candidate the user
/// reviewed in <paramref name="ReviewedMatchItemIds"/> (and, for RequireReason, gives
/// <paramref name="NotDuplicateReason"/>). Creating past a match is audited.
/// </summary>
[RequiresPermission(Permissions.PropertyWrite)]
[Audited(AuditKind.Change)]
public sealed record CreatePropertyItemCommand(
    PropertyItemDetailsInput Details,
    IReadOnlyList<Guid>? ReviewedMatchItemIds = null,
    string? NotDuplicateReason = null) : IRequest<CreatePropertyItemResult>, IRateLimitedCommand
{
    // The serial and owner-applied numbers stay out of logs.
    public override string ToString() =>
        $"{nameof(CreatePropertyItemCommand)} {{ Description = {Details?.PropertyDescriptionCode}, Reviewed = {ReviewedMatchItemIds?.Count ?? 0} }}";
}

/// <summary>The new item and the items it may be (every candidate, strong or not).</summary>
public sealed record CreatePropertyItemResult(
    Guid Id,
    long RecordNumber,
    IReadOnlyList<PropertyMatchCandidateDto> CrossReferences) : IAuditSubjects
{
    /// <summary>The other agencies' items the save showed, for its audit row (roadmap 1.4); not the item created.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => CrossReferences.Select(c => c.GetAuditSubject());
}

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Queries.GetNameProposedUpdates;

/// <summary>
/// The proposed updates waiting on a name record, oldest first. Anyone who can read the name
/// can see them, because they are details entered about that person. A record merged into
/// another is read only, so its proposals show on the record it was merged into (following
/// merges of merges) and none show on the retired record itself; an unmerge puts them back.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetNameProposedUpdatesQuery(Guid NameId) : IRequest<IReadOnlyList<NameProposedUpdateDto>>;

public sealed record NameProposedUpdateDto(
    Guid Id,
    string Source,
    DateTime ProposedAtUtc,
    Guid? ProposedByUserId,
    Guid ProposedByAgencyId,
    IReadOnlyList<string> Fields,
    NameProposedValues Values);

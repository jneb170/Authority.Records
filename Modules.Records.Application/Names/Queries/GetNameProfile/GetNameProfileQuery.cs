using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Queries.GetNameProfile;

/// <summary>A name's aliases, identifiers, addresses and other repeating detail, and its description history.</summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetNameProfileQuery(Guid NameId) : IRequest<NameProfileDto?>
{
    /// <summary>
    /// The addresses' words as recorded, with no protected person's name left out (<c>PlaceWords</c>; roadmap 1.12): for the prints, which have
    /// their own rule for it. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}

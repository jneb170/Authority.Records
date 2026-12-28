using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.CreateNarrative;

/// <summary>
/// Creates a narrative document and links it to an owner (Incident/Arrest/Citation).
/// <paramref name="AsSupplement"/> marks it as a supplement to an opened incident, written from the
/// incident or the case page by those the agency's SupplementWriting choice admits, and still
/// allowed once the report is closed (issue #123; post-MVP item 3). <paramref name="KindId"/> says what kind of narrative it
/// is (post-MVP item 12): an active item of the owner's agency's Narrative Kind list, or nothing. It is never guessed: a form
/// proposes one, and what is sent is what is stored.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateNarrativeCommand(
    string OwnerType,
    Guid OwnerId,
    string Title,
    string Content,
    bool AsSupplement = false,
    Guid? KindId = null) : IRequest<long>, IRateLimitedCommand, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The record the narrative is for, so a refused one names it (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}

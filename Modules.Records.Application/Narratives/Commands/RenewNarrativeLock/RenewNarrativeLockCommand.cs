using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Reference)]
public sealed record RenewNarrativeLockCommand(Guid NarrativeId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Narrative(NarrativeId)];
}

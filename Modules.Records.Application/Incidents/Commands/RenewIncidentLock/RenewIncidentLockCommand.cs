using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RenewIncidentLock
{
    [RequiresPermission(Permissions.IncidentWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewIncidentLockCommand(Guid IncidentId) : IRequest, ITargetsRecords
    {
        /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
        public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
    }
}

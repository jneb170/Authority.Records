using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.RenewArrestLock
{
    [RequiresPermission(Permissions.ArrestWrite)]
    [Audited(AuditKind.Reference)]
    public sealed record RenewArrestLockCommand(Guid ArrestId) : IRequest, ITargetsRecords
    {
        /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
        public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
    }
}

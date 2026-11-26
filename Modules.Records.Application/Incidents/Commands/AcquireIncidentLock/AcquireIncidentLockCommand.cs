using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.AcquireIncidentLock
{
    [RequiresPermission(Permissions.IncidentWrite)]
    [Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
    public sealed record AcquireIncidentLockCommand(Guid IncidentId) : IRequest;
}

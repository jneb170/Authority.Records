using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.SoftDeleteName;

[RequiresPermission(Permissions.NameDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SoftDeleteNameCommand(Guid NameId) : IRequest;

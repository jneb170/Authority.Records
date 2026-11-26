using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;

[RequiresPermission(Permissions.ArrestDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SoftDeleteArrestCommand(Guid ArrestId) : IRequest;

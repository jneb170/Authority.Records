using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.GetNameById;

[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(Id), OpensRecord = true)]
public sealed record GetNameByIdQuery(Guid Id) : IRequest<NameDto?>;

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Queries.GetNameProfile;

/// <summary>A name's aliases, identifiers, addresses and other repeating detail, and its description history.</summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetNameProfileQuery(Guid NameId) : IRequest<NameProfileDto?>;

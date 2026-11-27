using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;

/// <summary>
/// Puts a pair marked "not the same" back on the duplicate queue, for a decision made in error.
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NameDuplicate, SubjectKey = nameof(CandidateId))]
public sealed record ReopenNameDuplicateCommand(Guid CandidateId) : IRequest;

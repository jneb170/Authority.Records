using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;

/// <summary>
/// Switches a nickname pair off (it stops counting as a match) or back on. Pairs are never
/// deleted, so a pair from the standard list stays switched off when the list is loaded again.
/// </summary>
[RequiresPermission(Permissions.AdminNameIndex)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.NameNickname, SubjectKey = nameof(NicknameId))]
public sealed record SetNicknameActiveCommand(Guid NicknameId, bool IsActive) : IRequest;

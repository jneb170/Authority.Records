using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Nicknames.Commands.AddNickname;

/// <summary>
/// Adds a local given name and nickname pair to the jurisdiction's nickname table, for names
/// the standard list lacks. Returns the new pair's id.
/// </summary>
[RequiresPermission(Permissions.AdminNameIndex)]
[Audited(AuditKind.Admin)]
public sealed record AddNicknameCommand(string GivenName, string Nickname) : IRequest<Guid>;

using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAlias;

/// <summary>
/// Adds or corrects an alias, prior name, moniker or misspelling (a trade name for a business).
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveNameAliasCommand(
    Guid NameId,
    Guid? ItemId,
    Guid? AliasTypeId,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;

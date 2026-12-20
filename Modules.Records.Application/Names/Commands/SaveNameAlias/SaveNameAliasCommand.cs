using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAlias;

/// <summary>
/// Adds or corrects an alias, prior name, moniker or misspelling (for an organization, its legal name, a trade name or a
/// name it had before). Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// <para>
/// <see cref="Dates"/> (roadmap 1.13, D6): the dates the name was used. Null keeps the stored dates, so the classic profile
/// panel, which never sends them, clears nothing; given, both are replaced.
/// </para>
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
    Guid? SourceOwnerId = null,
    AliasDates? Dates = null) : IRequest<Guid>, INameProfileCommand;

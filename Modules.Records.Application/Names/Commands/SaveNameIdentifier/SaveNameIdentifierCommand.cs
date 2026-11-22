using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameIdentifier;

/// <summary>
/// Adds or corrects an identifier other than the name's own fields: a state identification number, a second licence, a passport, an MNU number. Social Security Numbers are refused: they go in the name's protected SSN field.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// </summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record SaveNameIdentifierCommand(
    Guid NameId,
    Guid? ItemId,
    Guid IdentifierTypeId,
    string Value,
    string? IssuingAuthority,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;

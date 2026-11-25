using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameEmail;

/// <summary>
/// Adds or corrects an email address.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
public sealed record SaveNameEmailCommand(
    Guid NameId,
    Guid? ItemId,
    string Address,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;

using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAddress;

/// <summary>
/// Adds or corrects an address from the Master Location Index, with its type and the dates it applied.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
public sealed record SaveNameAddressCommand(
    Guid NameId,
    Guid? ItemId,
    Guid LocationId,
    Guid? AddressTypeId,
    DateTime? FromDate,
    DateTime? ToDate,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;

using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Queries.GetNameProfile;

/// <summary>A name's aliases, identifiers, addresses and other repeating detail, and its description history.</summary>
[RequiresPermission(Permissions.NameRead)]
public sealed record GetNameProfileQuery(Guid NameId) : IRequest<NameProfileDto?>;

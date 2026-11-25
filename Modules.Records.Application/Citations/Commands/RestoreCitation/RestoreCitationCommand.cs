using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.RestoreCitation;

[RequiresPermission(Permissions.CitationDelete)]
public sealed record RestoreCitationCommand(Guid CitationId) : IRequest;

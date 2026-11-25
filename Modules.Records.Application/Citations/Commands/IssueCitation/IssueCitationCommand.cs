using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.IssueCitation;

[RequiresPermission(Permissions.CitationWrite)]
public sealed record IssueCitationCommand(Guid CitationId) : IRequest;

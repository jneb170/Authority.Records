using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.SoftDeleteCitation;

[RequiresPermission(Permissions.CitationDelete)]
public sealed record SoftDeleteCitationCommand(Guid CitationId) : IRequest;

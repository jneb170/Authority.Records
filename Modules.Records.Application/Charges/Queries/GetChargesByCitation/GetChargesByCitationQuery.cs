using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesByCitation;

[RequiresPermission(Permissions.ChargeRead)]
public sealed record GetChargesByCitationQuery(Guid CitationId) : IRequest<IReadOnlyList<RecordChargeDto>>;

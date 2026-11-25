using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.CountCharges;

[RequiresPermission(Permissions.ChargeRead)]
public sealed record CountChargesQuery(bool IncludeInactive = false) : IRequest<int>;

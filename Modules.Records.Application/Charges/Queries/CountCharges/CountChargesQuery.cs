using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Charges.Queries.CountCharges;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record CountChargesQuery(bool IncludeInactive = false) : IRequest<int>;

using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetIncidentsByCitationQuery(Guid CitationId) : IRequest<IReadOnlyList<IncidentCitationLinkDto>>;

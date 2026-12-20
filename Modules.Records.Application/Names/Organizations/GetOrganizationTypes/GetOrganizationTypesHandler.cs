using MediatR;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Organizations.GetOrganizationTypes;

public sealed class GetOrganizationTypesHandler : IRequestHandler<GetOrganizationTypesQuery, IReadOnlyList<OrganizationTypeDto>>
{
    private static readonly IReadOnlyList<OrganizationTypeDto> Types =
        OrganizationTypes.All.Select(t => new OrganizationTypeDto(t, OrganizationTypes.Label(t))).ToList();

    public Task<IReadOnlyList<OrganizationTypeDto>> Handle(GetOrganizationTypesQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Types);
}

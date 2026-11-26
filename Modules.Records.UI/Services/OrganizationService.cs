using MediatR;
using Modules.Records.Application.Organization.Queries;

namespace Modules.Records.UI.Services;

/// <summary>The agency's structure for the pages (roadmap 1.3): a thin wrapper over the MediatR requests.</summary>
public interface IOrganizationService
{
    /// <summary>The agency's units, parents before children.</summary>
    Task<IReadOnlyList<OrgUnitDto>> GetUnitsAsync(bool includeInactive = false);
}

public sealed class OrganizationService(ISender sender) : IOrganizationService
{
    public Task<IReadOnlyList<OrgUnitDto>> GetUnitsAsync(bool includeInactive = false)
        => sender.Send(new GetOrgUnitsQuery(includeInactive));
}

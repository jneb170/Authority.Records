using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyStateSettings;

/// <summary>
/// The current agency's state and the settings that default from it, read from the database. Throws
/// when they can't be read; callers gating a state's feature must treat that as "not available".
/// </summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAgencyStateSettingsQuery : IRequest<AgencyStateSettings>;

public sealed class GetAgencyStateSettingsHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetAgencyStateSettingsQuery, AgencyStateSettings>
{
    public Task<AgencyStateSettings> Handle(GetAgencyStateSettingsQuery request, CancellationToken cancellationToken)
        => AgencyStateSettings.GetAsync(db, tenantProvider.GetAgencyId(), cancellationToken);
}

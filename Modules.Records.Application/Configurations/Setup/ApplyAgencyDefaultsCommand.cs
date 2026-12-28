using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// Applies the defaults an agency of the caller's jurisdiction is missing (roadmap 1.26): for an agency created before
/// setup existed. Writes only missing rows (<see cref="AgencyDefaults"/>), and only what the agency already runs on: a
/// missing state or time zone is stored at its default, which is what the agency uses while it is unset, and no optional
/// setting is written. So it never changes how an agency behaves, and running it again changes nothing; a different
/// state or zone is chosen on the agency's settings page, under its own checks. Null for an agency of another
/// jurisdiction, which the endpoint answers as not found.
/// </summary>
[RequiresPermission(Permissions.AgencySetUp)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ApplyAgencyDefaultsCommand(Guid AgencyId) : IRequest<AgencyDefaultsResult?>;

public sealed class ApplyAgencyDefaultsCommandValidator : AbstractValidator<ApplyAgencyDefaultsCommand>
{
    public ApplyAgencyDefaultsCommandValidator()
    {
        RuleFor(c => c.AgencyId).NotEmpty();
    }
}

public sealed class ApplyAgencyDefaultsHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IAgencyDirectory agencies) : IRequestHandler<ApplyAgencyDefaultsCommand, AgencyDefaultsResult?>
{
    public async Task<AgencyDefaultsResult?> Handle(ApplyAgencyDefaultsCommand request, CancellationToken cancellationToken)
    {
        // A jurisdiction admin manages every agency of their own jurisdiction, and none of another.
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agency = await agencies.FindAsync(request.AgencyId, cancellationToken);
        if (agency is null || agency.JurisdictionId != jurisdictionId)
            return null;

        return await AgencyDefaults.ApplyAsync(dbContext, jurisdictionId, agency.Id, AgencyDefaults.Unchanged, newAgency: false,
            cancellationToken, agency.Name, agency.Code);
    }
}

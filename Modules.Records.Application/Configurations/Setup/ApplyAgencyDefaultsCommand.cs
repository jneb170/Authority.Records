using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>
/// Applies the defaults an agency of the caller's jurisdiction is missing (roadmap 1.26): for an agency created before
/// setup existed, or one whose setup stopped part way. Writes only missing rows (<see cref="AgencyDefaults"/>), so
/// running it again, or after the agency changed a setting, changes nothing. A stored state or time zone wins over the
/// chosen one. Null for an agency the caller cannot manage, which the endpoint answers as not found.
/// </summary>
[RequiresPermission(Permissions.AgencySetUp)]
[Audited(AuditKind.Admin)]
public sealed record ApplyAgencyDefaultsCommand(
    Guid AgencyId,
    string State,
    string TimeZoneId,
    string? TimeDisplayFormat = null,
    string? IncidentFormat = null,
    string? ArrestFormat = null,
    string? CitationFormat = null)
    : IRequest<AgencyDefaultsResult?>
{
    public AgencySetupChoices Choices => new(State, TimeZoneId, TimeDisplayFormat, IncidentFormat, ArrestFormat, CitationFormat);
}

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
    IAgencyDirectory agencies,
    IAgencyRolePermissions agencyRoles) : IRequestHandler<ApplyAgencyDefaultsCommand, AgencyDefaultsResult?>
{
    public async Task<AgencyDefaultsResult?> Handle(ApplyAgencyDefaultsCommand request, CancellationToken cancellationToken)
    {
        // A jurisdiction admin manages every agency of their own jurisdiction, and none of another.
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agency = await agencies.FindAsync(request.AgencyId, cancellationToken);
        if (agency is null || agency.JurisdictionId != jurisdictionId)
            return null;

        var failures = AgencyDefaults.Check(request.Choices, agency.Id, agencyRoles);
        if (failures.Count > 0)
            throw new ValidationException(failures);

        return await AgencyDefaults.ApplyAsync(dbContext, jurisdictionId, agency.Id, request.Choices, newAgency: false, cancellationToken);
    }
}

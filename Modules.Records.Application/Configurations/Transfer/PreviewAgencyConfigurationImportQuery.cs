using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// What importing <paramref name="Document"/> into the caller's agency would change, row by row, without changing
/// anything (roadmap 1.26). The document's source never chooses the agency.
/// </summary>
/// <param name="ChangeStateAndTimeZone">Take the file's state and time zone. Without it the agency keeps its own, and the other values are checked against its state.</param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record PreviewAgencyConfigurationImportQuery(
    // A file's content is never written to the audit trail (roadmap 1.4); the import's change rows say what it set.
    [property: AuditRedact(AuditMask.Omit)] AgencyConfigurationDocument Document,
    bool ChangeStateAndTimeZone = false)
    : IRequest<ConfigurationImportPreview>;

public sealed class PreviewAgencyConfigurationImportQueryValidator : AbstractValidator<PreviewAgencyConfigurationImportQuery>
{
    public PreviewAgencyConfigurationImportQueryValidator()
    {
        RuleFor(q => q.Document).NotNull().WithMessage("Choose a configuration file.");
        RuleFor(q => q.Document).SetValidator(new AgencyConfigurationDocumentValidator()).When(q => q.Document is not null);
    }
}

public sealed class PreviewAgencyConfigurationImportHandler : IRequestHandler<PreviewAgencyConfigurationImportQuery, ConfigurationImportPreview>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;

    public PreviewAgencyConfigurationImportHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _currentUser = currentUser;
    }

    public async Task<ConfigurationImportPreview> Handle(PreviewAgencyConfigurationImportQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        var target = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        return ConfigurationImportPlan.Build(request.Document, request.ChangeStateAndTimeZone, target, agencyId, _agencyRoles, _currentUser);
    }
}

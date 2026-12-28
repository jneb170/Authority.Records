using Modules.Records.Application.Incidents.EntryTypes;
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
/// <param name="Sections">The sections to compare; null for every section the file lists. Import with the same sections.</param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record PreviewAgencyConfigurationImportQuery(
    // A file's content is never written to the audit trail (roadmap 1.4); the import's change rows say what it set.
    [property: AuditRedact(AuditMask.Omit)] AgencyConfigurationDocument Document,
    bool ChangeStateAndTimeZone = false,
    IReadOnlyList<string>? Sections = null)
    : IRequest<ConfigurationImportPreview>;

public sealed class PreviewAgencyConfigurationImportQueryValidator : AbstractValidator<PreviewAgencyConfigurationImportQuery>
{
    public PreviewAgencyConfigurationImportQueryValidator()
    {
        RuleFor(q => q.Document).NotNull().WithMessage("Choose a configuration file.");
        RuleFor(q => q.Document).SetValidator(new AgencyConfigurationDocumentValidator()).When(q => q.Document is not null);
        RuleForEach(q => q.Sections)
            .Must((q, section) => q.Document?.Sections?.Contains(section) == true)
            .WithMessage((_, section) => $"The file holds no {section} section.");
    }
}

public sealed class PreviewAgencyConfigurationImportHandler : IRequestHandler<PreviewAgencyConfigurationImportQuery, ConfigurationImportPreview>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;
    private readonly Roles.ISeparationOfDuties _separation;
    private readonly Roles.LastAdministratorRule _administrators;
    private readonly IRoleAssignments _assignments;
    private readonly IAgencyModules? _modules;
    private readonly TimeProvider? _clock;

    public PreviewAgencyConfigurationImportHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        Roles.ISeparationOfDuties separation, Roles.LastAdministratorRule administrators, IRoleAssignments assignments,
        ICurrentUserContext? currentUser = null, IAgencyModules? modules = null, TimeProvider? clock = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _separation = separation;
        _administrators = administrators;
        _assignments = assignments;
        _currentUser = currentUser;
        _modules = modules;
        _clock = clock;
    }

    public async Task<ConfigurationImportPreview> Handle(PreviewAgencyConfigurationImportQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        // Compared with the list the agency would be shown: one that has no type yet is given its defaults first (E4), as its first read gives them.
        if (ConfigurationImportPlan.Compares(ConfigurationSections.EntryTypes, request.Document, request.Sections, _currentUser))
            await EntryTypeDefaults.EnsureAsync(_dbContext, _tenantProvider, cancellationToken);
        var target = await ConfigurationTarget.ReadAsync(_dbContext, agencyId, cancellationToken, _assignments, request.Document, _clock);
        var plan = ConfigurationImportPlan.Plan(request.Document, request.Sections, request.ChangeStateAndTimeZone, target, agencyId, _agencyRoles, _currentUser);

        // A row that opens restricted access says so, since approving the plan confirms it (1.3R, R10).
        var preview = ImportAgencyConfigurationHandler.WithConfirmation(plan.Preview,
            ImportAgencyConfigurationHandler.OpenedBy(plan, target, _modules, agencyId));

        // Role changes the agency's rules refuse together (a separation rule it enforces, roadmap 1.3 PR 7c, or its last administrator,
        // 1.3R's R14) are shown refused, with the rule's words, on each role row the import would change, as the import refuses them all.
        if (await ImportAgencyConfigurationHandler.RolesRefusalAsync(
                _dbContext, _separation, _administrators, agencyId, plan.Roles, cancellationToken)
            is not { } refused)
            return preview;
        var changed = plan.Roles.Select(r => r.Role).ToHashSet(StringComparer.Ordinal);
        var rows = preview.Rows
            .Select(r => ImportAgencyConfigurationHandler.IsRoleChange(r) && changed.Contains(r.Key)
                ? r with { Kind = ImportRowKind.Refused, Reason = refused }
                : r)
            .ToList();
        return preview with { Rows = rows, CanImport = false };
    }
}

using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// Applies a configuration document to the caller's agency (roadmap 1.26), as its preview showed: all or nothing, in one
/// save. Each value in the file is set, each stored setting the file leaves out is reset to its default, and required
/// settings are never reset, so an export from one agency imported into another gives the same settings. Every change
/// is audited as its own entry, with the old and the new value, under the caller's agency.
/// </summary>
/// <param name="Sections">The sections to import; each must be listed in the document.</param>
/// <param name="BaseFingerprint">The preview's <see cref="ConfigurationImportPreview.BaseFingerprint"/>. Refused with <see cref="ConfigurationChangedCode"/> when the agency's configuration changed since, or the document or <paramref name="ChangeStateAndTimeZone"/> is not the one previewed.</param>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record ImportAgencyConfigurationCommand(
    // A file's content is never written to the audit trail (roadmap 1.4); each setting it changes is its own change row.
    [property: AuditRedact(AuditMask.Omit)] AgencyConfigurationDocument Document,
    IReadOnlyList<string> Sections,
    string BaseFingerprint,
    bool ChangeStateAndTimeZone = false) : IRequest<ConfigurationImportResult>
{
    /// <summary>The <see cref="DomainException.Code"/> when the agency's configuration changed after the preview.</summary>
    public const string ConfigurationChangedCode = "configuration-changed";
}

/// <summary>How many rows the import changed, by kind.</summary>
public sealed record ConfigurationImportResult(int Added, int Changed, int Reset, int Unchanged, int Skipped);

public sealed class ImportAgencyConfigurationCommandValidator : AbstractValidator<ImportAgencyConfigurationCommand>
{
    public ImportAgencyConfigurationCommandValidator()
    {
        RuleFor(c => c.Document).NotNull().WithMessage("Choose a configuration file.");
        RuleFor(c => c.Document).SetValidator(new AgencyConfigurationDocumentValidator()).When(c => c.Document is not null);

        RuleFor(c => c.Sections)
            .NotEmpty()
            .WithMessage("Choose at least one section to import.");
        RuleForEach(c => c.Sections)
            .Must((c, section) => c.Document?.Sections?.Contains(section) == true)
            .WithMessage((_, section) => $"The file holds no {section} section, so it cannot be imported.");

        RuleFor(c => c.BaseFingerprint)
            .NotEmpty()
            .MaximumLength(128)
            .WithMessage("Preview the import before applying it.");
    }
}

public sealed class ImportAgencyConfigurationHandler : IRequestHandler<ImportAgencyConfigurationCommand, ConfigurationImportResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;

    public ImportAgencyConfigurationHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _currentUser = currentUser;
    }

    public async Task<ConfigurationImportResult> Handle(ImportAgencyConfigurationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var userId = _tenantProvider.GetUserId();

        // The same plan the preview showed, recomputed, so nothing the preview did not show is applied.
        var target = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var plan = ConfigurationImportPlan.Build(request.Document, request.ChangeStateAndTimeZone, target, agencyId, _agencyRoles, _currentUser);
        if (!string.Equals(plan.BaseFingerprint, request.BaseFingerprint, StringComparison.Ordinal))
            throw Changed();

        var rows = plan.Rows.Where(r => request.Sections.Contains(r.Section)).ToList();
        var refused = rows.Where(r => r.Kind == ImportRowKind.Refused)
            .Select(r => new ValidationFailure(r.Key, r.Reason ?? $"{r.Key} is refused."))
            .ToList();
        if (refused.Count > 0)
            throw new ValidationException(refused);

        if (request.Sections.Contains(ConfigurationSections.Settings))
            await ApplySettingsAsync(rows, jurisdictionId, agencyId, userId, cancellationToken);

        return new ConfigurationImportResult(
            rows.Count(r => r.Kind == ImportRowKind.Add),
            rows.Count(r => r.Kind == ImportRowKind.Change),
            rows.Count(r => r.Kind == ImportRowKind.ResetToDefault),
            rows.Count(r => r.Kind == ImportRowKind.Unchanged),
            rows.Count(r => r.Kind == ImportRowKind.Skipped));
    }

    private static DomainException Changed() =>
        new(ImportAgencyConfigurationCommand.ConfigurationChangedCode,
            "The agency's configuration, the file or the choice of state and time zone changed after the preview. Preview the file again before importing it.");

    private async Task ApplySettingsAsync(
        IReadOnlyList<ImportRow> rows, Guid jurisdictionId, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        var changes = rows
            .Where(r => r.Section == ConfigurationSections.Settings
                && r.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault)
            .ToList();
        if (changes.Count == 0)
            return;

        // Deleted rows too: the unique index on (JurisdictionId, AgencyId, Key) still holds a reset setting's row,
        // so it is restored rather than a second one added.
        var keys = changes.Select(r => r.Key).ToList();
        var existing = await _dbContext.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .ToListAsync(cancellationToken);

        foreach (var row in changes)
        {
            var stored = existing.Where(c => c.Key == row.Key).OrderBy(c => c.IsDeleted).FirstOrDefault();
            // Read again for the save: a row changed or reset since the plan was read means the plan is stale.
            var active = stored is { IsDeleted: false };
            if (row.Kind == ImportRowKind.Add ? active : !active)
                throw Changed();
            var value = row.Kind == ImportRowKind.ResetToDefault ? null : row.IncomingValue!;
            if (stored is not null)
                stored.ApplyImported(value, userId);
            else if (value is not null)
                _dbContext.AgencyConfigurations.Add(AgencyConfiguration.Imported(jurisdictionId, agencyId, row.Key, value));
        }

        // One save, so one transaction: every change, or none.
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}

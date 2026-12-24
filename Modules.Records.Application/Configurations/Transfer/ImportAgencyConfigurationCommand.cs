using System.Security.Cryptography;
using System.Text;
using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.Transfer;

/// <summary>
/// Applies a configuration document to the caller's agency (roadmap 1.26), as its preview showed: all or nothing, in one
/// save. Each value in the file is set, each stored setting the file leaves out is removed (the agency then has its region's
/// value, or the default) unless a region may hold the setting and the stored value is in use, is what the file's agency
/// had in use, and is not what the agency would otherwise have; and required settings are never removed. So an export from one agency imported into another gives the same settings
/// where their regions agree; where they do not, the preview says so (roadmap 3.11, D17). Every change is
/// audited as its own entry, with the old and the new value, under the caller's agency.
/// </summary>
/// <param name="Sections">The sections to import; each must be listed in the document.</param>
/// <param name="BaseFingerprint">The preview's <see cref="ConfigurationImportPreview.BaseFingerprint"/>. Refused with <see cref="ConfigurationChangedCode"/> when the agency's configuration or its region's values changed since, or the document or <paramref name="ChangeStateAndTimeZone"/> is not the one previewed.</param>
/// <remarks>
/// Picklists need <see cref="Permissions.AdminPicklists"/> and roles <see cref="Permissions.AdminRoles"/> as well, checked
/// against the caller: without one, that section is skipped. A role is never given a permission the importer does not hold.
/// </remarks>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record ImportAgencyConfigurationCommand(
    // A file's content is never written to the audit trail (roadmap 1.4); each setting it changes is its own change row.
    [property: AuditRedact(AuditMask.Omit)] AgencyConfigurationDocument Document,
    IReadOnlyList<string> Sections,
    string BaseFingerprint,
    bool ChangeStateAndTimeZone = false) : IRequest<ConfigurationImportResult>
{
    /// <summary>The <see cref="DomainException.Code"/> when the agency's configuration, or its region's values, changed after the preview.</summary>
    public const string ConfigurationChangedCode = "configuration-changed";
}

/// <summary>How many rows the import changed, by kind.</summary>
public sealed record ConfigurationImportResult(int Added, int Changed, int Reset, int Unchanged, int Skipped, int Deactivated);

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
    private readonly Roles.ISeparationOfDuties _separation;
    private readonly IAgencyModules? _modules;

    public ImportAgencyConfigurationHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        Roles.ISeparationOfDuties separation, ICurrentUserContext? currentUser = null, IAgencyModules? modules = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _separation = separation;
        _currentUser = currentUser;
        _modules = modules;
    }

    public async Task<ConfigurationImportResult> Handle(ImportAgencyConfigurationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var userId = _tenantProvider.GetUserId();

        // The check and the save run under the gate the role and user saves, the module changes and the change of a setting whose
        // move is checked share (roadmap 1.3 PR 7c, 1.3R PR 4a), so a user save at the same time cannot give someone the other
        // side of a conflict the import's roles were checked against, and nothing the plan opens changes before it is saved.
        using var serialized = await Roles.LastAdministratorRule.SerializeAsync(cancellationToken);

        // The same plan the preview showed, recomputed, so nothing the preview did not show is applied.
        var target = await ConfigurationTarget.ReadAsync(_dbContext, agencyId, cancellationToken);
        var plan = ConfigurationImportPlan.Plan(request.Document, request.Sections, request.ChangeStateAndTimeZone, target, agencyId, _agencyRoles, _currentUser);
        // Approving the plan, whose row says what it opens, is the confirmation (1.3R, R10): the preview must have said the same.
        var opened = OpenedBy(plan.Preview.Rows, target, _agencyRoles, _modules, agencyId);
        if (!string.Equals(FingerprintOf(plan.Preview, opened), request.BaseFingerprint, StringComparison.Ordinal))
            throw Changed();

        var rows = plan.Preview.Rows;
        var refused = rows.Where(r => r.Kind == ImportRowKind.Refused)
            .Select(r => new ValidationFailure(r.Key, r.Reason ?? $"{r.Key} is refused."))
            .ToList();
        if (refused.Count > 0)
            throw new ValidationException(refused);

        // Roles first, then settings, then picklists, in one save: every change, or none.
        await ApplyRolesAsync(plan.Roles, target, jurisdictionId, agencyId, cancellationToken);
        using var waits = await SettingWaits.SerializeAsync(cancellationToken);
        await ApplySettingsAsync(rows, opened, target, jurisdictionId, agencyId, userId, cancellationToken);
        await ApplyPicklistsAsync(plan, target, jurisdictionId, agencyId, cancellationToken);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A row added or changed by someone else between the read and the save (the unique indexes, the role's version).
            throw Changed();
        }
        finally
        {
            if (plan.Roles.Count > 0)
                _agencyRoles.Invalidate(agencyId);
        }

        return new ConfigurationImportResult(
            rows.Count(r => r.Kind == ImportRowKind.Add),
            rows.Count(r => r.Kind == ImportRowKind.Change),
            rows.Count(r => r.Kind == ImportRowKind.ResetToDefault),
            rows.Count(r => r.Kind == ImportRowKind.Unchanged),
            rows.Count(r => r.Kind == ImportRowKind.Skipped),
            rows.Count(r => r.Kind == ImportRowKind.Deactivate));
    }

    private async Task ApplyRolesAsync(
        IReadOnlyList<RoleChange> changes, ConfigurationTarget target, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
            return;
        var names = changes.Select(c => c.Role).ToList();
        var existing = await _dbContext.AgencyRoles
            .Where(r => r.AgencyId == agencyId && names.Contains(r.RoleName))
            .ToListAsync(cancellationToken);

        // No role, nor anyone holding the roles, is left in a conflict the agency enforces that the import adds to (roadmap 1.3
        // PR 7c, D27), every role change taken together, as the agency's separation rules stand before the import. The preview
        // runs the same check (SeparationRefusalAsync).
        await _separation.ThrowIfRoleChangesConflictAsync(agencyId, SeparationChanges(changes, existing), cancellationToken);

        foreach (var change in changes)
        {
            var defaults = Roles.RoleGrants.StoredDefaults(change.Role);
            var role = existing.FirstOrDefault(r => r.RoleName == change.Role);
            // Read again for the save: a role changed since the plan was read means the plan is stale. A role on its legacy
            // basis counts as changed (1.3 PR 6, D26), as the plan read it.
            var changed = role is { } stored && (stored.IsCustomized || stored.IsLegacy);
            // A role retired since the plan was read is left as it is (1.3R, R5): the plan is stale.
            if (role?.IsRetired == true || changed != target.CustomizedRoles.ContainsKey(change.Role)
                || (changed && !target.PermissionsOf(change.Role).SetEquals(Roles.RoleGrants.Stored(Roles.RoleGrants.Held(role!)))))
                throw Changed();
            // A change to a role the importer holds says so on its audit row, as the Roles screen's does (1.3R, R24).
            // What the import takes away is the agency's decision, so it is not offered back as pending (defaultsSeen, R9).
            var ownAccess = _currentUser?.IsInRole(change.Role) == true;
            if (role is null)
            {
                role = AgencyRole.Create(jurisdictionId, agencyId, change.Role);
                role.SetPermissions(change.Permissions, defaults, changesEditorsOwnAccess: ownAccess,
                    defaultsSeen: Roles.RoleGrants.DefaultsSeen(role));
                if (role.IsCustomized)
                    _dbContext.AgencyRoles.Add(role);
            }
            else
            {
                role.SetPermissions(change.Permissions, defaults, Roles.RoleGrants.StoredFallback(role), changesEditorsOwnAccess: ownAccess,
                    defaultsSeen: Roles.RoleGrants.DefaultsSeen(role));
            }
        }
    }

    /// <summary>
    /// The refusal of <paramref name="changes"/> by a separation rule the agency enforces (roadmap 1.3 PR 7c), or null: the
    /// check the import applies, for the preview to show its role rows as refused rather than offer what the import refuses.
    /// </summary>
    internal static async Task<Roles.SeparationOfDutiesRefusedException?> SeparationRefusalAsync(
        IApplicationDbContext db, Roles.ISeparationOfDuties separation, Guid agencyId, IReadOnlyList<RoleChange> changes,
        CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
            return null;
        var names = changes.Select(c => c.Role).ToList();
        var existing = await db.AgencyRoles.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && names.Contains(r.RoleName))
            .ToListAsync(cancellationToken);
        try
        {
            await separation.ThrowIfRoleChangesConflictAsync(agencyId, SeparationChanges(changes, existing), cancellationToken);
            return null;
        }
        catch (Roles.SeparationOfDutiesRefusedException refused)
        {
            return refused;
        }
    }

    /// <summary>Each role the import changes, with what it holds now (<paramref name="existing"/>, or its default) and after.</summary>
    private static Dictionary<string, Roles.RolePermissionChange> SeparationChanges(
        IReadOnlyList<RoleChange> changes, IReadOnlyList<AgencyRole> existing) =>
        changes.ToDictionary(
            c => c.Role,
            c => new Roles.RolePermissionChange(
                Roles.RoleGrants.Held(c.Role, existing.FirstOrDefault(r => r.RoleName == c.Role)).Keys.ToHashSet(StringComparer.Ordinal),
                c.Permissions.Select(AgencyRole.PermissionOf).Concat(RolePermissions.LockedFor(c.Role)).ToHashSet(StringComparer.Ordinal)));

    private async Task ApplyPicklistsAsync(
        ConfigurationPlan plan, ConfigurationTarget target, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (plan.Picklists.Count == 0 && plan.PicklistRequired.Count == 0)
            return;
        var types = plan.Picklists.Select(c => c.Type).Concat(plan.PicklistRequired.Select(c => c.Type)).Distinct().ToList();
        var items = await _dbContext.PicklistItems
            .Where(i => i.AgencyId == agencyId && types.Contains(i.PicklistType))
            .ToListAsync(cancellationToken);
        var settings = await _dbContext.PicklistSettings
            .Where(s => s.AgencyId == agencyId && types.Contains(s.PicklistType))
            .ToListAsync(cancellationToken);

        foreach (var change in plan.Picklists)
        {
            // The plan matched the file's value to a stored one without regard to case, and carries the stored value, so
            // the item is found by that value exactly: two stored values differing only in case stay apart.
            if (change.Kind == ImportRowKind.Add)
            {
                if (items.Any(i => i.PicklistType == change.Type && string.Equals(i.Value, change.Value, StringComparison.OrdinalIgnoreCase)))
                    throw Changed();
                var added = new PicklistItem(jurisdictionId, agencyId, change.Type, change.Value, change.Label, change.SortOrder);
                if (!change.IsActive)
                    added.Deactivate();
                _dbContext.PicklistItems.Add(added);
                continue;
            }
            var item = items.FirstOrDefault(i => i.PicklistType == change.Type && i.Value == change.Value);
            var planned = target.PicklistItems.FirstOrDefault(i => i.Type == change.Type && i.Value == change.Value);
            // Read again for the save: an item changed since the plan was read means the plan is stale.
            if (item is null || planned is null
                || (item.Label, item.SortOrder, item.IsActive) != (planned.Label, planned.SortOrder, planned.IsActive))
                throw Changed();
            if (change.Kind == ImportRowKind.Deactivate)
            {
                item.Deactivate();
                continue;
            }
            if (item.Label != change.Label)
                item.UpdateLabel(change.Label);
            if (item.SortOrder != change.SortOrder)
                item.UpdateSortOrder(change.SortOrder);
            if (item.IsActive != change.IsActive)
            {
                if (change.IsActive)
                    item.Activate();
                else
                    item.Deactivate();
            }
        }

        foreach (var change in plan.PicklistRequired)
        {
            var setting = settings.FirstOrDefault(s => s.PicklistType == change.Type);
            if ((setting?.IsRequired ?? false) != (target.PicklistRequired.TryGetValue(change.Type, out var was) && was))
                throw Changed();
            if (setting is null)
                _dbContext.PicklistSettings.Add(new PicklistSetting(jurisdictionId, agencyId, change.Type, change.IsRequired));
            else
                setting.SetRequired(change.IsRequired);
        }
    }

    private static DomainException Changed() =>
        new(ImportAgencyConfigurationCommand.ConfigurationChangedCode,
            "The agency's configuration, its region's settings, the file or the choice of state and time zone changed after the preview. Preview the file again before importing it.");

    /// <summary>
    /// What the settings rows of an import open that a request would have to confirm (roadmap 1.3R, R10): <c>OrganizationScope</c>
    /// back to the whole agency, read against the agency's roles as they are before the import.
    /// </summary>
    internal static IReadOnlyList<string> OpenedBy(
        IReadOnlyList<ImportRow> rows, ConfigurationTarget target, IAgencyRolePermissions roles, IAgencyModules? modules, Guid agencyId)
    {
        if (rows.FirstOrDefault(IsScopeChange) is not { } row)
            return [];
        var definition = SettingsCatalog.Get(row.Key);
        return SetAgencyConfigurationHandler.Opened(roles, modules, agencyId, definition, target.Settings.Effective(row.Key),
            definition.Resolve(row.Kind == ImportRowKind.ResetToDefault ? null : row.IncomingValue, target.Settings.State));
    }

    /// <summary>
    /// The plan's fingerprint with what it <paramref name="opened"/>, which the agency's modules, their limits and its roles
    /// decide: a change of those since the preview asks for a new one, so nobody confirms what they were not shown.
    /// </summary>
    internal static string FingerprintOf(ConfigurationImportPreview plan, IReadOnlyList<string> opened)
        => opened.Count == 0
            ? plan.BaseFingerprint
            : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{plan.BaseFingerprint}\n{string.Join(' ', opened)}")));

    /// <summary>The preview, with its row that <paramref name="opened"/> permissions saying that importing it confirms them.</summary>
    internal static ConfigurationImportPreview WithConfirmation(ConfigurationImportPreview plan, IReadOnlyList<string> opened)
    {
        if (opened.Count == 0)
            return plan;
        var said = "Importing it confirms restricted access: roles that hold these for a unit or division will hold them for the whole agency: "
            + $"{string.Join("; ", opened.Select(p => PermissionCatalog.Describe(p).Description))}.";
        return plan with
        {
            BaseFingerprint = FingerprintOf(plan, opened),
            Rows = plan.Rows.Select(r => IsScopeChange(r) ? r with { Reason = r.Reason is null ? said : $"{r.Reason} {said}" } : r).ToList(),
        };
    }

    private static bool IsScopeChange(ImportRow row)
        => row.Section == ConfigurationSections.Settings && row.Key == ConfigurationKeys.OrganizationScope
           && row.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault;

    private async Task ApplySettingsAsync(
        IReadOnlyList<ImportRow> rows, IReadOnlyList<string> opened, ConfigurationTarget target, Guid jurisdictionId, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        var changes = rows
            .Where(r => r.Section == ConfigurationSections.Settings
                && r.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault)
            .ToList();
        if (changes.Count == 0)
            return;

        // Roadmap 1.11, D27: the state the agency leaves keeps its evidence rules for a while, and what the file loosens of how
        // evidence is kept waits, judged under the state the agency will be in, as the plan judged it.
        var state = changes.Find(r => r.Key == ConfigurationKeys.AgencyState)?.IncomingValue is { } incoming
            ? StateProfile.FromConfigValue(incoming)
            : target.Settings.State;
        if (target.HoldsEvidence && state.Code != target.Settings.State.Code)
            await EvidenceStateChange.KeepAsync(
                _dbContext, jurisdictionId, agencyId, userId, target.Settings, state, imported: true, cancellationToken);
        await ApplyDelayedAsync(changes, state, jurisdictionId, agencyId, userId, cancellationToken);
        changes.RemoveAll(r => SettingsCatalog.Get(r.Key).Loosening is not null);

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
                stored.ApplyImported(value, userId, row.Locked, IsScopeChange(row) ? opened : null);
            else if (value is not null)
                _dbContext.AgencyConfigurations.Add(AgencyConfiguration.Imported(jurisdictionId, agencyId, row.Key, value, row.Locked == true));
        }
    }

    /// <summary>
    /// The settings whose loosening waits (roadmap 1.11, D27), planned again on what is stored now: a value made stricter since the plan
    /// was read is never loosened at once by it.
    /// </summary>
    private async Task ApplyDelayedAsync(
        IReadOnlyList<ImportRow> changes, StateProfile state, Guid jurisdictionId, Guid agencyId, Guid userId, CancellationToken cancellationToken)
    {
        var delayed = changes.Where(r => SettingsCatalog.Get(r.Key).Loosening is not null).ToList();
        if (delayed.Count == 0)
            return;
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var rows = await SettingWaits.RowsAsync(_dbContext, agencyId, delayed.Select(r => SettingsCatalog.Get(r.Key)).ToList(), cancellationToken);
        var values = delayed.ToDictionary(r => r.Key, r => r.Kind == ImportRowKind.ResetToDefault ? null : r.IncomingValue, StringComparer.Ordinal);
        foreach (var (key, move) in SettingWaits.PlanTogether(settings, values, state))
            SettingWaits.Apply(_dbContext, jurisdictionId, agencyId, userId, SettingsCatalog.Get(key), move, rows, imported: true);
    }
}

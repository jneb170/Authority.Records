using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Evidence;
using Modules.Records.Application.Retention;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;

public sealed class SetAgencyConfigurationHandler : IRequestHandler<SetAgencyConfigurationCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IAgencyModules? _modules;
    private readonly LastAdministratorRule? _administrators;
    private readonly TimeProvider _clock;

    public SetAgencyConfigurationHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        ICurrentUserContext? currentUser = null, IAgencyModules? modules = null, LastAdministratorRule? administrators = null,
        TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _currentUser = currentUser;
        _modules = modules;
        _administrators = administrators;
    }

    public async Task<Guid> Handle(SetAgencyConfigurationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var definition = SettingsCatalog.Get(request.Key);
        EnsureMayChange(definition, _currentUser);
        // A jurisdiction administrator can work in no agency: there is then no agency to set a value for (roadmap 3.11, D15).
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before changing its settings.");
        await using var serialized = await SerializeMoveAsync(definition, _administrators, agencyId, cancellationToken);

        var state = (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State;
        // A role may be named by what the agency calls it (roadmap 1.3R, R16), which the validator can't read; it is stored by key.
        var value = definition.Canonical(definition.Keyed(request.Value, new SettingContext(state, agencyId, _agencyRoles)));
        if (definition.NamesRoles && (definition.Validate(value) ?? TooLong(value)) is { } notRoles)
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Value), notRoles)]);
        IReadOnlyList<string> opened = [];
        if (definition.AlsoNeedsToChange is not null)
        {
            var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
            var (from, to) = (settings.Effective(request.Key), definition.Resolve(value, settings.State));
            EnsureMayMove(definition, _currentUser, from, to);
            opened = Opened(_agencyRoles, _modules, agencyId, definition, from, to);
        }
        // Roadmap 1.15, D8: asked only when it decides, so no other setting reads the submissions.
        var sentCargoTheft = request.Key == ConfigurationKeys.NibrsReportsCargoTheft && value == NibrsSettings.No
            && await Nibrs.Submissions.NibrsSubmissionFacts.CargoTheftLockedAsync(_dbContext, agencyId, cancellationToken);
        if ((definition.NotApplicable(state)
             ?? definition.CheckForAgency?.Invoke(value, new SettingContext(state, agencyId, _agencyRoles, sentCargoTheft))) is { } error)
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Value), error)]);
        // Post-MVP item 14, decision 1: "On" is today in the agency's time zone, and no day before today is taken.
        if (request.Key == ConfigurationKeys.RecordsReviewFrom)
        {
            var (stored, refusal) = Incidents.RecordsChecks.RecordsReviewSetting.ForStoring(
                value, await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken), _clock.GetUtcNow().UtcDateTime);
            if (refusal is not null)
                throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Value), refusal)]);
            value = stored!;
        }
        await EnsureRegionAllowsAsync(definition, value, agencyId, cancellationToken);
        // Saving the state the agency already has changes no floor.
        if (request.Key == ConfigurationKeys.AgencyState && StateProfile.FromConfigValue(value).Code != state.Code)
        {
            await EnsureStoredValuesAllowedInAsync(StateProfile.FromConfigValue(value), agencyId, cancellationToken);
            await KeepFormerStateAsync(StateProfile.FromConfigValue(value), jurisdictionId, agencyId, cancellationToken);
        }

        // Roadmap 1.11, D27: what a change of these settings loosens waits.
        if (definition.Loosening is not null)
            return await SettingWaits.SaveAsync(
                _dbContext, jurisdictionId, agencyId, _tenantProvider.GetUserId(), definition, value, cancellationToken);

        // Asked last, once nothing else refuses the value (roadmap 1.3R, R10).
        var confirmed = await RestrictedAccessConfirmation.RequireAsync(
            _dbContext, agencyId, opened, request.ConfirmRestrictedAccess, cancellationToken);
        return await StoreAsync(
            _dbContext, jurisdictionId, agencyId, _tenantProvider.GetUserId(), request.Key, value, cancellationToken, request.Locked, confirmed);
    }

    // Measured as stored, once names are keys: the column holds no more, and PostgreSQL enforces it.
    private static string? TooLong(string value) =>
        value.Length > ConfigurationKeys.MaxValueLength
            ? $"A setting's value can be at most {ConfigurationKeys.MaxValueLength} characters. Name fewer roles."
            : null;

    /// <summary>
    /// Refuses a value the region's lock would keep out of use (roadmap 3.11, D7 and D8), rather than store it where nobody
    /// would see it work, and a shortcut whose keys another of the agency's shortcuts has.
    /// </summary>
    private async Task EnsureRegionAllowsAsync(SettingDefinition definition, string value, Guid agencyId, CancellationToken cancellationToken)
    {
        if (!definition.Layers.HasFlag(SettingLayers.Region))
            return;
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var refusal = definition.Purpose == SettingPurpose.Experience
            ? AgencyShortcuts.Refusal(settings, definition, value)
            : settings.LockRefusal(definition, value, new SettingContext(settings.State, agencyId, _agencyRoles));
        if (refusal is not null)
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Value), refusal)]);
    }

    /// <summary>
    /// Stores <paramref name="value"/> (already canonical and checked) as the agency's <paramref name="key"/> and saves: the
    /// one write of a setting's row, for this command, for a separation rule listed over a setting (roadmap 1.3 PR 7c) and for the
    /// role order (roadmap 3.11, D21).
    /// </summary>
    /// <param name="locked">Whether the value is locked against the agency's roles and people (roadmap 3.11, D20); null leaves the lock as it is.</param>
    /// <param name="confirmed">The access the request confirmed (roadmap 1.3R, R10), for the audit row; null or empty when none needed it.</param>
    internal static async Task<Guid> StoreAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, string key, string value, CancellationToken cancellationToken,
        bool? locked = null, IReadOnlyCollection<string>? confirmed = null)
    {
        EnsureHeldByAgency(SettingsCatalog.Get(key));
        EnsureMayLock(SettingsCatalog.Get(key), locked);
        if (SettingsCatalog.Get(key).Loosening is not null)
            throw new InvalidOperationException($"{key} is stored through {nameof(SettingWaits)}, so that what it loosens waits (roadmap 1.11, D27).");

        // A reset soft-deletes the row, and the unique index on (JurisdictionId, AgencyId, Key) still holds it,
        // so a deleted row is restored rather than a second one added.
        var existing = await db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => c.AgencyId == agencyId && c.Key == key)
            .OrderBy(c => c.IsDeleted)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            if (existing.IsDeleted)
                existing.RestoreWith(value, userId, locked);
            else
                existing.Update(value, locked, confirmed);
            await db.SaveChangesAsync(cancellationToken);
            return existing.Id;
        }

        var config = new AgencyConfiguration(jurisdictionId, agencyId, key, value, locked == true);
        db.AgencyConfigurations.Add(config);
        await db.SaveChangesAsync(cancellationToken);
        return config.Id;
    }

    /// <summary>
    /// The legal floors follow the agency's state, so a change of state must not leave a stored value under the
    /// new state's floor (an adult age of 16 set in another state, then a move to Texas). Refused until that
    /// setting is changed or reset first. The evidence retention rules are not asked: a rule under a floor is read as the floor's,
    /// and putting it right could take the 30 days a change of it waits (roadmap 1.11, D18 and D27).
    /// </summary>
    private async Task EnsureStoredValuesAllowedInAsync(StateProfile newState, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var context = new SettingContext(newState, agencyId, _agencyRoles);
        var failures = SettingsCatalog.All
            .Where(d => d.StateMinimum is not null && d.CheckForAgency is not null)
            .Select(d => (Definition: d, Stored: settings.StoredValue(d.Key)))
            .Where(x => x.Stored is not null)
            .Select(x => x.Definition.CheckForAgency!(x.Definition.Canonical(x.Stored!), context))
            .OfType<string>()
            .Select(error => new ValidationFailure(nameof(SetAgencyConfigurationCommand.Value),
                $"{error} Change or reset that setting before changing the state."))
            .ToList();
        if (failures.Count > 0)
            throw new ValidationException(failures);
    }

    /// <summary>
    /// What a change of state asks and leaves while the agency holds evidence (roadmap 1.11, D27; <see cref="EvidenceStateChange"/>) or its
    /// records schedule lets anything go (roadmap 1.20R, D6; <see cref="RetentionStateChange"/>). Both are asked before either is written, and
    /// what they leave is saved with the state itself.
    /// </summary>
    private async Task KeepFormerStateAsync(StateProfile newState, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(_dbContext, agencyId, cancellationToken);
        var holdsEvidence = await EvidenceStateChange.HoldsEvidenceAsync(_dbContext, agencyId, cancellationToken);
        var letsRecordsGo = RetentionStateChange.LetsRecordsGo(settings);
        if (holdsEvidence && _currentUser?.HasPermission(Permissions.EvidenceManage) != true)
            throw new UnauthorizedAccessException(EvidenceStateChange.Refusal);
        if (letsRecordsGo && _currentUser?.HasPermission(Permissions.RetentionApprove) != true)
            throw new UnauthorizedAccessException(RetentionStateChange.Refusal);
        var userId = _tenantProvider.GetUserId();
        if (holdsEvidence)
            await EvidenceStateChange.KeepAsync(_dbContext, jurisdictionId, agencyId, userId, settings, newState, imported: false, cancellationToken);
        if (letsRecordsGo)
            await RetentionStateChange.KeepAsync(_dbContext, jurisdictionId, agencyId, userId, settings, newState, imported: false, cancellationToken);
    }

    /// <summary>
    /// A setting may need a stricter permission than the command's <see cref="Permissions.AdminConfig"/>
    /// (<see cref="SettingDefinition.Permission"/>). Without a user context to ask, such a setting is refused. An audit
    /// setting is refused whatever the caller holds: only <c>SetAuditSettingsCommand</c> writes it (roadmap 1.4, D20), and so
    /// is one the agency may not hold (roadmap 3.11, D4) and one the application keeps. The commands' validators refuse all three
    /// first; this stops a path that skips them.
    /// </summary>
    internal static void EnsureMayChange(SettingDefinition definition, ICurrentUserContext? currentUser)
    {
        if (definition.Scope == SettingScope.Audit)
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Key),
                SettingWrites.AuditSettingRefusal(definition.Key))]);
        if (definition.Scope == SettingScope.System)
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Key),
                SettingWrites.SystemSettingRefusal(definition.Key))]);
        EnsureHeldByAgency(definition);
        if (definition.Permission == Permissions.AdminConfig)
            return;
        if (currentUser is null || !currentUser.HasPermission(definition.Permission))
            throw new UnauthorizedAccessException($"Changing {definition.Title} needs the {definition.Permission} permission.");
    }

    /// <summary>Refuses an agency's row of a setting that is its region's or a person's (<see cref="SettingLayerRules.HeldByAgency"/>).</summary>
    private static void EnsureHeldByAgency(SettingDefinition definition)
    {
        if (!SettingLayerRules.HeldByAgency(definition))
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Key),
                SettingWrites.NotTheAgencysRefusal(definition.Key))]);
    }

    /// <summary>Refuses a lock on a setting nobody below the agency may hold (<see cref="SettingLayerRules.AgencyMayLock"/>).</summary>
    private static void EnsureMayLock(SettingDefinition definition, bool? locked)
    {
        if (locked == true && !SettingLayerRules.AgencyMayLock(definition))
            throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Locked),
                SettingWrites.NothingToLockRefusal)]);
    }

    /// <summary>
    /// Refuses a change of the value the application uses from <paramref name="from"/> to <paramref name="to"/> that needs a
    /// permission besides the setting's own (<see cref="SettingDefinition.AlsoNeedsToChange"/>) the user does not hold.
    /// Without a user context to ask, such a change is refused.
    /// </summary>
    internal static void EnsureMayMove(SettingDefinition definition, ICurrentUserContext? currentUser, string? from, string? to)
    {
        if (definition.PermissionToMove(from, to) is not { } permission)
            return;
        if (currentUser is null || !currentUser.HasPermission(permission))
            throw new UnauthorizedAccessException(
                $"Changing {definition.Title} from {from ?? "its default"} to {to ?? "its default"} needs the {permission} permission as well.");
    }

    /// <summary>
    /// Changes of a setting whose move from one value to another is checked (<see cref="SettingDefinition.AlsoNeedsToChange"/>, and
    /// roadmap 1.3R's R10) run one at a time, in the turn the role saves, the module changes and the import take: otherwise a
    /// value saved between the check and the store would be changed back with nothing asked. Null for any other setting.
    /// </summary>
    internal static async Task<IAsyncDisposable?> SerializeMoveAsync(
        SettingDefinition definition, LastAdministratorRule? administrators, Guid agencyId, CancellationToken cancellationToken)
        => definition.AlsoNeedsToChange is null || administrators is null ? null : await administrators.EnterAsync(agencyId, cancellationToken);

    /// <summary>
    /// What moving <paramref name="definition"/> from <paramref name="from"/> to <paramref name="to"/> opens that the request must
    /// confirm (roadmap 1.3R, R10): <c>OrganizationScope</c> back to the whole agency, and no other setting.
    /// </summary>
    internal static IReadOnlyList<string> Opened(
        IAgencyRolePermissions roles, IAgencyModules? modules, Guid agencyId, SettingDefinition definition, string? from, string? to)
        => definition.Key == ConfigurationKeys.OrganizationScope ? StructureConfirmation.ForScopeMove(roles, modules, agencyId, from, to) : [];

    /// <summary>
    /// Refuses a reset (removing the stored value) that needs a permission besides the setting's own, one that would give
    /// a shortcut the keys another of the agency's shortcuts has, and one that gives restricted access without
    /// <paramref name="confirmRestrictedAccess"/> (roadmap 1.3R, R10). Returns what was confirmed, for the audit row.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> EnsureMayResetAsync(
        IApplicationDbContext db, SettingDefinition definition, ICurrentUserContext? currentUser, IAgencyRolePermissions roles,
        IAgencyModules? modules, Guid agencyId, bool confirmRestrictedAccess, CancellationToken cancellationToken)
    {
        var shortcut = definition.Kind == SettingKind.KeyCombination;
        if (definition.AlsoNeedsToChange is null && !shortcut)
            return [];
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        if (shortcut)
        {
            if (AgencyShortcuts.ResetRefusal(settings, definition) is { } refusal)
                throw new ValidationException([new ValidationFailure(nameof(SetAgencyConfigurationCommand.Key), refusal)]);
            return [];
        }
        var (from, to) = (settings.Effective(definition.Key), definition.Resolve(null, settings.State));
        EnsureMayMove(definition, currentUser, from, to);
        return await RestrictedAccessConfirmation.RequireAsync(
            db, agencyId, Opened(roles, modules, agencyId, definition, from, to), confirmRestrictedAccess, cancellationToken);
    }

    /// <summary>
    /// Stores a value in its setting's canonical form (<see cref="SettingDefinition.Canonical"/>), so " tx " is saved
    /// and shown as "TX", and a Windows time zone id ("Central Standard Time") is saved as its IANA id
    /// ("America/Chicago"). The validator measures this form against the column's length.
    /// </summary>
    internal static string Canonical(string key, string value) =>
        SettingsCatalog.Find(key)?.Canonical(value) ?? value;
}

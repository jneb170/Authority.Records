using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Configurations.ByRole;

/// <summary>
/// Gives the people of one of the agency's roles a value of an experience setting, and says whether it is locked (roadmap 3.11,
/// D20 and D22). Unlocked it is a default a person may choose their own over; locked, the own value of a person whose
/// highest-ranked role this is is not used. It gives nobody a permission and takes none (D24).
/// </summary>
/// <param name="Role">The role's key.</param>
/// <param name="Locked">Said each time, never assumed: a request that left it out would lift a lock nobody meant to lift.</param>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SetRoleSettingCommand(string Role, string Key, string Value, bool? Locked) : IRequest;

public sealed class SetRoleSettingValidator : AbstractValidator<SetRoleSettingCommand>
{
    public SetRoleSettingValidator()
    {
        RuleFor(x => x.Role).NotEmpty().WithMessage("Role is required.");
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.").DependentRules(() => RuleFor(x => x.Key).IsARoles());
        RuleFor(x => x.Value).NotNull().WithMessage("Value is required. To take the role's value away, reset it.");
        RuleFor(x => x.Value).IsAllowed(x => x.Key);
        RuleFor(x => x.Locked).NotNull().WithMessage("Say whether the value is locked.");
        RuleFor(x => x.Locked)
            .Must((request, locked) => locked != true || SettingsCatalog.Find(request.Key) is not { } d || !SettingLayerRules.HeldByRole(d) || SettingLayerRules.RoleMayLock(d))
            .WithMessage("People can't choose their own value of this setting, so there is nothing to lock.");
    }
}

public sealed class SetRoleSettingHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions permissions) : IRequestHandler<SetRoleSettingCommand>
{
    public Task Handle(SetRoleSettingCommand request, CancellationToken cancellationToken)
    {
        var definition = SettingsCatalog.Get(request.Key);
        return RoleSettingChange.ApplyAsync(
            db, tenant, permissions, request.Role, definition, new RoleSetting(definition.Key, definition.Canonical(request.Value), request.Locked == true),
            cancellationToken);
    }
}

/// <summary>Takes a role's value of a setting away, and its lock with it: its people have the agency's again (roadmap 3.11, D22).</summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ResetRoleSettingCommand(string Role, string Key) : IRequest;

public sealed class ResetRoleSettingValidator : AbstractValidator<ResetRoleSettingCommand>
{
    public ResetRoleSettingValidator()
    {
        RuleFor(x => x.Role).NotEmpty().WithMessage("Role is required.");
        RuleFor(x => x.Key).NotEmpty().WithMessage("Key is required.").DependentRules(() => RuleFor(x => x.Key).IsARoles());
    }
}

public sealed class ResetRoleSettingHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions permissions) : IRequestHandler<ResetRoleSettingCommand>
{
    public Task Handle(ResetRoleSettingCommand request, CancellationToken cancellationToken) =>
        RoleSettingChange.ApplyAsync(db, tenant, permissions, request.Role, SettingsCatalog.Get(request.Key), after: null, cancellationToken);
}

/// <summary>The one path a role's value changes by. The row's own event is its audit row, in the agency's trail (D28).</summary>
internal static class RoleSettingChange
{
    /// <summary>The setting is one an agency may give a role a value of.</summary>
    public static IRuleBuilderOptions<T, string> IsARoles<T>(this IRuleBuilder<T, string> rule) =>
        rule
            .Must(key => SettingsCatalog.Find(key) is { } definition && SettingLayerRules.HeldByRole(definition))
            .WithMessage((_, key) => SettingsCatalog.Find(key) is { } definition ? $"{definition.Title} is not set by role." : $"{key} is not a setting.");

    /// <param name="after">The value and lock wanted; null takes both away.</param>
    public static async Task ApplyAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions permissions, string roleKey, SettingDefinition definition,
        RoleSetting? after, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        // One of the agency's roles, and not a retired one: its values are kept as they were and used by nobody (D22).
        var role = await AgencyRoleWriter.FindAsync(db, agencyId, roleKey, expectedVersion: null, cancellationToken, refuseRetired: true);
        if (after is not null)
            await EnsureUsableAsync(db, permissions, agencyId, roleKey, definition, cancellationToken);

        // A value taken away is a deleted row that still holds its place in the unique index, so it is restored.
        var row = await db.AgencyRoleSettings
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(s => s.AgencyId == agencyId && s.RoleName == roleKey && s.Key == definition.Key, cancellationToken);
        var isNew = row is null && after is not null;
        if (after is null)
            row?.Reset(tenant.GetUserId(), role?.DisplayName);
        else if (row is null)
            db.AgencyRoleSettings.Add(new AgencyRoleSetting(
                tenant.GetJurisdictionId(), agencyId, roleKey, definition.Key, after.Value, after.Locked, role?.DisplayName));
        else
            row.SetValue(after.Value, after.Locked, tenant.GetUserId(), role?.DisplayName);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || isNew)
        {
            throw new DbUpdateConcurrencyException(RegionSettingRows.ChangedMeanwhile, ex);
        }
    }

    /// <summary>
    /// What somebody who has this role and no other holds, by which a screen opens for them; for a retired role, what it keeps for
    /// when it is reinstated.
    /// </summary>
    public static Func<string, bool> Holds(IAgencyRolePermissions permissions, Guid agencyId, string role) =>
        permissions.ActiveRoles(agencyId).Contains(role)
            ? permission => permissions.IsGranted(agencyId, permission, r => r == role)
            : permissions.KeptGrantsFor(agencyId, role).ContainsKey;

    /// <summary>
    /// Refuses a value that the agency's lock, or its region's, would keep out of use (D7, D20), rather than store it where nobody
    /// would see it work. A lock on a screen the role can't open stops nothing for its people, so it refuses nothing here.
    /// </summary>
    private static async Task EnsureUsableAsync(
        IApplicationDbContext db, IAgencyRolePermissions permissions, Guid agencyId, string role, SettingDefinition definition, CancellationToken cancellationToken)
    {
        var above = MySettings.OverRole(await AgencySettings.ReadAsync(db, agencyId, cancellationToken), [], Holds(permissions, agencyId, role));
        if (above.LockedBy(definition) is { } by)
            throw new ValidationException([new ValidationFailure(nameof(SetRoleSettingCommand.Value),
                $"Your {(by == SettingSource.Region ? "region" : "agency")} has set \"{definition.Title}\" to {definition.Shown(above.InUse(definition).Value)} "
                + "and locked it, so a role can't have its own.")]);
    }
}

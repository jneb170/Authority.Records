using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.ByRole;

/// <summary>
/// Ranks the agency's roles, highest first (roadmap 3.11, D21): somebody who holds several gets the settings of the first of
/// them. Roles left out rank after those named. It is the agency's <see cref="ConfigurationKeys.RoleOrder"/> setting, changed
/// here with <c>admin.roles</c> alone, where the roles are; it changes nobody's access.
/// </summary>
/// <param name="Roles">The roles' keys.</param>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SetRoleOrderCommand(IReadOnlyList<string> Roles) : IRequest;

public sealed class SetRoleOrderValidator : AbstractValidator<SetRoleOrderCommand>
{
    public SetRoleOrderValidator()
    {
        RuleFor(x => x.Roles).Custom((keys, context) =>
        {
            if (keys is null || keys.Count == 0)
                context.AddFailure("Name at least one role. To go back to the standard order, reset it.");
            else if (keys.Where(k => !AgencyRoleNames.IsRoleKey(k)).ToList() is { Count: > 0 } wrong)
                context.AddFailure($"\"{wrong[0]}\" is not a role's key.");
            else if (RoleOrder.Problem(string.Join(",", keys)) is { } problem)
                context.AddFailure(problem);
        });
    }
}

public sealed class SetRoleOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions roles, ICurrentUserContext currentUser) : IRequestHandler<SetRoleOrderCommand>
{
    public async Task Handle(SetRoleOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        var definition = SettingsCatalog.Get(ConfigurationKeys.RoleOrder);
        SetAgencyConfigurationHandler.EnsureMayChange(definition, currentUser);

        var value = definition.Canonical(string.Join(",", request.Roles));
        if (RoleOrder.Unknown(value, roles, agencyId) is { Count: > 0 } unknown)
            throw new ValidationException([new ValidationFailure(nameof(SetRoleOrderCommand.Roles),
                $"{string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a role" : "are not roles")} of this agency.")]);
        // The column holds 500 characters, some seventeen custom roles beside the default ones. A page sends every role, so those at
        // the end that rank there unnamed are left out for it.
        if (value.Length > ConfigurationKeys.MaxValueLength)
        {
            var (standard, _) = await GetRoleSettingsHandler.StandardOrderAsync(db, roles, agencyId, cancellationToken);
            value = RoleOrder.Shortened(value, standard, ConfigurationKeys.MaxValueLength)
                ?? throw new ValidationException([new ValidationFailure(nameof(SetRoleOrderCommand.Roles),
                    "That is more roles than an order can name. Leave the lowest of them in their standard order: the default roles as they are "
                    + "listed, then your own as they were made.")]);
        }

        // The order it has already is no change.
        if ((await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).StoredValue(definition.Key) == value)
            return;
        await SetAgencyConfigurationHandler.StoreAsync(
            db, tenant.GetJurisdictionId(), agencyId, tenant.GetUserId(), definition.Key, value, cancellationToken);
    }
}

/// <summary>Goes back to the standard order of the roles (roadmap 3.11, D21).</summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ResetRoleOrderCommand : IRequest;

public sealed class ResetRoleOrderHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<ResetRoleOrderCommand>
{
    public async Task Handle(ResetRoleOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        SetAgencyConfigurationHandler.EnsureMayChange(SettingsCatalog.Get(ConfigurationKeys.RoleOrder), currentUser);
        var row = await db.AgencyConfigurations
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.RoleOrder, cancellationToken);
        if (row is null)
            return;
        row.SoftDelete(tenant.GetUserId());
        await db.SaveChangesAsync(cancellationToken);
    }
}

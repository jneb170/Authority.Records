using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Users;

namespace Modules.Records.Application.Roles.Commands.SetUserRoles;

/// <summary>
/// Sets a user's roles (roadmap 1.3 PR 7b, <c>PUT /api/v1/users/{id}/roles</c>): every role replaced, as the Users screen's
/// role list sends them. For a user the caller manages (one "User not found." for anyone else), under the rules of
/// <see cref="UserRoleAssignment"/>: nobody changes their own roles (D27); only the agency roles, spelled exactly; a role added
/// only where the caller holds <c>admin.users</c> and every permission it grants, in each of the user's agencies (D37, the
/// owner's Q1 of 13 December); restricted access given is recorded first (D27, Warn). Taking a role away is refused from a
/// user whose roles grant more than the caller holds in their agencies (Q2's comparison, restricted access aside; the owner's
/// ruling of 13 December, about 14:29, #705) and when it leaves one of the user's agencies with no administrator
/// (<see cref="LastAdministratorRule"/>); a demo account's roles are not changed while the demo runs (403 <c>DemoAccount</c>,
/// the same ruling). A change ends the user's sessions. The update request of user administration
/// (<c>PUT /api/v1/users/{id}</c>) gives its roles the same way.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record SetUserRolesCommand(Guid UserId, [property: AuditKeep] IReadOnlyList<string> Roles) : IRequest<Unit>;

public sealed class SetUserRolesCommandValidator : AbstractValidator<SetUserRolesCommand>
{
    public SetUserRolesCommandValidator()
    {
        RuleFor(x => x.UserId).NotEqual(Guid.Empty);
        RuleFor(x => x.Roles)
            .Must(r => r is not null && r.Any(role => !string.IsNullOrWhiteSpace(role))).WithMessage("At least one role is required.");
    }
}

public sealed class SetUserRolesHandler(
    IUserAccountAdministration users,
    IUserRoleStore store,
    UserRoleAssignment assignment,
    IAgencyRolePermissions roles,
    IAgencyDirectory agencies) : IRequestHandler<SetUserRolesCommand, Unit>
{
    public async Task<Unit> Handle(SetUserRolesCommand request, CancellationToken cancellationToken)
    {
        using var serialized = await LastAdministratorRule.SerializeAsync(cancellationToken);

        // Only a user the administrator manages: any other is "not found", before any refusal could say they exist.
        _ = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        var user = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();

        var change = await assignment.CheckAsync(user, UserAccountInputRules.Roles(request.Roles), user.Agencies, cancellationToken);
        if (!change.IsChange)
            return Unit.Value;

        await LastAdministratorRule.ThrowIfLeftWithoutAsync(store, roles, agencies, user, change.After, cancellationToken);
        await assignment.ApplyAsync(change, cancellationToken);
        return Unit.Value;
    }
}

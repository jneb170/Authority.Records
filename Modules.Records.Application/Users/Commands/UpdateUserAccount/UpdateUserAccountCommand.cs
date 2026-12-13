using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Users.Commands.UpdateUserAccount;

/// <summary>
/// Saves a user's account (classic B1a, <c>PUT /api/v1/users/{id}</c>) as the Users page's one Save does: names, e-mail,
/// active, home agency, agencies and roles, every field replaced (one left out is cleared, so send back what was read). The
/// user service keeps its rules: nobody changes their own roles (D27); a role or agency given must be one the administrator
/// holds there (D37); agencies outside the administrator's are kept as they are; changing the e-mail a reset goes to is held
/// to the account-takeover rule; restricted access given is recorded first; a change of access ends the user's sessions.
/// The roles are given and taken away as <c>SetUserRolesCommand</c> does (roadmap 1.3 PR 7b, <see cref="UserRoleAssignment"/>):
/// every rule is checked before anything is written, and the roles are written after the account. Only what no check can
/// foresee fails between the two (the warning row of restricted access given that cannot be written, 503; a change by
/// someone else meanwhile; a store error): the account is then saved and the roles are not, and the refusal says the grant
/// was not made, so saving again gives them. The warning row is not written ahead of the account, since the account's own
/// refusals (another user's e-mail address, an agency out of reach) would leave a row naming a grant never made. Deactivating is refused for one's own
/// account and for a user whose roles grant more than the administrator holds (the owner's Q6 and Q2 of 13 December, #702),
/// and so are reactivating such a user and taking a role away from them (the owner's ruling of 13 December, about 14:29,
/// #705), and a deactivation or a role taken away that leaves one of the user's agencies with no administrator
/// (<see cref="LastAdministratorRule"/>).
/// A demo account is not deactivated while the demo runs (the owner's ruling of 12 December), nor its e-mail address changed
/// (the owner's ruling of 13 December, #702): any address other than the one stored, surrounding spaces aside, a change of
/// letter case included (the stored address and user name would take the new casing); nor its roles changed (the ruling of
/// about 14:29, #705, by the role writer's check).
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record UpdateUserAccountCommand(
    Guid UserId,
    [property: AuditRedact(AuditMask.Omit)] string FirstName,
    [property: AuditRedact(AuditMask.Omit)] string LastName,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Email)] string Email,
    bool IsActive,
    Guid PrimaryAgencyId,
    [property: AuditKeep] IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> AgencyIds) : IRequest<Unit>;

public sealed class UpdateUserAccountCommandValidator : AbstractValidator<UpdateUserAccountCommand>
{
    public UpdateUserAccountCommandValidator()
    {
        RuleFor(x => x.UserId).NotEqual(Guid.Empty);
        this.AddAccountRules(x => x.FirstName, x => x.LastName, x => x.Email, x => x.PrimaryAgencyId, x => x.Roles, x => x.AgencyIds);
    }
}

public sealed class UpdateUserAccountHandler(
    IUserAccountAdministration users,
    IUserRoleStore store,
    UserRoleAssignment assignment,
    IAgencyRolePermissions roles,
    IAgencyDirectory agencies) : IRequestHandler<UpdateUserAccountCommand, Unit>
{
    public async Task<Unit> Handle(UpdateUserAccountCommand request, CancellationToken cancellationToken)
    {
        using var serialized = await LastAdministratorRule.SerializeAsync(cancellationToken);

        // Only a user the administrator manages: any other is "not found", before any refusal could say they exist.
        var current = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        var deactivating = current.IsActive && !request.IsActive;
        var emailChanged = !string.Equals(current.Email, request.Email.Trim(), StringComparison.Ordinal);
        if ((deactivating || emailChanged) && await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException(deactivating
                ? UserAccountRefusals.DemoAccountNotDeactivated
                : UserAccountRefusals.DemoAccountEmailNotChanged);

        var account = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
        if (deactivating)
        {
            // Not one's own account (Q6), nor one whose roles grant more than the administrator holds (Q2).
            assignment.ThrowIfOwnAccount(request.UserId, UserAccountRefusals.OwnDeactivation);
            await assignment.ThrowIfHoldsMoreAsync(account, UserRoleAssignmentRule.HoldsMore, cancellationToken);
        }
        else if (!current.IsActive && request.IsActive)
        {
            // Nor reactivated when their roles grant more (the owner's ruling of 13 December, about 14:29, #705): it would give
            // back everything those roles grant.
            await assignment.ThrowIfHoldsMoreAsync(account, UserRoleAssignmentRule.HoldsMoreReactivated, cancellationToken);
        }

        // The roles are checked before anything is written, in every agency the user may belong to after the save: those they
        // belong to now and those the body adds where the administrator holds admin.users (one outside is refused by the save).
        var desiredRoles = UserAccountInputRules.Roles(request.Roles);
        var requestedAgencies = UserAccountInputRules.Agencies(request.AgencyIds);
        var (_, reach) = await assignment.CallerAsync(cancellationToken);
        var agenciesAfter = account.Agencies
            .Concat(requestedAgencies.Append(request.PrimaryAgencyId).Where(reach.Contains))
            .Distinct()
            .ToList();
        var change = await assignment.CheckAsync(account, desiredRoles, agenciesAfter, cancellationToken);
        await LastAdministratorRule.ThrowIfLeftWithoutAsync(
            store, roles, agencies, account, change.After with { IsActive = request.IsActive }, cancellationToken);

        var refusals = await users.UpdateAsync(request.UserId, new UserAccountChanges(
            request.FirstName.Trim(),
            request.LastName.Trim(),
            request.Email.Trim(),
            request.IsActive,
            request.PrimaryAgencyId,
            requestedAgencies));

        // Past the check above, an agency refused is one the body names.
        UserAccountRefusals.ThrowIfAny(refusals, UserAccountRefusals.OutsideAgency.IsTheBodys);

        if (change.IsChange)
        {
            // Then the roles, checked again against the agencies the user now belongs to, which are also those the warning row
            // of restricted access given names.
            var saved = await store.FindAsync(request.UserId, cancellationToken) ?? throw UserAccountRefusals.NotFound();
            await assignment.ApplyAsync(await assignment.CheckAsync(saved, desiredRoles, saved.Agencies, cancellationToken), cancellationToken);
        }

        return Unit.Value;
    }
}

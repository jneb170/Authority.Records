using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Users.Commands.UpdateUserAccount;

/// <summary>
/// Saves a user's account (classic B1a, <c>PUT /api/v1/users/{id}</c>) as the Users page's one Save does: names, e-mail,
/// active, home agency, agencies and roles, every field replaced (one left out is cleared, so send back what was read). The
/// user service keeps its rules: nobody changes their own roles (D27); a role or agency given must be one the administrator
/// holds there (D37); agencies outside the administrator's are kept as they are; changing the e-mail a reset goes to is held
/// to the account-takeover rule; restricted access given is recorded first; a change of access ends the user's sessions.
/// Roles stay per account (classic retirement rulings, 9 December) until 1.3 PR 7b moves them into <c>SetUserRolesCommand</c>.
/// A demo account is not deactivated while the demo runs (the owner's ruling of 12 December), nor its e-mail address changed
/// (the owner's ruling of 13 December, #702): any address other than the one stored, surrounding spaces aside, a change of
/// letter case included (the stored address and user name would take the new casing).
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

public sealed class UpdateUserAccountHandler(IUserAccountAdministration users) : IRequestHandler<UpdateUserAccountCommand, Unit>
{
    public async Task<Unit> Handle(UpdateUserAccountCommand request, CancellationToken cancellationToken)
    {
        // Only a user the administrator manages: any other is "not found", before any refusal could say they exist.
        var current = await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
        var deactivating = current.IsActive && !request.IsActive;
        var emailChanged = !string.Equals(current.Email, request.Email.Trim(), StringComparison.Ordinal);
        if ((deactivating || emailChanged) && await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException(deactivating
                ? UserAccountRefusals.DemoAccountNotDeactivated
                : UserAccountRefusals.DemoAccountEmailNotChanged);

        var refusals = await users.UpdateAsync(request.UserId, new UserAccountChanges(
            request.FirstName.Trim(),
            request.LastName.Trim(),
            request.Email.Trim(),
            request.IsActive,
            request.PrimaryAgencyId,
            UserAccountInputRules.Roles(request.Roles),
            UserAccountInputRules.Agencies(request.AgencyIds)));

        // Past the check above, an agency refused is one the body names.
        UserAccountRefusals.ThrowIfAny(refusals, UserAccountRefusals.OutsideAgency.IsTheBodys);
        return Unit.Value;
    }
}

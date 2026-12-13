using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Commands.CreateUserAccount;

/// <summary>
/// Opens an account (classic B1a, <c>POST /api/v1/users</c>), as the Users page's Save does for a new user: in the
/// administrator's own jurisdiction (never one the body names), with a home agency and further agencies the administrator
/// belongs to (#118), and roles whose permissions the administrator holds in each of them (D37); restricted access given
/// under D27's Warn mode is recorded first. The application generates the password (roadmap 1.5, D14), answered once and
/// never kept readable; the user replaces it at the first sign-in, within 7 days.
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin)]
public sealed record CreateUserAccountCommand(
    [property: AuditRedact(AuditMask.Omit)] string FirstName,
    [property: AuditRedact(AuditMask.Omit)] string LastName,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Email)] string Email,
    Guid PrimaryAgencyId,
    [property: AuditKeep] IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> AgencyIds) : IRequest<CreatedUserAccount>;

/// <summary>
/// The new account and its temporary password, shown once (D14): the answer carries it, no audit row, log or later read
/// does. Its <see cref="object.ToString"/> leaves the password out.
/// </summary>
public sealed record CreatedUserAccount(Guid Id, string TemporaryPassword) : IAuditSubjects
{
    /// <summary>The account made, so a create's row names it as the administration proxy's row did.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.User, Id)];

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Id = {Id}, TemporaryPassword = (withheld)");
        return true;
    }
}

public sealed class CreateUserAccountCommandValidator : AbstractValidator<CreateUserAccountCommand>
{
    public CreateUserAccountCommandValidator() =>
        this.AddAccountRules(x => x.FirstName, x => x.LastName, x => x.Email, x => x.PrimaryAgencyId, x => x.Roles, x => x.AgencyIds);
}

public sealed class CreateUserAccountHandler(IUserAccountAdministration users, ITenantProvider tenantProvider)
    : IRequestHandler<CreateUserAccountCommand, CreatedUserAccount>
{
    public async Task<CreatedUserAccount> Handle(CreateUserAccountCommand request, CancellationToken cancellationToken)
    {
        var created = await users.CreateAsync(new NewUserAccount(
            request.FirstName.Trim(),
            request.LastName.Trim(),
            request.Email.Trim(),
            tenantProvider.GetJurisdictionId(),
            request.PrimaryAgencyId,
            UserAccountInputRules.Roles(request.Roles),
            UserAccountInputRules.Agencies(request.AgencyIds)));

        // A body naming an agency that is not the administrator's to grant is refused (403), not "not found": no user is named.
        UserAccountRefusals.ThrowIfAny(created.Refusals, UserAccountRefusals.OutsideAgency.IsTheBodys);
        return created is { UserId: { } id, TemporaryPassword: { } password }
            ? new CreatedUserAccount(id, password)
            : throw new InvalidOperationException("The account could not be created. Try again.");
    }
}

using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Users.Commands.SetUserAffiliation;

/// <summary>
/// Says whether one of the agency's people is agency personnel or not (roadmap 1.3R PR 5c, R27; CJIS IA-4(4)), or, with null, takes
/// back what was said. In the agency the caller works in alone: an officer of one may be another's contractor. It gives and takes no
/// access, so it is not held to what the caller holds, as a role is. Nobody marks themselves, since an audit reads the marker, nor is a
/// demo account marked while the demo runs. A person the caller does not manage, or who is not of the agency, is "User not found.".
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record SetUserAffiliationCommand(Guid UserId, UserAffiliation? Affiliation) : IRequest;

public sealed class SetUserAffiliationCommandValidator : AbstractValidator<SetUserAffiliationCommand>
{
    public SetUserAffiliationCommandValidator()
    {
        RuleFor(c => c.UserId).NotEqual(Guid.Empty);
        RuleFor(c => c.Affiliation).IsInEnum();
    }
}

public sealed class SetUserAffiliationHandler(
    ITenantProvider tenant,
    RoleAssignmentRequests people,
    IUserAccountAdministration users,
    UserRoleAssignment rules,
    LastAdministratorRule administrators,
    IUserAffiliations affiliations) : IRequestHandler<SetUserAffiliationCommand>
{
    public async Task Handle(SetUserAffiliationCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        // In the turn every save of a person's account takes: somebody taken out of the agency meanwhile is not marked there after all,
        // and that save does not meet this one's change half way.
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        if (await people.FindUserAsync(agencyId, request.UserId, cancellationToken) is null)
            throw UserAccountRefusals.NotFound();
        if (await users.IsProtectedDemoAccountAsync(request.UserId))
            throw new DemoAccountRefusedException(UserAccountRefusals.DemoAccountAffiliationNotChanged);
        rules.ThrowIfOwnAccount(request.UserId, UserAccountRefusals.OwnAffiliation);

        await affiliations.SetAsync(agencyId, request.UserId, request.Affiliation, cancellationToken);
    }
}

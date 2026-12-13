using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Users.Queries.GetManagedUser;

/// <summary>
/// One user the administrator manages (classic B1a, <c>GET /api/v1/users/{id}</c>). A user who is missing, shares none of
/// the administrator's agencies, or has no home agency (managed by Super users only, D37) is "User not found." alike: the
/// user service's own read checks no boundary, so this request asks for the manageable user (as the service's
/// <c>CanManageUserAsync</c> decides for a change).
/// </summary>
[RequiresPermission(Permissions.AdminUsers)]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record GetManagedUserQuery(Guid UserId) : IRequest<ManagedUserDto>;

public sealed class GetManagedUserQueryValidator : AbstractValidator<GetManagedUserQuery>
{
    public GetManagedUserQueryValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class GetManagedUserHandler(IUserAccountAdministration users) : IRequestHandler<GetManagedUserQuery, ManagedUserDto>
{
    public async Task<ManagedUserDto> Handle(GetManagedUserQuery request, CancellationToken cancellationToken) =>
        await users.FindManageableAsync(request.UserId) ?? throw UserAccountRefusals.NotFound();
}

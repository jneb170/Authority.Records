using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Narratives.Templates;

/// <summary>Somebody who was a jurisdiction administrator, and how many narrative templates of their own they left; never what one is called or says.</summary>
/// <param name="Jurisdiction">The name of the account's jurisdiction; null when that is gone.</param>
public sealed record FormerAdministratorTemplatesDto(Guid UserId, string Name, string Email, string? Jurisdiction, int Count) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, UserId);
}

/// <summary>
/// The people with no home agency who no longer write reports and left narrative templates of their own (roadmap 3.11, D32), in every
/// jurisdiction, for Super. An agency's administrator clears the templates of its own people
/// (<see cref="DeleteUserNarrativeTemplatesCommand"/>) and never manages an account with no home agency (1.3, D37), so nobody else can
/// clear these. Needs <c>super.jurisdictions</c>, with which Super makes and unmakes jurisdiction administrators.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[Audited(AuditKind.Admin)]
public sealed record GetFormerAdministratorTemplatesQuery : IRequest<IReadOnlyList<FormerAdministratorTemplatesDto>>;

public sealed class GetFormerAdministratorTemplatesHandler(
    IUserRoleStore store, IAgencyRolePermissions roles, IUserOrganization organization, IPeoplesOwnTemplates templates)
    : IRequestHandler<GetFormerAdministratorTemplatesQuery, IReadOnlyList<FormerAdministratorTemplatesDto>>
{
    public async Task<IReadOnlyList<FormerAdministratorTemplatesDto>> Handle(GetFormerAdministratorTemplatesQuery request, CancellationToken cancellationToken)
    {
        var left = (await store.GetAccountsWithoutHomeAgencyAsync(cancellationToken)).Where(a => !Departed.StillWrites(a.Account, roles, organization)).ToList();
        var counts = await templates.CountsAsync([.. left.Select(a => a.Account.UserId)], cancellationToken);
        return
        [
            .. left.Where(a => counts.ContainsKey(a.Account.UserId))
                .Select(a => new FormerAdministratorTemplatesDto(a.Account.UserId, a.Name, a.Email, a.Jurisdiction, counts[a.Account.UserId]))
                .OrderBy(a => a.Jurisdiction, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.UserId),
        ];
    }
}

/// <summary>
/// Super deletes, unread and for good, the narrative templates that somebody with no home agency left. Refused while they still write
/// reports, and for anybody with a home agency, whose administrator does it: to this request they are not there.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.User, SubjectKey = nameof(UserId))]
public sealed record DeleteFormerAdministratorTemplatesCommand(Guid UserId) : IRequest;

public sealed class DeleteFormerAdministratorTemplatesValidator : AbstractValidator<DeleteFormerAdministratorTemplatesCommand>
{
    public DeleteFormerAdministratorTemplatesValidator() => RuleFor(x => x.UserId).NotEqual(Guid.Empty);
}

public sealed class DeleteFormerAdministratorTemplatesHandler(
    IUserRoleStore store, IAgencyRolePermissions roles, IUserOrganization organization, IPeoplesOwnTemplates templates)
    : IRequestHandler<DeleteFormerAdministratorTemplatesCommand>
{
    public async Task Handle(DeleteFormerAdministratorTemplatesCommand request, CancellationToken cancellationToken)
    {
        var account = await store.FindAsync(request.UserId, cancellationToken);
        if (account is null || account.HomeAgencyId != Guid.Empty)
            throw UserAccountRefusals.NotFound();
        if (Departed.StillWrites(account, roles, organization))
            throw new DomainException(Departed.StillWritesCode,
                "This person can still write reports, so their narrative templates are theirs to delete. Take their Admin role away first if they have left.");
        await templates.DeleteAllAsync(request.UserId, cancellationToken);
    }
}

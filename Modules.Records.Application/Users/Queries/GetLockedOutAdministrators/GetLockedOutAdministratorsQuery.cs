using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Users.Queries.GetLockedOutAdministrators;

/// <summary>
/// An administrator who is locked out, as a Super user is shown them: who they are, the names of their agencies and whether
/// their temporary password ran out, and nothing of any agency's records.
/// </summary>
/// <param name="Agencies">The agencies they belong to, by name; none for a jurisdiction administrator who has set none up.</param>
/// <param name="HasHomeAgency">False for a jurisdiction administrator.</param>
/// <param name="CanUnlock">False when another administrator can unlock them, so a Super user may not.</param>
/// <param name="TemporaryPasswordExpired">Unlocking alone does not let them sign in: their temporary password has run out.</param>
public sealed record LockedOutAdministratorDto(
    Guid UserId, string Name, string Email, IReadOnlyList<string> Agencies, bool HasHomeAgency, bool CanUnlock,
    bool TemporaryPasswordExpired) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.User, UserId);
}

/// <summary>
/// The administrators of one jurisdiction and its agencies who are locked out, by name, for the Super page that lists the jurisdiction's
/// administrators (roadmap 1.5; <see cref="LockedOutAdministratorRule"/>). Somebody locked out who is no administrator is not on it.
/// Needs <c>super.jurisdictions</c>, as that page does.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[Audited(AuditKind.Admin)]
public sealed record GetLockedOutAdministratorsQuery(Guid JurisdictionId) : IRequest<IReadOnlyList<LockedOutAdministratorDto>>;

public sealed class GetLockedOutAdministratorsValidator : AbstractValidator<GetLockedOutAdministratorsQuery>
{
    public GetLockedOutAdministratorsValidator() => RuleFor(x => x.JurisdictionId).NotEqual(Guid.Empty);
}

public sealed class GetLockedOutAdministratorsHandler(
    IAccountLockouts lockouts, IUserRoleStore store, LockedOutAdministratorRule rule, IAgencyDirectory agencies)
    : IRequestHandler<GetLockedOutAdministratorsQuery, IReadOnlyList<LockedOutAdministratorDto>>
{
    public async Task<IReadOnlyList<LockedOutAdministratorDto>> Handle(GetLockedOutAdministratorsQuery request, CancellationToken cancellationToken)
    {
        var listed = new List<LockedOutAdministratorDto>();
        foreach (var locked in await lockouts.GetLockedOutAsync(request.JurisdictionId, cancellationToken))
        {
            if (await store.FindAsync(locked.UserId, cancellationToken) is not { } account)
                continue;
            var answer = await rule.CheckAsync(account, cancellationToken);
            if (answer == SuperUnlock.NotAnAdministrator)
                continue;

            var names = new List<string>();
            foreach (var agencyId in account.Agencies)
            {
                if (await agencies.FindAsync(agencyId, cancellationToken) is { } agency)
                    names.Add(agency.Name);
            }
            listed.Add(new LockedOutAdministratorDto(locked.UserId, locked.Name, locked.Email,
                [.. names.Order(StringComparer.OrdinalIgnoreCase)], account.HomeAgencyId != Guid.Empty, answer == SuperUnlock.Allowed,
                locked.TemporaryPasswordExpired));
        }
        return listed;
    }
}

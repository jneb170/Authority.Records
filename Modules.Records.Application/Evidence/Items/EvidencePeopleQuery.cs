using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Evidence.Items;

/// <summary>
/// The agency's users an evidence act may name, for the screens' pickers (roadmap 1.11 PR 9): the active members who hold
/// <c>evidence.intake</c> and <c>evidence.read</c>, as <see cref="EvidencePeople"/> asks of a witness or a person an item goes
/// to, each marked <see cref="EvidencePersonOptionDto.IsCustodian"/> when they hold <c>evidence.custody</c> too, as it asks of a
/// custodian a submission is handed to. The caller is left out: no act names the person recording it (a custodian checking an
/// item out to themselves names no one). The directory leaves out the demo's visitor accounts, so they are not offered, as an
/// act would refuse them. Whether a person may see a given item (D24, an item from a restricted report) is still checked when
/// the act is recorded, in the same words whatever the cause.
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetEvidencePeopleQuery : IRequest<IReadOnlyList<EvidencePersonOptionDto>>;

/// <param name="UserId">The user's id, as an act names them.</param>
/// <param name="Name">Their name; "User without a name" for an account with none set, never its email.</param>
/// <param name="IsCustodian">Whether they also hold <c>evidence.custody</c>, so a submission may be handed to them.</param>
public sealed record EvidencePersonOptionDto(Guid UserId, string Name, bool IsCustodian);

public sealed class GetEvidencePeopleHandler(ITenantProvider tenant, IUserDirectory directory, IAgencyRolePermissions roles)
    : IRequestHandler<GetEvidencePeopleQuery, IReadOnlyList<EvidencePersonOptionDto>>
{
    public async Task<IReadOnlyList<EvidencePersonOptionDto>> Handle(GetEvidencePeopleQuery request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var me = tenant.GetUserId();
        var people = new List<EvidencePersonOptionDto>();
        foreach (var user in await directory.GetAgencyUsersAsync(agencyId, cancellationToken))
        {
            if (!user.IsActive || user.UserId == me)
                continue;
            bool IsInRole(string role) => user.Roles.Contains(role, StringComparer.Ordinal);
            if (!roles.IsGranted(agencyId, user.UserId, Permissions.EvidenceIntake, IsInRole)
                || !roles.IsGranted(agencyId, user.UserId, Permissions.EvidenceRead, IsInRole))
                continue;
            people.Add(new EvidencePersonOptionDto(user.UserId, OrganizationDtos.ShownName(user, managesUsers: false),
                roles.IsGranted(agencyId, user.UserId, Permissions.EvidenceCustody, IsInRole)));
        }
        return [.. people.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.UserId)];
    }
}

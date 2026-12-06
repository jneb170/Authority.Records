using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Queries.GetCaseAssignees;

/// <summary>
/// People in the signed-in user's agency who can be made primary investigator or given a case
/// task. The signed-in user is always offered (as "You") when they can hold cases, even if the
/// directory leaves them out. Open to everyone who can assign tasks, since an investigator hands
/// tasks to colleagues.
/// </summary>
[ScopeCheckedInHandler("Names no record: it lists the agency's users a case or a task can be given to.")]
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Reference)]
public sealed record GetCaseAssigneesQuery : IRequest<IReadOnlyList<CaseAssigneeDto>>;

public sealed class GetCaseAssigneesHandler(
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory,
    IUserLookupService users) : IRequestHandler<GetCaseAssigneesQuery, IReadOnlyList<CaseAssigneeDto>>
{
    public const string SelfRole = "You";

    public async Task<IReadOnlyList<CaseAssigneeDto>> Handle(GetCaseAssigneesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        var list = (await directory.GetAssigneesAsync(agencyId, cancellationToken)).ToList();

        var me = tenantProvider.GetUserId();
        var mine = list.FindIndex(a => a.UserId == me);
        if (mine >= 0)
        {
            var self = list[mine];
            list.RemoveAt(mine);
            list.Insert(0, self with { Role = SelfRole });
        }
        else if (me != Guid.Empty && await directory.CanHoldCasesAsync(me, agencyId, cancellationToken))
        {
            var name = await users.GetDisplayNameAsync(me, cancellationToken) ?? "Me";
            list.Insert(0, new CaseAssigneeDto(me, name, SelfRole));
        }

        return list;
    }
}

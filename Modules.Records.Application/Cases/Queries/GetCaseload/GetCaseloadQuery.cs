using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Queries.GetCaseAssignees;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCaseload;

/// <summary>
/// Open caseload per person who can hold cases, including people with none, so a supervisor sees
/// who has room. Counts, not a ranking: case mix differs too much between units for comparison.
/// </summary>
[ScopeCheckedInHandler("Counts only the cases the supervisor's case.supervise scope covers.")]
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.List)]
public sealed record GetCaseloadQuery : IRequest<IReadOnlyList<CaseloadRowDto>>;

public sealed class GetCaseloadHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    ICurrentUserContext currentUser) : IRequestHandler<GetCaseloadQuery, IReadOnlyList<CaseloadRowDto>>
{
    public async Task<IReadOnlyList<CaseloadRowDto>> Handle(GetCaseloadQuery request, CancellationToken cancellationToken)
    {
        // Counts of cases are a read of them (roadmap 1.3): zeros would say nobody holds any.
        CaseCommandSupport.EnsureCanReadCases(db.Access);
        var agencyId = tenantProvider.GetAgencyId();
        var suspended = nameof(CaseStatus.Suspended);
        var closed = nameof(CaseStatus.Closed);

        var open = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereVisibleTo(db.Access)
            // Only the cases the supervisor's case.supervise reaches (roadmap 1.3, PR 5).
            .WhereCaseInScope(db.Access, db.Access.ScopeFor(Permissions.CaseSupervise), c => c.IncidentId, c => c.AssignedUnitId)
            .Listed()
            .Where(c => c.PrimaryInvestigatorUserId != null && c.Status != suspended && c.Status != closed)
            .ToListAsync(cancellationToken);

        var assignees = await directory.GetAssigneesAsync(agencyId, cancellationToken);
        var managesUsers = currentUser.HasPermission(Permissions.AdminUsers);
        var people = assignees.ToDictionary(a => a.UserId, a => CaseAssigneeNames.Shown(a.DisplayName, managesUsers));

        // Someone who left or changed role, or is not listed, can still hold open cases; they must stay visible.
        var missing = open.Select(o => o.PrimaryInvestigatorUserId!.Value).Distinct().Where(id => !people.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var names = await users.GetDisplayNamesAsync(missing, cancellationToken);
            foreach (var id in missing)
            {
                if (!names.TryGetValue(id, out var listed))
                {
                    people[id] = "Unknown user";
                    continue;
                }
                var name = CaseAssigneeNames.Shown(listed, managesUsers);
                if (await directory.CanHoldCasesAsync(id, agencyId, cancellationToken))
                    people[id] = name;
                else
                    people[id] = $"{name} (cannot hold cases)";
            }
        }

        var clock = await CaseCommandSupport.GetClockAsync(db, agencyId, DateTime.UtcNow, cancellationToken);
        var now = clock.NowUtc;
        var active = nameof(CaseStatus.Active);
        var stalledCutoff = clock.StalledCutoffUtc;
        return people
            .Select(p =>
            {
                var mine = open.Where(o => o.PrimaryInvestigatorUserId == p.Key).ToList();
                return new CaseloadRowDto(
                    p.Key,
                    p.Value,
                    Active: mine.Count(o => o.Status == active),
                    Pending: mine.Count(o => o.Status != active),
                    Total: mine.Count,
                    OldestDays: mine.Count == 0 ? 0 : (int)(now - mine.Min(o => o.OpenedAtUtc)).TotalDays,
                    Stalled: mine.Count(o =>
                        (o.LastActivityAtUtc is null || o.LastActivityAtUtc < stalledCutoff) &&
                        (o.AssignedAtUtc is null || o.AssignedAtUtc < stalledCutoff)),
                    Overdue: mine.Count(o => CaseListMapper.OverdueSince(o, clock) is not null));
            })
            .OrderByDescending(r => r.Total)
            .ThenBy(r => r.InvestigatorName, StringComparer.OrdinalIgnoreCase)
            // Rows that read the same are not left in the directory's order, which is by the email of an account with no name.
            .ThenBy(r => r.InvestigatorUserId)
            .ToList();
    }
}

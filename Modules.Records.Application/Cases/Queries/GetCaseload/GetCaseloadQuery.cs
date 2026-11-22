using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCaseload;

/// <summary>
/// Open caseload per person who can hold cases, including people with none, so a supervisor sees
/// who has room. Counts, not a ranking: case mix differs too much between units for comparison.
/// </summary>
[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record GetCaseloadQuery : IRequest<IReadOnlyList<CaseloadRowDto>>;

public sealed class GetCaseloadHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory,
    IUserLookupService users) : IRequestHandler<GetCaseloadQuery, IReadOnlyList<CaseloadRowDto>>
{
    public async Task<IReadOnlyList<CaseloadRowDto>> Handle(GetCaseloadQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        var suspended = nameof(CaseStatus.Suspended);
        var closed = nameof(CaseStatus.Closed);

        var open = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereAgencyScoped(agencyId)
            .Where(c => c.PrimaryInvestigatorUserId != null && c.Status != suspended && c.Status != closed)
            .Select(c => new { InvestigatorId = c.PrimaryInvestigatorUserId!.Value, c.Status, c.OpenedAtUtc, c.LastActivityAtUtc, c.AssignedAtUtc })
            .ToListAsync(cancellationToken);

        var assignees = await directory.GetAssigneesAsync(agencyId, cancellationToken);
        var people = assignees.ToDictionary(a => a.UserId, a => a.DisplayName);

        // Someone who left or changed role, or is not listed, can still hold open cases; they must stay visible.
        var missing = open.Select(o => o.InvestigatorId).Distinct().Where(id => !people.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var names = await users.GetDisplayNamesAsync(missing, cancellationToken);
            foreach (var id in missing)
            {
                if (!names.TryGetValue(id, out var name))
                    people[id] = "Unknown user";
                else if (await directory.CanHoldCasesAsync(id, agencyId, cancellationToken))
                    people[id] = name;
                else
                    people[id] = $"{name} (cannot hold cases)";
            }
        }

        var now = DateTime.UtcNow;
        var active = nameof(CaseStatus.Active);
        var stalledCutoff = now.AddDays(-await CaseCommandSupport.GetStalledAfterDaysAsync(db, agencyId, cancellationToken));
        return people
            .Select(p =>
            {
                var mine = open.Where(o => o.InvestigatorId == p.Key).ToList();
                return new CaseloadRowDto(
                    p.Key,
                    p.Value,
                    Active: mine.Count(o => o.Status == active),
                    Pending: mine.Count(o => o.Status != active),
                    Total: mine.Count,
                    OldestDays: mine.Count == 0 ? 0 : (int)(now - mine.Min(o => o.OpenedAtUtc)).TotalDays,
                    Stalled: mine.Count(o =>
                        (o.LastActivityAtUtc is null || o.LastActivityAtUtc < stalledCutoff) &&
                        (o.AssignedAtUtc is null || o.AssignedAtUtc < stalledCutoff)));
            })
            .OrderByDescending(r => r.Total)
            .ThenBy(r => r.InvestigatorName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

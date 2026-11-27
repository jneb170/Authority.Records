using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;

namespace Modules.Records.Application.Incidents.Queries.SearchIncidents;

/// <summary>
/// One page of the active agency's incidents whose record number, incident number, description, CFS number or local
/// number contain <paramref name="Term"/>, newest record number first. The search modal and
/// <c>GET /api/v1/incidents/search</c> both send it, so both get the same page limit
/// (<see cref="ListPaging.MaxPageSize"/>) and neither can read the agency's incidents in one response.
/// </summary>
/// <param name="Term">
/// What to look for. Empty or whitespace matches every incident, so the first page is the agency's newest incidents:
/// what someone attaching an arrest to the report they just wrote wants to see. Paging through it shows nothing the
/// Incidents list (<see cref="GetIncidentsPageQuery"/>, the same permission) does not: the list leaves archived reports
/// out until its status filter asks for them, and the search includes them.
/// </param>
/// <remarks>
/// Unlike the Incidents list, the search includes archived reports, so <see cref="IncidentsPage.HiddenArchivedCount"/>
/// is always zero.
/// </remarks>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.Search)]
/// <param name="ExcludeVoidedAndArchived">
/// Leave out voided and archived incidents (1.25 PR 15): what a picker that links an arrest or a citation to an incident
/// asks, since neither is linked to such an incident (<c>IncidentLinkRules</c>). False keeps them, as the search always
/// has.
/// </param>
public sealed record SearchIncidentsQuery(
    [property: AuditRedact(AuditMask.FreeText)] string? Term,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    bool ExcludeVoidedAndArchived = false)
    : IRequest<IncidentsPage>;

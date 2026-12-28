using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;

namespace Modules.Records.Application.DemoVisits;

/// <summary>One visit to the public demo, from the demo button to the last thing done in it.</summary>
/// <param name="StartedUtc">When the visitor came in.</param>
/// <param name="LastActiveUtc">The latest sign of them, to about a minute: how long they stayed, never what they opened.</param>
/// <param name="Roles">The roles they took, in the order they took them ("Supervisor, Patrol officer").</param>
/// <param name="Address">Where the visit came from; null when the server could not tell.</param>
/// <param name="City">Roughly where that address is; null, as the two below, when not known, or not looked up yet.</param>
public sealed record DemoVisitDto(
    Guid Id, DateTime StartedUtc, DateTime LastActiveUtc, string Roles, string? Address, string? City, string? Region, string? Country);

/// <param name="Visits">The page asked for.</param>
/// <param name="VisitorsLastSevenDays">Visits begun in the last seven days, this project's own checks left out whichever were asked for.</param>
/// <param name="AutomaticChecks">How many of the visits kept are those checks.</param>
public sealed record DemoVisitsDto(PagedResult<DemoVisitDto> Visits, int VisitorsLastSevenDays, int AutomaticChecks);

/// <summary>
/// Who has tried the public demo, for the installation's operator. The visitors' addresses are in it, so it needs what the log of every
/// sign-in needs, <c>super.audit-read</c>: no role of an agency holds it, and so no visitor of the demo.
/// </summary>
/// <param name="Automatic">This project's own checks of the site, which come in by the same button, instead of the visitors.</param>
[RequiresPermission(Permissions.SuperAuditRead)]
[Audited(AuditKind.Admin)]
public sealed record GetDemoVisitsQuery(bool Automatic = false, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize) : IRequest<DemoVisitsDto>;

public sealed class GetDemoVisitsValidator : AbstractValidator<GetDemoVisitsQuery>
{
    public GetDemoVisitsValidator() => this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
}

public sealed class GetDemoVisitsHandler(IDemoVisitLog visits) : IRequestHandler<GetDemoVisitsQuery, DemoVisitsDto>
{
    public Task<DemoVisitsDto> Handle(GetDemoVisitsQuery request, CancellationToken cancellationToken) =>
        visits.ReadAsync(request.Automatic, request.PageNumber, request.PageSize, cancellationToken);
}

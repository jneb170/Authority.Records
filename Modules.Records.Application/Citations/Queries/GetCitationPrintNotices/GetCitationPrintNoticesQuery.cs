using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationPrintNotices;

/// <summary>
/// The legal notices the active agency's printed citation carries, from its state
/// (<see cref="StateProfile"/>): in Texas, the notice about alternatives to paying the full fine and costs
/// (CCP art. 14.06(b)(4), worded by the agency's <see cref="ConfigurationKeys.CitationFineAlternativesNotice"/>
/// or the state default) and the firearm admonishment (art. 14.06(b)(5), fixed by law). Both are null
/// outside Texas, so another state's citation never carries a Texas notice.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.Reference)]
public sealed record GetCitationPrintNoticesQuery : IRequest<CitationPrintNoticesDto>;

/// <summary>Notices printed on a citation; a null notice is not printed.</summary>
public sealed record CitationPrintNoticesDto(string? FineAlternatives, string? FirearmAdmonishment)
{
    public static CitationPrintNoticesDto None { get; } = new(null, null);
}

public sealed class GetCitationPrintNoticesHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<GetCitationPrintNoticesQuery, CitationPrintNoticesDto>
{
    public async Task<CitationPrintNoticesDto> Handle(GetCitationPrintNoticesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            return CitationPrintNoticesDto.None;

        var state = (await AgencyStateSettings.GetAsync(db, agencyId, cancellationToken)).State;
        var configured = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.CitationFineAlternativesNotice)
            .Select(c => c.Value)
            .FirstOrDefaultAsync(cancellationToken);

        return new CitationPrintNoticesDto(state.CitationFineAlternativesNotice(configured), state.CitationFirearmAdmonishment);
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;

public sealed class GetIncidentByRecordNumberHandler : IRequestHandler<GetIncidentByRecordNumberQuery, IncidentDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetIncidentByRecordNumberHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IncidentDto?> Handle(GetIncidentByRecordNumberQuery request, CancellationToken cancellationToken)
    {
        var rm = await _dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .FirstOrDefaultAsync(i => i.RecordNumber == request.RecordNumber, cancellationToken);

        var incident = rm?.ToDto(_dbContext.Access);
        if (incident is not null)
            incident = incident with { Officers = await OfficersOfRecordReader.ForIncidentAsync(_dbContext, incident.Id, cancellationToken) };
        if (incident is not null && !request.AsRecorded)
            incident = incident with { Areas = await ReportAreaReader.OfReportAsync(_dbContext, RestrictableRecordTypes.Incident, incident.Id, cancellationToken) };
        // The type a draft began from (4.13 entry by type, E5), for the draft's own screen and never for a copy read as recorded.
        if (incident is not null && !request.AsRecorded)
            incident = incident with { EntryType = await EntryTypes.IncidentEntryTypeReader.OfDraftAsync(_dbContext, incident, cancellationToken) };
        // Victim pseudonyms (roadmap 1.27): the description and reasons as the caller may see them, and for one who sees the
        // true name, the description as corrected.
        return request.AsRecorded
            ? incident
            : await ScreenPseudonyms.IncidentAsync(_dbContext, _currentUser, incident, cancellationToken, forEdit: true);
    }
}

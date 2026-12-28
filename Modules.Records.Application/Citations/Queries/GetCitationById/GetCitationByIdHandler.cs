using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationById;

public sealed class GetCitationByIdHandler : IRequestHandler<GetCitationByIdQuery, CitationDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetCitationByIdHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<CitationDto?> Handle(GetCitationByIdQuery request, CancellationToken cancellationToken)
    {
        var rm = await _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .FirstOrDefaultAsync(c => c.Id == request.CitationId, cancellationToken);

        if (rm is null)
            return null;

        var citation = (await CitationDtoMapper.ToDtosAsync([rm], _dbContext, _currentUser, cancellationToken, request.AsRecorded)).Single();
        return request.AsRecorded
            ? citation
            : citation with { Areas = await ReportAreaReader.OfReportAsync(_dbContext, RestrictableRecordTypes.Citation, citation.Id, cancellationToken) };
    }
}

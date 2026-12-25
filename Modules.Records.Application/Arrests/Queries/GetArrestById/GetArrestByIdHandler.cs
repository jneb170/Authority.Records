using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Queries.GetArrestById;

public sealed class GetArrestByIdHandler : IRequestHandler<GetArrestByIdQuery, ArrestDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetArrestByIdHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<ArrestDto?> Handle(GetArrestByIdQuery request, CancellationToken cancellationToken)
    {
        var rm = await _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .FirstOrDefaultAsync(a => a.Id == request.ArrestId, cancellationToken);

        if (rm is null)
            return null;

        var arrest = (await ArrestDtoMapper.ToDtosAsync([rm], _dbContext, _currentUser, cancellationToken, request.AsRecorded)).Single();
        // Post-MVP item 1, PR 2: the arrest's officers of record.
        arrest = arrest with { Officers = await OfficersOfRecordReader.ForArrestAsync(_dbContext, arrest.Id, cancellationToken) };
        return request.AsRecorded
            ? arrest
            : arrest with { Areas = await ReportAreaReader.OfReportAsync(_dbContext, RestrictableRecordTypes.Arrest, arrest.Id, cancellationToken) };
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;

public sealed class GetArrestByRecordNumberHandler : IRequestHandler<GetArrestByRecordNumberQuery, ArrestDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetArrestByRecordNumberHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<ArrestDto?> Handle(GetArrestByRecordNumberQuery request, CancellationToken cancellationToken)
    {
        var rm = await _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .FirstOrDefaultAsync(a => a.RecordNumber == request.RecordNumber, cancellationToken);

        if (rm is null)
            return null;

        var arrest = (await ArrestDtoMapper.ToDtosAsync([rm], _dbContext, _currentUser, cancellationToken)).Single();
        // Post-MVP item 1, PR 2: the arrest's officers of record.
        return arrest with
        {
            Officers = await OfficersOfRecordReader.ForArrestAsync(_dbContext, arrest.Id, cancellationToken),
            Areas = await ReportAreaReader.OfReportAsync(_dbContext, RestrictableRecordTypes.Arrest, arrest.Id, cancellationToken),
        };
    }
}

using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands.GenerateCitationNum;

public sealed class GenerateCitationNumHandler : IRequestHandler<GenerateCitationNumCommand, string>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly TimeProvider _time;

    public GenerateCitationNumHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<string> Handle(GenerateCitationNumCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before generating a citation number.");
        return await RecordNumbers.TakeNextAsync(
            _dbContext, jurisdictionId, agencyId, InvolvementOwnerTypes.Citation, _time.GetUtcNow().UtcDateTime, cancellationToken);
    }
}

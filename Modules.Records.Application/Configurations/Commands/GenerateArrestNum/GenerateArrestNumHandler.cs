using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Commands.GenerateArrestNum;

public sealed class GenerateArrestNumHandler : IRequestHandler<GenerateArrestNumCommand, string>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly TimeProvider _time;

    public GenerateArrestNumHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<string> Handle(GenerateArrestNumCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Select an active agency before generating an arrest number.");
        return await RecordNumbers.TakeNextAsync(
            _dbContext, jurisdictionId, agencyId, InvolvementOwnerTypes.Arrest, _time.GetUtcNow().UtcDateTime, cancellationToken);
    }
}

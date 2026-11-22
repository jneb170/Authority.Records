using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateReportPerson;

public sealed class UpdateReportPersonHandler : IRequestHandler<UpdateReportPersonCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UpdateReportPersonHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UpdateReportPersonCommand request, CancellationToken cancellationToken)
    {
        var involvement = await ReportPersonRules.FindAsync(_dbContext, request.InvolvementId, cancellationToken);
        await ReportPersonRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, replacingCopy: false, cancellationToken);

        involvement.UpdatePersonDetails(
            request.StatementTaken,
            request.EstimatedAgeLow,
            request.EstimatedAgeHigh,
            request.DescriptionAtTime,
            _tenantProvider.GetUserId());

        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
    }
}

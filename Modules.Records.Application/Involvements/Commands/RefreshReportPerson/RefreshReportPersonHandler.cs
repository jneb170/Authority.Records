using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.RefreshReportPerson;

public sealed class RefreshReportPersonHandler : IRequestHandler<RefreshReportPersonCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public RefreshReportPersonHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(RefreshReportPersonCommand request, CancellationToken cancellationToken)
    {
        // The report's copy is replaced with the name record's details (roadmap 1.3, 1.25 slice F): a reader of names
        // only, as the page's Refresh compares the copy with the record. Asked first, so the refusal is the same for any id.
        if (!_dbContext.Access.CanReadNames)
            throw new UnauthorizedAccessException($"You need {Permissions.NameRead} to refresh a person from the name index.");

        var involvement = await ReportPersonRules.FindAsync(_dbContext, request.InvolvementId, cancellationToken);
        await ReportPersonRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, replacingCopy: true, cancellationToken);

        var name = await _dbContext.Names.AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == involvement.NameId, cancellationToken)
            ?? throw new InvalidOperationException("The name record has been deleted, so there is nothing to refresh the report's copy from.");

        involvement.RefreshSnapshot(
            name,
            await ReportPersonRules.PrimaryAddressAsync(_dbContext, name, cancellationToken),
            _tenantProvider.GetUserId());

        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
    }
}

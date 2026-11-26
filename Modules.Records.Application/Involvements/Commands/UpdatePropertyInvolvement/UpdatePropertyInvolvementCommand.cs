using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;

/// <summary>
/// Saves what a report says about a property item: quantity, total value or unknown, whose estimate,
/// where, remarks and drug lines. A save replaces every fact it carries, drug lines included. The
/// role and date change through <c>UpdateInvolvementCommand</c>.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
public sealed record UpdatePropertyInvolvementCommand(Guid InvolvementId, ReportPropertyFactsInput Facts) : IRequest;

public sealed class UpdatePropertyInvolvementCommandValidator : AbstractValidator<UpdatePropertyInvolvementCommand>
{
    public UpdatePropertyInvolvementCommandValidator()
    {
        RuleFor(x => x.InvolvementId).NotEmpty();
        RuleFor(x => x.Facts).NotNull().SetValidator(new ReportPropertyFactsInputValidator());
    }
}

public sealed class UpdatePropertyInvolvementHandler : IRequestHandler<UpdatePropertyInvolvementCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UpdatePropertyInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UpdatePropertyInvolvementCommand request, CancellationToken cancellationToken)
    {
        // Through the agency filter: another agency's involvement is not found.
        var involvement = await _dbContext.PropertyInvolvements
            .Include(x => x.DrugLines)
            .FirstOrDefaultAsync(x => x.Id == request.InvolvementId, cancellationToken)
            ?? throw new InvalidOperationException("The property is not on this report.");

        var roleValue = await PropertyReportRules.RoleValueAsync(_dbContext, involvement.RoleId, cancellationToken);
        await PropertyReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, roleValue, refreshingCopy: false, cancellationToken);

        var descriptionCode = await _dbContext.PropertyItems
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(p => p.Id == involvement.PropertyItemId)
            .Select(p => p.PropertyDescriptionCode)
            .FirstAsync(cancellationToken);

        var facts = await PropertyReportRules.ResolveFactsAsync(
            _dbContext, involvement.AgencyId, request.Facts, cancellationToken, current: involvement);
        involvement.UpdatePropertyDetails(facts, descriptionCode, _tenantProvider.GetUserId());
        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
    }
}

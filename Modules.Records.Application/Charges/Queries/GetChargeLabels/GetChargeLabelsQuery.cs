using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargeLabels;

/// <summary>
/// The names of the agency's charges with these ids, as a report names them (<see cref="ChargeLabels.Named"/>), for a
/// screen that holds charge ids without their rows: a saved custom report's charge filter (roadmap 1.28, spec Review
/// "PR 8", item 4). Unlike the picker's search it includes inactive rows, rows a later state list closed and rows of
/// another state's law, since a saved filter may name a charge chosen before any of those changed. Charges outside the
/// agency's catalog are left out. The catalog is reference data, read under <see cref="Permissions.ChargeRead"/> as the
/// picker reads it.
/// </summary>
/// <param name="ChargeIds">The charges to name, 1 to <see cref="GetChargeLabelsValidator.MaxCharges"/> of them.</param>
[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.Reference)]
public sealed record GetChargeLabelsQuery(IReadOnlyList<Guid> ChargeIds) : IRequest<Dictionary<Guid, string>>;

public sealed class GetChargeLabelsValidator : AbstractValidator<GetChargeLabelsQuery>
{
    /// <summary>More than a filter ever holds (<c>ReportLimits</c>), and the picker's own result limit.</summary>
    public const int MaxCharges = 100;

    public GetChargeLabelsValidator()
    {
        RuleFor(x => x.ChargeIds).Cascade(CascadeMode.Stop).NotNull()
            .Must(ids => ids.Count is > 0 and <= MaxCharges).WithMessage($"Ask about 1 to {MaxCharges} charges.");
        RuleForEach(x => x.ChargeIds).NotEmpty();
    }
}

public sealed class GetChargeLabelsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetChargeLabelsQuery, Dictionary<Guid, string>>
{
    public async Task<Dictionary<Guid, string>> Handle(GetChargeLabelsQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        var ids = request.ChargeIds.Distinct().ToList();

        var charges = await db.Charges.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && ids.Contains(c.Id))
            .Select(c => new { c.Id, c.OffenseName, c.StatuteCitation })
            .ToListAsync(cancellationToken);
        return charges.ToDictionary(c => c.Id, c => ChargeLabels.Named(c.OffenseName, c.StatuteCitation));
    }
}

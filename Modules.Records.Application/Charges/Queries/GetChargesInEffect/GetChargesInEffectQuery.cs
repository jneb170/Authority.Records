using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Charges.Queries.GetChargesInEffect;

/// <summary>
/// Whether each of these charges was in effect on <paramref name="On"/>, by the rule an incident's save
/// and its NIBRS view apply (roadmap 1.2, specification section 2A; <see cref="ChargeEffectivePeriods"/>),
/// so a screen asks rather than comparing a charge's raw dates. A row of the first state list the agency
/// imported has no known start; ends, later lists' starts and agency-defined rows' statute dates hold.
/// Charges outside the agency's catalog are left out.
/// </summary>
/// <param name="On">The offense date, in the agency's calendar (an incident's occurrence date).</param>
/// <param name="ChargeIds">The charges to answer for, at most <see cref="GetChargesInEffectValidator.MaxCharges"/>.</param>
[RequiresPermission(Permissions.ChargeRead)]
[Audited(AuditKind.Reference)]
public sealed record GetChargesInEffectQuery(DateOnly On, IReadOnlyList<Guid> ChargeIds) : IRequest<IReadOnlyList<ChargeInEffectDto>>;

/// <param name="ChargeId">The charge asked about.</param>
/// <param name="InEffect">Whether it was in effect on the date asked.</param>
public sealed record ChargeInEffectDto(Guid ChargeId, bool InEffect);

public sealed class GetChargesInEffectValidator : AbstractValidator<GetChargesInEffectQuery>
{
    /// <summary>More than a report's offenses ever are; the lookup's own result limit is 100 too.</summary>
    public const int MaxCharges = 100;

    public GetChargesInEffectValidator()
    {
        RuleFor(x => x.ChargeIds).Cascade(CascadeMode.Stop).NotNull()
            .Must(ids => ids.Count is > 0 and <= MaxCharges).WithMessage($"Ask about 1 to {MaxCharges} charges.");
        RuleForEach(x => x.ChargeIds).NotEmpty();
    }
}

public sealed class GetChargesInEffectHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetChargesInEffectQuery, IReadOnlyList<ChargeInEffectDto>>
{
    public async Task<IReadOnlyList<ChargeInEffectDto>> Handle(GetChargesInEffectQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        var ids = request.ChargeIds.Distinct().ToList();

        var charges = await db.Charges.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && ids.Contains(c.Id))
            .ToListAsync(cancellationToken);

        var firstListDate = charges.Any(c => c.DpsListVersion is not null)
            ? await ChargeEffectivePeriods.FirstListDateAsync(db, agencyId, cancellationToken)
            : null;

        return charges
            .OrderBy(c => ids.IndexOf(c.Id))
            .Select(c => new ChargeInEffectDto(c.Id, ChargeEffectivePeriods.IsEffectiveOn(c, firstListDate, request.On)))
            .ToList();
    }
}

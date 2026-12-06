using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Organization;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Restrictions;

/// <summary>
/// Sets the restriction every record created with <paramref name="UnitId"/> as its owning unit carries from its creation
/// (roadmap 1.3, PR 4c): <c>Sensitive</c> or <c>Internal</c>, with the reason, or none (<paramref name="Category"/> null or
/// empty) to clear it. The persistence layer applies it through the ledger, with the unit on the record's access list, in the
/// transaction that creates the record; records already created keep what they carry.
/// </summary>
/// <remarks>
/// Who sees a record is decided by those who may see it, not by the administrator (D27), so this needs
/// <c>record.restrict</c>, not <c>admin.org</c>; and nobody gives what they do not hold (D37): setting a category needs
/// its permission, and clearing or replacing one needs the permission of the category it stops applying, by role.
/// </remarks>
[RequiresPermission(Permissions.RecordRestrict)]
[Audited(AuditKind.Admin)]
public sealed record SetUnitDefaultRestrictionCommand(Guid UnitId, string? Category, string? Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Unit(UnitId)];
}

public sealed class SetUnitDefaultRestrictionValidator : AbstractValidator<SetUnitDefaultRestrictionCommand>
{
    public SetUnitDefaultRestrictionValidator()
    {
        RuleFor(c => c.UnitId).NotEmpty();
        RuleFor(c => c.Category)
            .Must(c => string.IsNullOrWhiteSpace(c) || RestrictionCategories.Parse(c) is not null)
            .WithMessage("Choose Sensitive or Internal, or none. Juvenile is worked out from each record, and Sealed follows a court order.");
        // Clearing opens the unit's new records as setting closes them: a reason either way.
        RuleFor(c => c.Reason)
            .NotEmpty().WithMessage("Give the reason.")
            .MaximumLength(OrgUnit.DefaultRestrictionReasonMaxLength);
    }
}

public sealed class SetUnitDefaultRestrictionHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<SetUnitDefaultRestrictionCommand>
{
    public async Task Handle(SetUnitDefaultRestrictionCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var unit = await OrgUnitRules.FindAsync(db, agencyId, request.UnitId, cancellationToken);
        var category = string.IsNullOrWhiteSpace(request.Category)
            ? RecordRestrictions.None
            : RestrictionCategories.Parse(request.Category)!.Value;

        // D37: the category set keeps out of the unit's new records everyone who does not hold it, and the one it replaces
        // or clears lets them in; both are the decision of a holder of the category, by role, at a scope that reaches the
        // unit's records (roadmap 1.3, PR 5, third part: record.restrict's own scope covers the unit, as the pipeline checks).
        var decides = category | unit.DefaultRestriction;
        if (db.Access.UnqualifiedOn((int)decides, unit.Id) != 0)
            throw new UnauthorizedAccessException(
                $"Only a holder of the permission for {string.Join(" and ", RestrictionCategories.Names(decides))} records, at a scope that "
                + "reaches this unit's records, can set or clear its default restriction to or from it.");

        var userId = tenant.GetUserId();
        if (userId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to change who may see a unit's records.");
        unit.SetDefaultRestriction(category, request.Reason, userId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(OrgUnitRules.ChangedMeanwhile, ex);
        }
    }
}

using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Organization.Commands;

/// <summary>Adds one of the agency's shifts, in agency-local time (roadmap 1.3). Returns its id.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record CreateShiftCommand(string Name, TimeOnly StartsAt, TimeOnly EndsAt) : IRequest<Guid>;

/// <summary>Renames or retimes one of the agency's shifts. Returns the new version.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record UpdateShiftCommand(Guid ShiftId, string Name, TimeOnly StartsAt, TimeOnly EndsAt, long ExpectedVersion) : IRequest<long>;

/// <summary>Deactivates a shift; refused while someone is, or will be, assigned to it.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record DeactivateShiftCommand(Guid ShiftId) : IRequest;

[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ReactivateShiftCommand(Guid ShiftId) : IRequest;

public sealed class CreateShiftValidator : AbstractValidator<CreateShiftCommand>
{
    public CreateShiftValidator()
    {
        RuleFor(c => c.Name).NotEmpty().MaximumLength(Shift.NameMaxLength);
        RuleFor(c => c.EndsAt).NotEqual(c => c.StartsAt).WithMessage("A shift ends at a different time than it starts.");
    }
}

public sealed class UpdateShiftValidator : AbstractValidator<UpdateShiftCommand>
{
    public UpdateShiftValidator()
    {
        RuleFor(c => c.ShiftId).NotEmpty();
        RuleFor(c => c.Name).NotEmpty().MaximumLength(Shift.NameMaxLength);
        RuleFor(c => c.EndsAt).NotEqual(c => c.StartsAt).WithMessage("A shift ends at a different time than it starts.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

internal static class ShiftRules
{
    internal const string ChangedMeanwhile = "Someone else changed this shift at the same time. Reload the shifts and try again.";

    public static async Task<Shift> FindAsync(IApplicationDbContext db, Guid agencyId, Guid shiftId, CancellationToken cancellationToken)
        => await db.Shifts.FirstOrDefaultAsync(s => s.Id == shiftId && s.AgencyId == agencyId, cancellationToken)
           ?? throw new InvalidOperationException("Shift record not found.");

    public static async Task EnsureUniqueAsync(IApplicationDbContext db, Guid agencyId, Guid? shiftId, string name, CancellationToken cancellationToken)
    {
        var trimmed = name.Trim();
        var names = await db.Shifts.Where(s => s.AgencyId == agencyId && s.IsActive && s.Id != shiftId).Select(s => s.Name).ToListAsync(cancellationToken);
        if (names.Any(n => string.Equals(n, trimmed, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("shift.name-taken", $"There is already a shift called {trimmed}.");
    }
}

public sealed class CreateShiftHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<CreateShiftCommand, Guid>
{
    public async Task<Guid> Handle(CreateShiftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        await ShiftRules.EnsureUniqueAsync(db, agencyId, null, request.Name, cancellationToken);
        var shift = Shift.Create(tenant.GetJurisdictionId(), agencyId, request.Name, request.StartsAt, request.EndsAt);
        db.Shifts.Add(shift);
        await db.SaveChangesAsync(cancellationToken);
        return shift.Id;
    }
}

public sealed class UpdateShiftHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<UpdateShiftCommand, long>
{
    public async Task<long> Handle(UpdateShiftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var shift = await ShiftRules.FindAsync(db, agencyId, request.ShiftId, cancellationToken);
        if (shift.Version != request.ExpectedVersion)
            throw new InvalidOperationException(ShiftRules.ChangedMeanwhile);
        await ShiftRules.EnsureUniqueAsync(db, agencyId, shift.Id, request.Name, cancellationToken);

        shift.Update(request.Name, request.StartsAt, request.EndsAt);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(ShiftRules.ChangedMeanwhile, ex);
        }
        return shift.Version;
    }
}

public sealed class DeactivateShiftHandler(IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization)
    : IRequestHandler<DeactivateShiftCommand>
{
    public async Task Handle(DeactivateShiftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var shift = await ShiftRules.FindAsync(db, agencyId, request.ShiftId, cancellationToken);
        var today = organization.TodayIn(agencyId);
        var personnel = await db.Personnel.Where(p => p.AgencyId == agencyId).ToListAsync(cancellationToken);
        var assigned = personnel.SelectMany(p => p.Assignments)
            .Any(a => a.ShiftId == shift.Id && !a.IsCancelled && (a.EndsOn is null || a.EndsOn >= today));

        shift.Deactivate(assigned);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ReactivateShiftHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<ReactivateShiftCommand>
{
    public async Task Handle(ReactivateShiftCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var shift = await ShiftRules.FindAsync(db, agencyId, request.ShiftId, cancellationToken);
        await ShiftRules.EnsureUniqueAsync(db, agencyId, shift.Id, shift.Name, cancellationToken);
        shift.Reactivate();
        await db.SaveChangesAsync(cancellationToken);
    }
}

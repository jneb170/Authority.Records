using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Organization.Commands;

/// <summary>
/// Assigns one of the agency's users to a unit from <paramref name="StartsOn"/> to <paramref name="EndsOn"/> (inclusive,
/// open-ended when null), agency-local dates (roadmap 1.3). Returns the assignment's id. Nobody changes their own
/// assignments.
/// </summary>
/// <param name="ConfirmRestrictedAccess">Confirms the access the unit gives (roadmap 1.3R, R10): its members use a module limited to
/// it or to a unit above it. Without it such an assignment is refused (<see cref="ConfirmationRequiredException"/>).</param>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record AssignUserCommand(
    Guid UserId,
    Guid UnitId,
    AssignmentPosition Position,
    AssignmentKind Kind,
    Guid? ShiftId,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    bool ConfirmRestrictedAccess = false) : IRequest<Guid>;

/// <summary>Ends an assignment on <paramref name="EndsOn"/>, its last day. History that has passed is not changed.</summary>
/// <param name="ExpectedVersion">The version the assignment was read with (<c>UnitAssignmentDto.Version</c>): refused when any of the
/// person's assignments changed since (the owner's ruling of 13 December, 1.3R).</param>
/// <param name="ConfirmRestrictedAccess">Confirms the access a later last day gives (roadmap 1.3R, R10), as on
/// <see cref="AssignUserCommand"/>; an earlier one needs none.</param>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record EndAssignmentCommand(Guid AssignmentId, DateOnly EndsOn, long ExpectedVersion, bool ConfirmRestrictedAccess = false) : IRequest;

/// <summary>Cancels an assignment that has not started; it stays in the history as cancelled.</summary>
/// <param name="ExpectedVersion">As on <see cref="EndAssignmentCommand"/>.</param>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record CancelAssignmentCommand(Guid AssignmentId, long ExpectedVersion) : IRequest;

public sealed class AssignUserValidator : AbstractValidator<AssignUserCommand>
{
    // A start left out reaches the command as 0001-01-01; no agency's history goes back that far.
    private static readonly DateOnly EarliestStart = new(1900, 1, 1);

    public AssignUserValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.UnitId).NotEmpty();
        RuleFor(c => c.Position).IsInEnum();
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.StartsOn).GreaterThan(EarliestStart).WithMessage("Give the day the assignment starts.");
        RuleFor(c => c.EndsOn)
            .GreaterThanOrEqualTo(c => c.StartsOn)
            .When(c => c.EndsOn is not null)
            .WithMessage("An assignment ends on or after the day it starts.");
    }
}

internal static class AssignmentRules
{
    internal const string SelfAssignment = "Nobody changes their own assignments; ask another administrator.";

    internal const string ChangedMeanwhile =
        "Someone else changed this person's assignments since you read them. Read them again, then make your change.";

    /// <summary>Whose assignment it is, for another administrator to change it from <paramref name="expectedVersion"/>, the one they read.</summary>
    public static async Task<Personnel> FindToChangeAsync(
        IApplicationDbContext db, ITenantProvider tenant, Guid agencyId, Guid assignmentId, long expectedVersion, CancellationToken cancellationToken)
    {
        var personnel = await db.Personnel.FirstOrDefaultAsync(
                            p => p.AgencyId == agencyId && p.Assignments.Any(a => a.Id == assignmentId), cancellationToken)
                        ?? throw new InvalidOperationException("Assignment record not found.");
        EnsureNotSelf(tenant, personnel.UserId);
        if (personnel.Version != expectedVersion)
            throw new RecordVersionConflictException("assignment", ChangedMeanwhile);
        return personnel;
    }

    /// <summary>The person's and the assignment's unit's names, for the audit message.</summary>
    public static async Task<(string? Person, string? Unit)> NamesAsync(
        IApplicationDbContext db, IUserLookupService names, Personnel personnel, Guid assignmentId, CancellationToken cancellationToken)
    {
        var unitId = personnel.Assignments.FirstOrDefault(a => a.Id == assignmentId)?.UnitId;
        var unit = unitId is { } id
            ? await db.OrgUnits.AsNoTracking().Where(u => u.Id == id).Select(u => u.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        return (await names.GetDisplayNameAsync(personnel.UserId, cancellationToken), unit);
    }

    /// <summary>
    /// What being in <paramref name="unit"/> from <paramref name="from"/> to <paramref name="to"/> (open-ended when null) opens to
    /// the person, for R10's confirmation (roadmap 1.3R): what the modules limited to it or to a unit above it give them on any of
    /// those days that their other assignments of the day do not. Days that have passed open nothing.
    /// </summary>
    /// <param name="except">The assignment being changed, which is not another; null for a new one.</param>
    public static async Task<IReadOnlyList<string>> OpenedAsync(
        IApplicationDbContext db, IAgencyRolePermissions roles, IAgencyModules modules, Personnel personnel, OrgUnit unit,
        DateOnly from, DateOnly? to, DateOnly today, Guid? except, CancellationToken cancellationToken)
    {
        if (to < today)
            return [];
        var first = from < today ? today : from;
        var place = unit.AncestorsAndSelf().ToHashSet();
        if (StructureConfirmation.ForPlace(roles, modules, personnel.AgencyId, place, new HashSet<Guid>(), maybeElsewhere: true).Count == 0)
            return [];

        var placeOf = await StructureConfirmation.PlacesAsync(db, personnel.AgencyId, cancellationToken);
        var others = personnel.Assignments.Where(a => a.Id != except && a.Overlaps(first, to)).ToList();
        // Where else they are changes only on a day one of the others starts, and on the day after one ends.
        var days = others.Select(a => a.StartsOn)
            .Concat(others.Where(a => a.EndsOn < (to ?? DateOnly.MaxValue)).Select(a => a.EndsOn!.Value.AddDays(1)))
            .Where(day => day > first && (to is null || day <= to))
            .Append(first)
            .Distinct();
        return days
            .SelectMany(day => StructureConfirmation.ForPlace(roles, modules, personnel.AgencyId, place,
                others.Where(a => a.IsCurrentOn(day)).SelectMany(a => placeOf(a.UnitId)).ToHashSet(), maybeElsewhere: false))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    public static void EnsureNotSelf(ITenantProvider tenant, Guid userId)
    {
        if (tenant.GetUserId() == userId)
            throw new UnauthorizedAccessException(SelfAssignment);
    }
}

public sealed class AssignUserHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserDirectory users,
    IUserOrganization organization,
    IUserLookupService names,
    IAgencyRolePermissions roles,
    IAgencyModules modules) : IRequestHandler<AssignUserCommand, Guid>
{
    private const string AssignedMeanwhile = "Someone else changed this person's assignments at the same time. Reload and try again.";

    public async Task<Guid> Handle(AssignUserCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        AssignmentRules.EnsureNotSelf(tenant, request.UserId);
        if (!await users.BelongsToAgencyAsync(request.UserId, agencyId, cancellationToken))
            throw new InvalidOperationException("User record not found.");

        var unit = await OrgUnitRules.FindAsync(db, agencyId, request.UnitId, cancellationToken);
        var shift = request.ShiftId is { } shiftId ? await ShiftRules.FindAsync(db, agencyId, shiftId, cancellationToken) : null;

        var personnel = await db.Personnel.FirstOrDefaultAsync(p => p.AgencyId == agencyId && p.UserId == request.UserId, cancellationToken);
        var created = personnel is null;
        if (personnel is null)
        {
            personnel = Personnel.Create(tenant.GetJurisdictionId(), agencyId, request.UserId);
            db.Personnel.Add(personnel);
        }

        var opened = await AssignmentRules.OpenedAsync(
            db, roles, modules, personnel, unit, request.StartsOn, request.EndsOn, organization.TodayIn(agencyId), except: null, cancellationToken);
        var assignment = personnel.Assign(
            unit, request.Position, request.Kind, shift, request.StartsOn, request.EndsOn, tenant.GetUserId(), DateTime.UtcNow,
            await names.GetDisplayNameAsync(request.UserId, cancellationToken), opened);

        // Asked last, once nothing else refuses the assignment, and before anything is saved (1.3R, R10).
        await RestrictedAccessConfirmation.RequireAsync(db, agencyId, opened, request.ConfirmRestrictedAccess, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(AssignedMeanwhile, ex);
        }
        catch (DbUpdateException ex) when (created)
        {
            // Two first assignments at once both create the person's record; the unique index refuses the second.
            throw new InvalidOperationException(AssignedMeanwhile, ex);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
        return assignment.Id;
    }
}

public sealed class EndAssignmentHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization, IUserLookupService names,
    IAgencyRolePermissions roles, IAgencyModules modules)
    : IRequestHandler<EndAssignmentCommand>
{
    public async Task Handle(EndAssignmentCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var personnel = await AssignmentRules.FindToChangeAsync(
            db, tenant, agencyId, request.AssignmentId, request.ExpectedVersion, cancellationToken);

        var (person, unit) = await AssignmentRules.NamesAsync(db, names, personnel, request.AssignmentId, cancellationToken);
        var today = organization.TodayIn(agencyId);

        // A later last day gives the days between, as a new assignment would (1.3R, R10).
        IReadOnlyList<string> opened = [];
        if (personnel.Assignments.First(a => a.Id == request.AssignmentId) is { EndsOn: { } lastDay } assignment && request.EndsOn > lastDay)
            opened = await AssignmentRules.OpenedAsync(
                db, roles, modules, personnel, await OrgUnitRules.FindAsync(db, agencyId, assignment.UnitId, cancellationToken),
                lastDay.AddDays(1), request.EndsOn, today, assignment.Id, cancellationToken);
        personnel.End(request.AssignmentId, request.EndsOn, today, tenant.GetUserId(), DateTime.UtcNow, person, unit, opened);
        await RestrictedAccessConfirmation.RequireAsync(db, agencyId, opened, request.ConfirmRestrictedAccess, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
    }
}

public sealed class CancelAssignmentHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization, IUserLookupService names)
    : IRequestHandler<CancelAssignmentCommand>
{
    public async Task Handle(CancelAssignmentCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var personnel = await AssignmentRules.FindToChangeAsync(
            db, tenant, agencyId, request.AssignmentId, request.ExpectedVersion, cancellationToken);

        var (person, unit) = await AssignmentRules.NamesAsync(db, names, personnel, request.AssignmentId, cancellationToken);
        personnel.Cancel(request.AssignmentId, organization.TodayIn(agencyId), tenant.GetUserId(), DateTime.UtcNow, person, unit);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
    }
}

/// <summary>
/// Sets one of the agency's users' badge or ID number in the agency (officers of record, post-MVP item 1); null or blank
/// clears it. Each number belongs to one person in the agency. Nobody sets their own, as nobody changes their own
/// assignments: it is printed on every report they are named on from now.
/// </summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SetBadgeNumberCommand(Guid UserId, string? BadgeNumber) : IRequest;

public sealed class SetBadgeNumberValidator : AbstractValidator<SetBadgeNumberCommand>
{
    public SetBadgeNumberValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.BadgeNumber).MaximumLength(Personnel.BadgeNumberMaxLength)
            .WithMessage($"A badge or ID number is at most {Personnel.BadgeNumberMaxLength} characters.");
    }
}

public sealed class SetBadgeNumberHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IUserDirectory users,
    IUserLookupService names) : IRequestHandler<SetBadgeNumberCommand>
{
    private const string ChangedMeanwhile = "Someone else changed this person's record at the same time. Reload and try again.";

    public async Task Handle(SetBadgeNumberCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        if (tenant.GetUserId() == request.UserId)
            throw new UnauthorizedAccessException("Nobody sets their own badge or ID number; ask another administrator.");
        if (!await users.BelongsToAgencyAsync(request.UserId, agencyId, cancellationToken))
            throw new InvalidOperationException("User record not found.");

        var badge = Personnel.NormalizeBadgeNumber(request.BadgeNumber);
        if (badge is not null && await db.Personnel.AsNoTracking().AnyAsync(
                p => p.AgencyId == agencyId && p.UserId != request.UserId && p.BadgeNumber == badge, cancellationToken))
            throw new DomainException("personnel.badge.taken",
                $"Badge or ID number {badge} is already another person's in this agency.");

        var personnel = await db.Personnel.FirstOrDefaultAsync(p => p.AgencyId == agencyId && p.UserId == request.UserId, cancellationToken);
        var created = personnel is null;
        if (personnel is null)
        {
            if (badge is null)
                return;
            personnel = Personnel.Create(tenant.GetJurisdictionId(), agencyId, request.UserId);
            db.Personnel.Add(personnel);
        }

        personnel.SetBadgeNumber(badge, await names.GetDisplayNameAsync(request.UserId, cancellationToken));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
        catch (DbUpdateException ex) when (created || badge is not null)
        {
            // A first assignment made at the same time creates the person's record too, or another administrator gave the
            // same number to someone else at once: a unique index refuses one, and a reload shows which.
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
    }
}

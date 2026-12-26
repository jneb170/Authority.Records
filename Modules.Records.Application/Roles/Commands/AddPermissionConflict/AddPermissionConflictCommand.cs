using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Commands.AddPermissionConflict;

/// <summary>
/// Adds a pair of permissions the agency keeps apart (roadmap 1.3 PR 7c, D27's agency-added rules;
/// <c>POST /api/v1/permission-conflicts</c>): whoever holds both is in conflict, which the pair's mode lists (Warn, the
/// default) or refuses on a role or user save that adds to it (Enforce), as <c>user-admin-restricted</c> does. Two agency
/// permissions, in either order (stored in ordinal order); a pair the agency already has is refused (400). Adding one changes
/// no role or user: those already in conflict stay as they are, listed.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record AddPermissionConflictCommand(
    [property: AuditKeep] string First,
    [property: AuditKeep] string Second,
    [property: AuditKeep] string? Mode = null) : IRequest<PermissionConflictDto>;

/// <summary>One of the agency's pairs: its id (the rule's id under <c>/separation-rules</c>), its permissions and its mode.</summary>
public sealed record PermissionConflictDto(Guid Id, string First, string Second, string Mode);

public sealed class AddPermissionConflictCommandValidator : AbstractValidator<AddPermissionConflictCommand>
{
    /// <summary>The most pairs one agency keeps: ample, and a bound on every save's checks.</summary>
    public const int MaxPairs = 100;

    private static readonly HashSet<string> Agency = new(Permissions.Agency, StringComparer.Ordinal);

    public AddPermissionConflictCommandValidator()
    {
        RuleFor(c => c.First)
            .Must(p => p is not null && Agency.Contains(p.Trim()))
            .WithMessage(c => $"\"{c.First}\" is not one of the permissions an agency's roles hold.");
        RuleFor(c => c.Second)
            .Must(p => p is not null && Agency.Contains(p.Trim()))
            .WithMessage(c => $"\"{c.Second}\" is not one of the permissions an agency's roles hold.");
        RuleFor(c => c.Second)
            .Must((c, second) => !string.Equals(c.First?.Trim(), second?.Trim(), StringComparison.Ordinal))
            .WithMessage("A permission does not conflict with itself: choose two.");
        RuleFor(c => c.Mode)
            .Must(m => m is null || SeparationModes.All.Contains(m.Trim()))
            .WithMessage($"The mode is one of {string.Join(", ", SeparationModes.All)}.");
    }
}

public sealed class AddPermissionConflictHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<AddPermissionConflictCommand, PermissionConflictDto>
{
    public async Task<PermissionConflictDto> Handle(AddPermissionConflictCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its separation rules.");

        var (first, second) = PermissionConflict.Ordered(request.First, request.Second);
        var existing = await db.PermissionConflicts.Where(c => c.AgencyId == agencyId).Select(c => new { c.First, c.Second }).ToListAsync(cancellationToken);
        if (existing.Any(c => c.First == first && c.Second == second))
            throw new ValidationException([new ValidationFailure(nameof(AddPermissionConflictCommand.Second),
                $"The agency already keeps {first} and {second} apart.")]);
        if (existing.Count >= AddPermissionConflictCommandValidator.MaxPairs)
            throw new ValidationException([new ValidationFailure(nameof(AddPermissionConflictCommand.First),
                $"An agency keeps at most {AddPermissionConflictCommandValidator.MaxPairs} pairs apart.")]);

        var pair = PermissionConflict.Create(tenant.GetJurisdictionId(), agencyId, first, second, request.Mode?.Trim() ?? SeparationModes.Default);
        db.PermissionConflicts.Add(pair);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Lost a race with the same pair added at the same time (the unique index).
            throw new ValidationException([new ValidationFailure(nameof(AddPermissionConflictCommand.Second),
                $"The agency already keeps {first} and {second} apart.")]);
        }
        return new PermissionConflictDto(pair.Id, pair.First, pair.Second, pair.Mode);
    }
}

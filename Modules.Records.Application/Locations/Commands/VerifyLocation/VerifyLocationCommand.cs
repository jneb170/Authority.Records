using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Commands.VerifyLocation;

/// <summary>
/// Says that the caller has checked the location and it is right as recorded (roadmap 1.12, D8), under the record lock, as a save is. The location is
/// shared, so every agency of the jurisdiction sees it as verified, and when; who did it is on the change row of the audit log.
/// </summary>
/// <param name="ExpectedVersion">The version the caller read: what somebody changed since is not what they checked.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record VerifyLocationCommand(Guid LocationId, Guid? ExpectedVersion) : IRequest;

public sealed class VerifyLocationValidator : AbstractValidator<VerifyLocationCommand>
{
    public VerifyLocationValidator()
    {
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
    }
}

public sealed class VerifyLocationHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IModificationContext modification)
    : IRequestHandler<VerifyLocationCommand>
{
    public async Task Handle(VerifyLocationCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var location = await db.Locations
            .Include(l => l.PlaceNames)
            .FirstOrDefaultAsync(l => l.Id == request.LocationId && l.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Location record not found.");

        // A caller from whom a protected person's name is hidden was given a version of its own (roadmap 1.12).
        var shown = (await ScreenPseudonyms.ForPlacesAsync(db, currentUser, [location], cancellationToken)).SaveOf(location);
        location.Verify(modification, shown.Version(request.ExpectedVersion));
        await db.SaveChangesAsync(cancellationToken);
    }
}

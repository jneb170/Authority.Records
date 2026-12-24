using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Geofile;

/// <summary>
/// Works out again, by the boundaries as they are now, which area of a layer the reports of some days are in (roadmap 1.12, D22): for a mistake in
/// a boundary file, put right by another version of a past date. Nothing else moves a report to other boundaries. It is carried out in the
/// background, and what each report said before is kept.
/// </summary>
/// <param name="FromDate">The first day of the reports, by the day each happened.</param>
/// <param name="ToDate">The last.</param>
/// <param name="Reason">Typed; the trail keeps it.</param>
[RequiresPermission(Permissions.AdminGeofile)]
[Audited(AuditKind.Admin)]
public sealed record RederiveAreaStampsCommand(
    Guid LayerId, DateOnly? FromDate, DateOnly? ToDate, [property: AuditRedact(AuditMask.FreeText)] string? Reason) : IRequest<AreaRederiveDto>;

/// <summary>What was asked for.</summary>
/// <param name="Reports">How many reports of those days the caller may see. The others of those days are gone over too.</param>
public sealed record AreaRederiveDto(int Reports);

public sealed class RederiveAreaStampsValidator : AbstractValidator<RederiveAreaStampsCommand>
{
    public RederiveAreaStampsValidator()
    {
        RuleFor(c => c.LayerId).NotEmpty();
        RuleFor(c => c.FromDate).NotNull().WithMessage("Give the first day of the reports.").IsAnAreaDate();
        RuleFor(c => c.ToDate).NotNull().WithMessage("Give the last day of the reports.").IsAnAreaDate()
            .GreaterThanOrEqualTo(c => c.FromDate).When(c => c.FromDate is not null && c.ToDate is not null, ApplyConditionTo.CurrentValidator)
            .WithMessage("The last day cannot be before the first.");
        RuleFor(c => c.Reason).Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Say why the areas are worked out again.")
            .MaximumLength(AreaStampRun.ReasonMaxLength);
    }
}

public sealed class RederiveAreaStampsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyWallClock clock)
    : IRequestHandler<RederiveAreaStampsCommand, AreaRederiveDto>
{
    public const string DemoCode = "area.rederive-demo";
    public const string WaitingCode = "area.rederive-waiting";
    public const string NoneInForceCode = "area.rederive-none-in-force";

    public async Task<AreaRederiveDto> Handle(RederiveAreaStampsCommand request, CancellationToken cancellationToken)
    {
        // As a boundary file is refused: a visitor to the demo moves nobody's reports, whatever role they were given.
        if (currentUser.IsDemoUser)
            throw new DomainException(DemoCode, "The demo's reports keep their areas.");
        var agencyId = AreaStore.RequireAgency(tenant);
        var layer = await AreaStore.LayerAsync(db, agencyId, request.LayerId, cancellationToken);
        var versions = await AreaStore.Versions(db, agencyId, layer.Id).AsNoTracking().ToListAsync(cancellationToken);
        if (AreaLayerVersion.InForceOn(versions, DateOnly.FromDateTime(clock.Now)) is null)
            throw new DomainException(NoneInForceCode, "This layer has no boundaries in force yet, so no report has an area of it.");
        var waiting = db.AreaStampRuns.Where(r => r.LayerId == layer.Id && r.CompletedAtUtc == null);
        if (await waiting.AnyAsync(cancellationToken))
            throw Waiting();

        var (from, to) = (request.FromDate!.Value, request.ToDate!.Value);
        var reports = await ReportAreaReader.CountVisibleAsync(
            db, db.ReportAreaStamps.Where(s => s.LayerId == layer.Id && s.EventDate >= from && s.EventDate <= to), cancellationToken);
        db.AreaStampRuns.Add(AreaStampRun.Rederive(layer, from, to, request.Reason, reports, tenant.GetUserId(), clock.UtcNow));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Somebody else asked at the same moment, and the index that lets one wait refused this one. Any other failure is left as it is.
            db.DetachAllTracked();
            if (await waiting.AnyAsync(cancellationToken))
                throw Waiting();
            throw;
        }
        return new(reports);
    }

    private static DomainException Waiting() =>
        new(WaitingCode, "The areas of this layer's reports are being worked out again already. Try again when that is done.");
}

file static class AreaDateRules
{
    public static IRuleBuilderOptions<T, DateOnly?> IsAnAreaDate<T>(this IRuleBuilder<T, DateOnly?> rule) =>
        rule.InclusiveBetween(AreaLayerVersion.EarliestDate, AreaLayerVersion.LatestDate)
            .WithMessage($"Give a day from {AreaLayerVersion.EarliestDate:yyyy} to {AreaLayerVersion.LatestDate:yyyy}.");
}

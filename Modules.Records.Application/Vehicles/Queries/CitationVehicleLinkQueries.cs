using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.Queries;

/// <summary>
/// Which vehicle record an issued citation's vehicle is linked to (roadmap 1.9, D16), and how: the link only, never the
/// plate, make or year it read. Null when the citation is not one the caller can read. Needs
/// <see cref="Permissions.VehicleRead"/> besides the citation read. The citation's own DTO is unchanged by the link.
/// </summary>
[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record GetCitationVehicleLinkQuery(Guid CitationId) : IRequest<CitationVehicleLinkDto?>;

/// <param name="State">
/// <c>None</c> when the indexer has not reached the citation (a draft never is), otherwise one of
/// <c>Pending</c>, <c>Linked</c>, <c>Ambiguous</c>, <c>NotIndexable</c>, <c>Failed</c>, <c>Off</c>.
/// </param>
/// <param name="FailureCode">Why it was left ambiguous or failed (<c>candidates</c>, <c>conflict</c>, ...); null otherwise.</param>
/// <param name="VehicleId">The linked vehicle; null unless linked.</param>
/// <param name="VehicleRecordNumber">The linked vehicle's record number, for a link to it.</param>
/// <param name="LinkedBy"><c>Indexer</c> or <c>User</c>; null with <c>None</c>.</param>
/// <param name="LinkedByUserId">The user who linked it; null when the indexer did.</param>
public sealed record CitationVehicleLinkDto(
    Guid CitationId,
    string State,
    string? FailureCode,
    Guid? VehicleId,
    long? VehicleRecordNumber,
    string? LinkedBy,
    Guid? LinkedByUserId,
    DateTime? LinkedAtUtc)
{
    public const string None = "None";
}

/// <summary>
/// The caller's agency's citations the indexer left for a person (roadmap 1.9, D16; the owner's answer of 14 December 2026,
/// Q1): <c>Ambiguous</c> and <c>Failed</c> links, oldest first, or one of the two. Each citation the caller can read and their
/// <see cref="Permissions.CitationWrite"/> scope covers. Needs <see cref="Permissions.VehicleRead"/> as well.
/// </summary>
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.List)]
[ScopeCheckedInHandler("Lists only the citations the user's citation.write scope covers.")]
public sealed record GetCitationVehiclesToLinkQuery(
    [property: AuditKeep] string? State = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<CitationVehicleToLinkDto>>;

/// <summary>A citation whose vehicle is for a person to link. Never the plate.</summary>
public sealed record CitationVehicleToLinkDto(
    Guid CitationId,
    string CitationNumber,
    DateTime? IssuedAtUtc,
    string State,
    string? FailureCode,
    DateTime LinkedAtUtc) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Citation, CitationId);
}

public sealed class GetCitationVehiclesToLinkQueryValidator : AbstractValidator<GetCitationVehiclesToLinkQuery>
{
    public GetCitationVehiclesToLinkQueryValidator()
    {
        RuleFor(x => x.State)
            .Must(s => s is null || CitationVehicleLinkStates.ToLink.Contains(s))
            .WithMessage($"State must be one of {string.Join(", ", CitationVehicleLinkStates.ToLink)}.");
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, ListPaging.MaxPageSize);
    }
}

public sealed class CitationVehicleLinkQueryHandlers :
    IRequestHandler<GetCitationVehicleLinkQuery, CitationVehicleLinkDto?>,
    IRequestHandler<GetCitationVehiclesToLinkQuery, PagedResult<CitationVehicleToLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;

    public CitationVehicleLinkQueryHandlers(IApplicationDbContext db, ICurrentUserContext currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<CitationVehicleLinkDto?> Handle(GetCitationVehicleLinkQuery request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        if (!await _db.Citations.AsNoTracking().WhereVisibleTo(_db.Access).AnyAsync(c => c.Id == request.CitationId, cancellationToken))
            return null;

        // The agency filter keeps the link to the citation's agency, which is the caller's.
        var link = await _db.CitationVehicleLinks.AsNoTracking().FirstOrDefaultAsync(l => l.CitationId == request.CitationId, cancellationToken);
        if (link is null)
            return new CitationVehicleLinkDto(request.CitationId, CitationVehicleLinkDto.None, null, null, null, null, null, null);

        // Through the vehicle's filters, so a vehicle the caller cannot see is not named.
        var vehicle = link.VehicleId is { } vehicleId
            ? await _db.Vehicles.AsNoTracking().Where(v => v.Id == vehicleId).Select(v => new { v.Id, v.RecordNumber }).FirstOrDefaultAsync(cancellationToken)
            : null;
        return new CitationVehicleLinkDto(
            link.CitationId, link.State, link.FailureCode, vehicle?.Id, vehicle?.RecordNumber, link.LinkedBy, link.LinkedByUserId, link.LinkedAtUtc);
    }

    public async Task<PagedResult<CitationVehicleToLinkDto>> Handle(GetCitationVehiclesToLinkQuery request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        var access = _db.Access;
        List<string> states = request.State is { } one ? [one] : [.. CitationVehicleLinkStates.ToLink];
        var citations = _db.Citations.AsNoTracking()
            .WhereVisibleTo(access)
            .WhereInScope(access, access.ScopeFor(Permissions.CitationWrite), c => c.Id, c => c.OwningUnitId);

        var query =
            from l in _db.CitationVehicleLinks.AsNoTracking()
            where states.Contains(l.State)
            join c in citations on l.CitationId equals c.Id
            orderby l.LinkedAtUtc, l.Id
            select new CitationVehicleToLinkDto(c.Id, c.CitationNum, c.IssuedAtUtc, l.State, l.FailureCode, l.LinkedAtUtc);

        var (items, total, page) = await query.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<CitationVehicleToLinkDto>(items, total, page, request.PageSize);
    }
}

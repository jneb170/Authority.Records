using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.FieldContacts.Queries;

/// <summary>What the retention queue lists (roadmap 1.17, D17 and D19).</summary>
public enum FieldContactRetentionView
{
    /// <summary>Contacts past their retention period that nothing keeps, the oldest first.</summary>
    Expired,

    /// <summary>
    /// Contacts with a hold nobody released, that end soonest first: those whose review date is past, which hold nothing any more, lead.
    /// </summary>
    Held,
}

/// <summary>
/// The retention queue (D17): the agency's expired contacts, or those on hold, for whoever answers for how long contacts are kept. With
/// <see cref="GetFieldContactForRetentionQuery"/> the only read of an expired contact.
/// </summary>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactRetentionQueueQuery(
    FieldContactRetentionView View = FieldContactRetentionView.Expired, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<FieldContactRetentionQueueDto>;

/// <summary>
/// One contact of the retention queue, expired or on hold, opened from it to decide on it (D17), as its own view shows it; null for one
/// that is on neither of its lists. Nothing about it can be changed from here but its holds.
/// </summary>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.View, Subject = AuditSubjects.FieldContact, SubjectKey = nameof(FieldContactId), OpensRecord = true)]
public sealed record GetFieldContactForRetentionQuery(Guid FieldContactId) : IRequest<FieldContactDto?>;

public sealed class GetFieldContactRetentionQueueQueryValidator : AbstractValidator<GetFieldContactRetentionQueueQuery>
{
    public GetFieldContactRetentionQueueQueryValidator()
    {
        RuleFor(x => x.View).IsInEnum();
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
    }
}

public sealed class FieldContactRetentionHandlers(IApplicationDbContext db, FieldContactPresenter presenter) :
    IRequestHandler<GetFieldContactRetentionQueueQuery, FieldContactRetentionQueueDto>,
    IRequestHandler<GetFieldContactForRetentionQuery, FieldContactDto?>
{
    public async Task<FieldContactRetentionQueueDto> Handle(GetFieldContactRetentionQueueQuery request, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var expired = request.View == FieldContactRetentionView.Expired;
        IQueryable<FieldContactReadModel> rows;
        if (expired)
            rows = db.FieldContactReadModels.AsNoTracking().ReadExpired(access).OrderBy(c => c.ContactedAtUtc).ThenBy(c => c.RecordNumber);
        else
        {
            // By the hold that lasts longest: until it ends the others change nothing.
            var unreleased = db.FieldContactHolds.AsNoTracking().Where(h => h.ReleasedAtUtc == null);
            rows = db.FieldContactReadModels.AsNoTracking().ReadHeld(access)
                .OrderBy(c => unreleased.Where(h => h.FieldContactId == c.Id).Max(h => h.ReviewOn)).ThenBy(c => c.RecordNumber);
        }
        var (found, totalCount, page) = await rows.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var restricted = expired
            ? await db.FieldContactReadModels.AsNoTracking().ExpiredButRestricted(access).CountAsync(cancellationToken)
            : 0;
        return new FieldContactRetentionQueueDto(
            new PagedResult<FieldContactRetentionRowDto>(
                await presenter.RetentionRowsAsync(found, request.View, cancellationToken), totalCount, page, request.PageSize),
            restricted);
    }

    public async Task<FieldContactDto?> Handle(GetFieldContactForRetentionQuery request, CancellationToken cancellationToken)
    {
        if (await db.FieldContacts.AsNoTracking().ReadExpired(db.Access)
                .FirstOrDefaultAsync(c => c.Id == request.FieldContactId, cancellationToken) is { } expired)
            return await presenter.ViewAsync(expired, cancellationToken, FieldContactRetentionView.Expired);
        return await db.FieldContacts.AsNoTracking().ReadHeld(db.Access)
                .FirstOrDefaultAsync(c => c.Id == request.FieldContactId, cancellationToken) is { } held
            ? await presenter.ViewAsync(held, cancellationToken, FieldContactRetentionView.Held)
            : null;
    }
}

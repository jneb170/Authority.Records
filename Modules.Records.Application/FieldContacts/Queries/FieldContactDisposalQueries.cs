using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.FieldContacts.Queries;

/// <summary>Which disposals are listed (roadmap 1.17, D20).</summary>
public enum FieldContactDisposalView
{
    /// <summary>Proposed and waiting to be confirmed or withdrawn, the oldest first.</summary>
    Open,

    /// <summary>Carried out, the latest first: the agency's record of what it disposed of.</summary>
    Confirmed,
}

/// <summary>
/// The disposals of the agency's expired contacts, those to decide on or those carried out (D20), for whoever answers for how long contacts are
/// kept. Of one carried out nothing but numbers is left.
/// </summary>
[RequiresPermission(Permissions.FieldContactManage)]
[Audited(AuditKind.List)]
public sealed record GetFieldContactDisposalsQuery(
    FieldContactDisposalView View = FieldContactDisposalView.Open, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<FieldContactDisposalDto>>;

public sealed class GetFieldContactDisposalsQueryValidator : AbstractValidator<GetFieldContactDisposalsQuery>
{
    public GetFieldContactDisposalsQueryValidator()
    {
        RuleFor(x => x.View).IsInEnum();
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
    }
}

public sealed class GetFieldContactDisposalsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetFieldContactDisposalsQuery, PagedResult<FieldContactDisposalDto>>
{
    public async Task<PagedResult<FieldContactDisposalDto>> Handle(GetFieldContactDisposalsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var open = request.View == FieldContactDisposalView.Open;
        var disposals = db.FieldContactDisposals.AsNoTracking().Where(d => d.AgencyId == agencyId);
        var (found, totalCount, page) = await (open
                ? disposals.Where(d => d.Status == FieldContactDisposalStatuses.Proposed).OrderBy(d => d.ProposedAtUtc).ThenBy(d => d.Id)
                : disposals.Where(d => d.Status == FieldContactDisposalStatuses.Confirmed).OrderByDescending(d => d.DecidedAtUtc).ThenBy(d => d.Id))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        if (found.Count == 0)
            return new PagedResult<FieldContactDisposalDto>([], totalCount, page, request.PageSize);

        var names = await users.GetNamesInJurisdictionAsync(
            found.SelectMany(d => new[] { d.ProposedByUserId, d.DecidedByUserId }).OfType<Guid>().Distinct(), tenant.GetJurisdictionId(), cancellationToken);
        var me = tenant.GetUserId();
        if (!open)
            return new PagedResult<FieldContactDisposalDto>(found.ConvertAll(d => CarriedOut(d, me, names)), totalCount, page, request.PageSize);

        var askAnother = FieldContactDisposalRules.AsksForAnotherUser(await AgencySettings.ReadAsync(db, agencyId, cancellationToken));
        var named = found.SelectMany(d => d.Lines).Select(l => l.FieldContactId).Distinct().ToList();
        var onQueue = (await db.FieldContacts.AsNoTracking().ReadExpired(db.Access).Where(c => named.Contains(c.Id))
            .Select(c => c.Id).ToListAsync(cancellationToken)).ToHashSet();
        var rows = new List<FieldContactDisposalDto>(found.Count);
        foreach (var disposal in found)
        {
            // Written with the pseudonyms already; one recorded since is found by the links, which are still there.
            var words = await FieldContactDisposalRules.WordsAsync(db, disposal.Lines.Select(l => l.FieldContactId).ToList(), cancellationToken);
            rows.Add(ToDecide(disposal, me, names, onQueue, words.Text, askAnother));
        }
        return new PagedResult<FieldContactDisposalDto>(rows, totalCount, page, request.PageSize);
    }

    private static FieldContactDisposalDto ToDecide(
        FieldContactDisposal disposal, Guid me, IReadOnlyDictionary<Guid, string> names, HashSet<Guid> onQueue, Func<string?, string?> words, bool askAnother)
    {
        var contacts = disposal.Lines.Where(l => onQueue.Contains(l.FieldContactId)).OrderBy(l => l.Sequence)
            .Select(l => new FieldContactDisposalItemDto(l.FieldContactId, l.RecordNumber)).ToList();
        var all = contacts.Count == disposal.ContactCount;
        var mayConfirm = disposal.MayBeConfirmedBy(me, askAnother);
        // What was typed about a contact may say what it holds: only whoever sees them all, or typed it, is shown it.
        var told = all || disposal.ProposedByUserId == me;
        return Of(disposal, names) with
        {
            ScheduleItem = words(disposal.ScheduleItem) ?? string.Empty,
            Reason = told ? words(disposal.Reason) : null,
            ReasonWithheld = !told,
            Contacts = contacts,
            NotOnQueueCount = disposal.ContactCount - contacts.Count,
            NeedsAnotherUser = !mayConfirm,
            CanConfirm = mayConfirm && all,
        };
    }

    private static FieldContactDisposalDto CarriedOut(FieldContactDisposal disposal, Guid me, IReadOnlyDictionary<Guid, string> names)
    {
        // Nothing says any more whom the contacts were closed to, so the reason is for the two people who saw them all.
        var told = disposal.ProposedByUserId == me || disposal.DecidedByUserId == me;
        return Of(disposal, names) with { Reason = told ? disposal.Reason : null, ReasonWithheld = !told };
    }

    private static FieldContactDisposalDto Of(FieldContactDisposal disposal, IReadOnlyDictionary<Guid, string> names) => new()
    {
        Id = disposal.Id,
        Status = disposal.Status,
        ScheduleItem = disposal.ScheduleItem,
        ProposedAtUtc = disposal.ProposedAtUtc,
        ProposedBy = names.GetValueOrDefault(disposal.ProposedByUserId),
        ConfirmedAtUtc = disposal.DecidedAtUtc,
        ConfirmedBy = disposal.DecidedByUserId is { } decided ? names.GetValueOrDefault(decided) : null,
        ContactCount = disposal.ContactCount,
        Contacts = disposal.Lines.OrderBy(l => l.Sequence).Select(l => new FieldContactDisposalItemDto(null, l.RecordNumber)).ToList(),
        Version = disposal.ContentVersion,
    };
}

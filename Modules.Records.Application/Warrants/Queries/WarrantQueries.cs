using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants.Queries;

/// <summary>One warrant of the caller's agency (a sealed one only for holders of the sealed-warrant permission, D21).</summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record GetWarrantByIdQuery(Guid WarrantId) : IRequest<WarrantDto?>;

/// <summary>One warrant of the caller's agency by its record number.</summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Warrant, SubjectKey = nameof(RecordNumber))]
public sealed record GetWarrantByRecordNumberQuery(long RecordNumber) : IRequest<WarrantDto?>;

/// <summary>
/// One page of the agency's warrants. <paramref name="Search"/> matches the record number, the warrant number or the
/// court's case number, ignoring case (both sides lower-cased); over HTTP it travels in a request body, never a URL.
/// </summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.List)]
public sealed record GetWarrantsPageQuery(
    IReadOnlyList<WarrantStatus>? Statuses = null,
    Guid? TypeId = null,
    WarrantStateFileOwner? StateFileOwner = null,
    bool PastStatedExpiryOnly = false,
    // The validation worklist (D18): active warrants this agency enters whose validation falls due within this many days
    // (0 = overdue or due today). Null: no validation filter.
    int? ValidationDueWithinDays = null,
    bool CheckPendingOnly = false,
    bool StateClearPendingOnly = false,
    // Anything a person must act on: found no longer valid, not confirmed, a late recall, located, a deceased subject,
    // the state file clear pending (D5, D18, D19, D31, D33, D34).
    bool NeedsAttentionOnly = false,
    Guid? SubjectNameId = null,
    DateOnly? ReceivedFrom = null,
    DateOnly? ReceivedTo = null,
    DateOnly? IssuedFrom = null,
    DateOnly? IssuedTo = null,
    // A warrant or court case number, perhaps a sealed warrant's (D21): tokenized, never kept readable.
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.CourtDocumentNumber)] string? Search = null,
    [property: AuditKeep] string SortField = WarrantSortFields.Received,
    bool SortDescending = true,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<WarrantListItemDto>>
{
    public override string ToString() => $"{nameof(GetWarrantsPageQuery)} {{ PageNumber = {PageNumber}, PageSize = {PageSize} }}";
}

/// <summary>The columns the warrant list sorts by.</summary>
public static class WarrantSortFields
{
    public const string Received = "received";
    public const string Issued = "issued";
    public const string RecordNumber = "num";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Received, Issued, RecordNumber };
}

/// <summary>
/// The warrants of the caller's agency on a person, for their name record (D29): active first, cautions first on each.
/// Needs <see cref="Permissions.NameRead"/> as well (checked in the handler). Follows the person's merges. Under the
/// <c>RestrictedNotice</c> setting the sealed active warrants the caller may not read are one restricted item, first,
/// however many there are (D21), so the answer counts none of them; the access row names each by its id. The same item
/// stands for the active warrants on a name hidden from the caller by D15 that matches this one as the duplicate check on
/// create would stop on (roadmap 1.3, decision 6c: <see cref="HiddenNameMatches"/>), so it names neither. Null when the
/// answer would be empty and the name is not in the jurisdiction (another's, deleted, or none): told apart here rather
/// than by reading the name, which would add a View of it to the access trail. The HTTP route answers null with a 404;
/// a classic page, which shows a name it has already read, says no warrant is shown.
/// </summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Search, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record GetWarrantsForNameQuery(Guid NameId) : IRequest<IReadOnlyList<WarrantOnNameDto>?>;

/// <summary>
/// Which of up to 100 names have an active warrant the caller can see (the marker in a name list, D29). Needs
/// <see cref="Permissions.NameRead"/> as well. Names with none are left out. A marker is restricted when a sealed warrant
/// stands behind it (D21) or an active warrant on a name hidden from the caller that matches it (roadmap 1.3, decision 6c).
/// </summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Search)]
public sealed record GetActiveWarrantsForNamesQuery(IReadOnlyList<Guid> NameIds) : IRequest<IReadOnlyList<ActiveWarrantMarkerDto>>;

/// <summary>The lists a warrant form offers (state-gated, D4), the extradition choices and the settings.</summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Reference)]
public sealed record GetWarrantOptionsQuery : IRequest<WarrantOptionsDto>;

public sealed class GetWarrantsPageQueryValidator : AbstractValidator<GetWarrantsPageQuery>
{
    public GetWarrantsPageQueryValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.SortField).Must(WarrantSortFields.All.Contains).WithMessage("Unknown sort column.");
        RuleFor(x => x.Search).MaximumLength(Warrant.WarrantNumberMaxLength);
        RuleForEach(x => x.Statuses).IsInEnum();
        RuleFor(x => x.StateFileOwner).IsInEnum().When(x => x.StateFileOwner is not null);
        RuleFor(x => x.ValidationDueWithinDays).InclusiveBetween(0, 365).When(x => x.ValidationDueWithinDays is not null);
    }
}

public sealed class GetActiveWarrantsForNamesQueryValidator : AbstractValidator<GetActiveWarrantsForNamesQuery>
{
    public const int MaxNames = 100;

    public GetActiveWarrantsForNamesQueryValidator()
    {
        RuleFor(x => x.NameIds).Cascade(CascadeMode.Stop).NotNull().Must(ids => ids.Count <= MaxNames).WithMessage($"Ask for at most {MaxNames} names at a time.");
    }
}

public sealed class GetWarrantHandlers :
    IRequestHandler<GetWarrantByIdQuery, WarrantDto?>,
    IRequestHandler<GetWarrantByRecordNumberQuery, WarrantDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _user;

    public GetWarrantHandlers(IApplicationDbContext db, ICurrentUserContext user)
    {
        _db = db;
        _user = user;
    }

    public Task<WarrantDto?> Handle(GetWarrantByIdQuery request, CancellationToken cancellationToken) =>
        ReadAsync(w => w.Id == request.WarrantId, cancellationToken);

    public Task<WarrantDto?> Handle(GetWarrantByRecordNumberQuery request, CancellationToken cancellationToken) =>
        ReadAsync(w => w.RecordNumber == request.RecordNumber, cancellationToken);

    private async Task<WarrantDto?> ReadAsync(System.Linq.Expressions.Expression<Func<Warrant, bool>> predicate, CancellationToken cancellationToken)
    {
        var warrant = await _db.Warrants.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .FirstOrDefaultAsync(predicate, cancellationToken);
        if (warrant is null)
            return null;

        var agency = await WarrantAgency.ReadAsync(_db, warrant.AgencyId, cancellationToken);
        var presenter = await WarrantPresenter.LoadAsync(_db, agency, [warrant], DateTime.UtcNow, _user, cancellationToken);
        return presenter.ToDto(warrant, await WarrantRules.AdvisoriesAsync(_db, warrant, cancellationToken));
    }
}

public sealed class GetWarrantsPageHandler : IRequestHandler<GetWarrantsPageQuery, PagedResult<WarrantListItemDto>>
{
    private static readonly WarrantStateFileEntryKind?[] StateClearKinds =
        [WarrantStateFileEntryKind.Entered, WarrantStateFileEntryKind.Modified, WarrantStateFileEntryKind.Located];

    /// <summary>D19 in SQL: closed here while the latest state file entry still says it is in the state file.</summary>
    private static readonly System.Linq.Expressions.Expression<Func<Warrant, bool>> StateClearPending = w =>
        w.WarrantStatus != WarrantStatus.Active && w.StateFileOwner == WarrantStateFileOwner.ThisAgency && StateClearKinds.Contains(
            w.StateFileEntries.Where(e => e.WithdrawnAtUtc == null).OrderByDescending(e => e.On).ThenByDescending(e => e.RecordedAtUtc)
                .Select(e => (WarrantStateFileEntryKind?)e.Kind).FirstOrDefault());

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;

    public GetWarrantsPageHandler(IApplicationDbContext db, ITenantProvider tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<PagedResult<WarrantListItemDto>> Handle(GetWarrantsPageQuery request, CancellationToken cancellationToken)
    {
        var agency = await WarrantAgency.ReadAsync(_db, _tenant.GetAgencyId(), cancellationToken);
        var today = agency.Today(DateTime.UtcNow);
        var query = _db.Warrants.AsNoTracking().WhereVisibleTo(_db.Access);

        if (request.Statuses is { Count: > 0 } statuses)
        {
            var wanted = statuses.Distinct().ToList();
            query = query.Where(w => wanted.Contains(w.WarrantStatus));
        }
        if (request.TypeId is { } typeId)
            query = query.Where(w => w.TypeId == typeId);
        if (request.StateFileOwner is { } owner)
            query = query.Where(w => w.StateFileOwner == owner);
        if (request.PastStatedExpiryOnly)
            query = query.Where(w => w.WarrantStatus == WarrantStatus.Active && w.ExpiresOn != null && w.ExpiresOn < today);
        if (request.ValidationDueWithinDays is { } window)
        {
            // The same rule as WarrantValidationDue.DueOn, inverted into base-date cutoffs computed here (D18).
            var cutoff = today.AddDays(window);
            var firstBase = WarrantValidationDue.LatestFirstBase(cutoff, agency.FirstValidationDays);
            var validationBase = WarrantValidationDue.LatestValidationBase(cutoff, agency.ValidationMonths);
            query = query.Where(w => w.WarrantStatus == WarrantStatus.Active && w.StateFileOwner == WarrantStateFileOwner.ThisAgency
                && ((!w.ValidationBaseIsValidation && w.ValidationBaseOn <= firstBase)
                    || (w.ValidationBaseIsValidation && w.ValidationBaseOn <= validationBase)));
        }
        if (request.CheckPendingOnly)
            query = query.Where(w => w.WarrantStatus == WarrantStatus.Active && w.StateFileOwner == WarrantStateFileOwner.ThisAgency
                && !w.SecondPartyChecks.Any(c => c.SupersededAtUtc == null));
        if (request.StateClearPendingOnly)
            query = query.Where(StateClearPending);
        if (request.NeedsAttentionOnly)
        {
            // The deceased flag is a protective read (D34, D36): deleted names count, as the presenter's flag reads them,
            // so the worklist and the warrant agree. Read in a query of its own: lifting the names' soft-delete filter
            // inside this one would lift the warrants' too, and list deleted warrants.
            var activeSubjects = await query.Where(w => w.WarrantStatus == WarrantStatus.Active)
                .Select(w => w.SubjectNameId).Distinct().ToListAsync(cancellationToken);
            List<Guid> deceased = activeSubjects.Count == 0
                ? []
                : await _db.Names.AsNoTracking().ReadToDecide(_db.Access)
                    .Where(n => activeSubjects.Contains(n.Id) && n.DeceasedDate != null)
                    .Select(n => n.Id).ToListAsync(cancellationToken);
            query = query.Where(w =>
                // A late recall counts while the warrant stays served; with its service withdrawn it is the recall.
                (w.WarrantStatus == WarrantStatus.Served && w.StatusEntries.Any(s => s.WithdrawnAtUtc == null && s.IsLateRecall))
                || (w.WarrantStatus == WarrantStatus.Active && (
                    w.Locates.Any(l => l.WithdrawnAtUtc == null)
                    || w.Confirmations.Where(c => c.WithdrawnAtUtc == null && c.Outcome != WarrantConfirmationOutcome.NoAnswer).OrderByDescending(c => c.ConfirmedAtUtc).ThenByDescending(c => c.RecordedAtUtc)
                        .Select(c => (WarrantConfirmationOutcome?)c.Outcome).FirstOrDefault() == WarrantConfirmationOutcome.NotConfirmed
                    || w.Validations.Where(v => v.WithdrawnAtUtc == null).OrderByDescending(v => v.ValidatedOn).ThenByDescending(v => v.RecordedAtUtc)
                        .Select(v => (WarrantValidationOutcome?)v.Outcome).FirstOrDefault() == WarrantValidationOutcome.NoLongerValid
                    || deceased.Contains(w.SubjectNameId)))
                || (w.WarrantStatus != WarrantStatus.Active && w.StateFileOwner == WarrantStateFileOwner.ThisAgency && StateClearKinds.Contains(
                    w.StateFileEntries.Where(e => e.WithdrawnAtUtc == null).OrderByDescending(e => e.On).ThenByDescending(e => e.RecordedAtUtc)
                        .Select(e => (WarrantStateFileEntryKind?)e.Kind).FirstOrDefault())));
        }
        if (request.SubjectNameId is { } nameId)
            query = query.Where(w => w.SubjectNameId == nameId);
        if (request.ReceivedFrom is { } receivedFrom)
            query = query.Where(w => w.ReceivedOn >= receivedFrom);
        if (request.ReceivedTo is { } receivedTo)
            query = query.Where(w => w.ReceivedOn <= receivedTo);
        if (request.IssuedFrom is { } issuedFrom)
            query = query.Where(w => w.IssuedOn >= issuedFrom);
        if (request.IssuedTo is { } issuedTo)
            query = query.Where(w => w.IssuedOn <= issuedTo);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = long.TryParse(term, out var number)
                ? query.Where(w => w.RecordNumber == number || w.WarrantNumber.ToLower().Contains(term)
                                   || (w.CourtCaseNumber != null && w.CourtCaseNumber.ToLower().Contains(term)))
                : query.Where(w => w.WarrantNumber.ToLower().Contains(term)
                                   || (w.CourtCaseNumber != null && w.CourtCaseNumber.ToLower().Contains(term)));
        }

        var ordered = (request.SortField, request.SortDescending) switch
        {
            (WarrantSortFields.Issued, false) => query.OrderBy(w => w.IssuedOn).ThenBy(w => w.RecordNumber),
            (WarrantSortFields.Issued, true) => query.OrderByDescending(w => w.IssuedOn).ThenByDescending(w => w.RecordNumber),
            (WarrantSortFields.RecordNumber, false) => query.OrderBy(w => w.RecordNumber),
            (WarrantSortFields.RecordNumber, true) => query.OrderByDescending(w => w.RecordNumber),
            (_, false) => query.OrderBy(w => w.ReceivedOn).ThenBy(w => w.RecordNumber),
            (_, true) => query.OrderByDescending(w => w.ReceivedOn).ThenByDescending(w => w.RecordNumber),
        };

        var (rows, totalCount, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var presenter = await WarrantPresenter.LoadAsync(_db, agency, rows, DateTime.UtcNow, reader: null, cancellationToken, withLinks: false);
        return new PagedResult<WarrantListItemDto>(rows.Select(presenter.ToListItem).ToList(), totalCount, page, request.PageSize);
    }
}

/// <summary>
/// The warrants an arrest served (for the arrest page). Needs <see cref="Permissions.ArrestRead"/> and the arrest visible
/// to the caller, checked in the handler; a warrant the caller cannot see (sealed) is not listed.
/// </summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Search, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetWarrantsServedByArrestQuery(Guid ArrestId) : IRequest<IReadOnlyList<WarrantListItemDto>>;

public sealed class GetWarrantsServedByArrestHandler : IRequestHandler<GetWarrantsServedByArrestQuery, IReadOnlyList<WarrantListItemDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ICurrentUserContext _user;
    private readonly IAgencyModules _modules;

    public GetWarrantsServedByArrestHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IAgencyModules modules)
    {
        _db = db;
        _tenant = tenant;
        _user = user;
        _modules = modules;
    }

    public async Task<IReadOnlyList<WarrantListItemDto>> Handle(GetWarrantsServedByArrestQuery request, CancellationToken cancellationToken)
    {
        // Through PermissionRefusal, so an agency that switched Arrests off is told so (module-switched-off), as the pipeline
        // would tell it.
        if (!_user.HasPermission(Permissions.ArrestRead))
            throw PermissionRefusal.For(_modules, _db.Access.AgencyId, Permissions.ArrestRead);
        if (!await _db.Arrests.WhereVisibleTo(_db.Access).AnyAsync(a => a.Id == request.ArrestId, cancellationToken))
            throw new InvalidOperationException("Arrest not found.");

        var arrestId = request.ArrestId;
        var warrants = await _db.Warrants.AsNoTracking().WhereVisibleTo(_db.Access)
            .Where(w => w.Services.Any(s => s.ArrestId == arrestId && s.WithdrawnAtUtc == null))
            .OrderBy(w => w.RecordNumber)
            .ToListAsync(cancellationToken);
        if (warrants.Count == 0)
            return [];
        var agency = await WarrantAgency.ReadAsync(_db, _tenant.GetAgencyId(), cancellationToken);
        var presenter = await WarrantPresenter.LoadAsync(_db, agency, warrants, DateTime.UtcNow, reader: null, cancellationToken, withLinks: false);
        return warrants.Select(presenter.ToListItem).ToList();
    }
}

public sealed class GetWarrantsForNameHandlers :
    IRequestHandler<GetWarrantsForNameQuery, IReadOnlyList<WarrantOnNameDto>?>,
    IRequestHandler<GetActiveWarrantsForNamesQuery, IReadOnlyList<ActiveWarrantMarkerDto>>
{
    /// <summary>The longest chain of merges followed back (A into B, B into C ...), as <c>ActiveNames</c> follows forward.</summary>
    private const int MaxChain = 10;

    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ICurrentUserContext _user;

    public GetWarrantsForNameHandlers(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user)
    {
        _db = db;
        _tenant = tenant;
        _user = user;
    }

    public async Task<IReadOnlyList<WarrantOnNameDto>?> Handle(GetWarrantsForNameQuery request, CancellationToken cancellationToken)
    {
        WarrantRules.EnsurePermission(_user, Permissions.NameRead);
        // A name record hidden from the caller (only a juvenile subject, roadmap 1.3 D15) is not found here either, as its
        // page and its protection orders are not.
        if ((await AgencyScopeExtensions.HiddenNamesAsync(_db.JuvenileOnlyNameRecords, _db.Access, [request.NameId], cancellationToken)).Count > 0)
            return null;
        var personOf = await MergedNamesAsync([request.NameId], cancellationToken);
        var nameIds = personOf.Keys.ToList();

        var warrants = await _db.Warrants.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .Where(w => nameIds.Contains(w.SubjectNameId))
            .ToListAsync(cancellationToken);

        var agency = await WarrantAgency.ReadAsync(_db, _tenant.GetAgencyId(), cancellationToken);
        var restricted = await RestrictedAsync(agency, nameIds, cancellationToken);
        // Roadmap 1.3, decision 6c: the warrants on a name hidden from the caller (D15) that matches this one stand behind
        // the same restricted item, so a duplicate created for a hidden juvenile still shows that a warrant is on file.
        var pastD15 = await PastHiddenNamesAsync(agency, [request.NameId], cancellationToken);
        if (warrants.Count == 0 && restricted.Count == 0 && pastD15.Count == 0)
            return await NameExistsAsync(request.NameId, cancellationToken) ? [] : null;

        var presenter = await WarrantPresenter.LoadAsync(_db, agency, warrants, DateTime.UtcNow, _user, cancellationToken, withLinks: false);
        // D21: one restricted item stands for every sealed warrant behind it, so the answer gives no count of them.
        var sealedIds = restricted.Select(r => r.Id).Concat(pastD15.Select(w => w.Id)).Distinct().Order().ToList();
        WarrantOnNameDto[] notice = sealedIds.Count == 0 ? [] : [WarrantPresenter.Restricted(sealedIds[0])];
        return new WarrantsOnName(
            notice.Concat(warrants
                .OrderByDescending(w => w.IsActive())
                .ThenByDescending(w => w.ReceivedOn)
                .ThenByDescending(w => w.RecordNumber)
                .Select(presenter.ToOnName))
                .ToList(),
            sealedIds);
    }

    /// <summary>
    /// For an empty answer: whether the name is in the caller's jurisdiction and not deleted, as reading it would find it.
    /// Read to decide: only that leaves this method, and the request's own row (a Search naming the person) is the only one
    /// written, never a View of the name.
    /// </summary>
    private Task<bool> NameExistsAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenant.GetJurisdictionId();
        return _db.Names.AsNoTracking().AnyAsync(n => n.Id == nameId && n.JurisdictionId == jurisdictionId, cancellationToken);
    }

    public async Task<IReadOnlyList<ActiveWarrantMarkerDto>> Handle(GetActiveWarrantsForNamesQuery request, CancellationToken cancellationToken)
    {
        WarrantRules.EnsurePermission(_user, Permissions.NameRead);
        if (request.NameIds.Count == 0)
            return [];

        var personOf = await MergedNamesAsync(request.NameIds.Distinct().ToList(), cancellationToken);
        var nameIds = personOf.Keys.ToList();
        var active = await _db.Warrants.AsNoTracking()
            .WhereVisibleTo(_db.Access)
            .Where(w => w.WarrantStatus == WarrantStatus.Active && nameIds.Contains(w.SubjectNameId))
            .Select(w => w.SubjectNameId)
            .ToListAsync(cancellationToken);

        var agency = await WarrantAgency.ReadAsync(_db, _tenant.GetAgencyId(), cancellationToken);
        var restricted = await RestrictedAsync(agency, nameIds, cancellationToken);
        // Roadmap 1.3, decision 6c: a warrant on a hidden name that matches the asked one makes its marker restricted.
        var pastD15 = await PastHiddenNamesAsync(agency, request.NameIds.Distinct().ToList(), cancellationToken);

        return request.NameIds.Distinct()
            .Select(asked => new
            {
                asked,
                Count = active.Count(n => personOf[n] == asked),
                Sealed = restricted.Where(r => personOf[r.NameId] == asked).Select(r => r.Id)
                    .Concat(pastD15.Where(w => w.Probe == asked).Select(w => w.Id)).ToList(),
            })
            .Where(x => x.Count > 0 || x.Sealed.Count > 0)
            .Select(x => new ActiveWarrantMarkerDto(x.asked, x.Count, x.Sealed.Count > 0))
            .ToList();
    }

    /// <summary>
    /// D21 under <c>RestrictedNotice</c>: the sealed active warrants of the agency on these names that the caller cannot
    /// read. Read to decide (#284): only that each exists leaves this method, never a fact of the warrant.
    /// </summary>
    private async Task<IReadOnlyList<(Guid Id, Guid NameId)>> RestrictedAsync(
        WarrantAgency agency, IReadOnlyList<Guid> nameIds, CancellationToken cancellationToken)
    {
        var access = _db.Access;
        if (!agency.ShowsRestrictedNotice || !access.CanReadWarrants || access.CanReadSealedWarrants || access.AgencyId == Guid.Empty)
            return [];
        var agencyId = access.AgencyId;
        return (await _db.Warrants.AsNoTracking()
                .Where(w => w.AgencyId == agencyId && w.IsSealed && w.WarrantStatus == WarrantStatus.Active && nameIds.Contains(w.SubjectNameId))
                .Select(w => new { w.Id, w.SubjectNameId })
                .ToListAsync(cancellationToken))
            .Select(w => (w.Id, w.SubjectNameId))
            .ToList();
    }

    /// <summary>
    /// Roadmap 1.3, decision 6c (<see cref="HiddenNameMatches"/>): the active warrants of the agency the caller would be told
    /// of on a name they can see (one they may read, or a sealed one under D21's notice), on a name hidden from them by D15
    /// that matches one of <paramref name="probes"/>, each with the probe it matches. Read to decide: only that each exists
    /// leaves the handler, never a fact of the warrant or of the hidden name.
    /// </summary>
    private async Task<IReadOnlyList<(Guid Id, Guid Probe)>> PastHiddenNamesAsync(
        WarrantAgency agency, IReadOnlyList<Guid> probes, CancellationToken cancellationToken)
    {
        var access = _db.Access;
        if (probes.Count == 0 || access.SeesEveryName || !access.CanReadWarrants || access.AgencyId == Guid.Empty)
            return [];
        var agencyId = access.AgencyId;
        var juvenileOnly = _db.JuvenileOnlyNameRecords.Select(j => j.NameId);
        var told = agency.ShowsRestrictedNotice || access.CanReadSealedWarrants
            ? _db.Warrants.AsNoTracking().Where(w => w.AgencyId == agencyId)
            : _db.Warrants.AsNoTracking().Where(w => w.AgencyId == agencyId && !w.IsSealed);
        var onHidden = await told
            .Where(w => w.WarrantStatus == WarrantStatus.Active && juvenileOnly.Contains(w.SubjectNameId))
            .Select(w => new { w.Id, w.SubjectNameId })
            .ToListAsync(cancellationToken);
        if (onHidden.Count == 0)
            return [];

        var matches = await HiddenNameMatches.FindAsync(
            _db, _tenant.GetJurisdictionId(), probes, onHidden.Select(w => w.SubjectNameId).Distinct().ToList(), cancellationToken);
        return [.. from match in matches
                   from w in onHidden
                   where match.Value.Contains(w.SubjectNameId)
                   select (w.Id, match.Key)];
    }

    /// <summary>
    /// Each asked name and every name merged into it, mapped to the asked name (a backstop for D27: a merge moves the
    /// subjects anyway).
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> MergedNamesAsync(IReadOnlyList<Guid> asked, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenant.GetJurisdictionId();
        var personOf = asked.ToDictionary(id => id, id => id);
        var frontier = asked.ToList();
        for (var i = 0; i < MaxChain && frontier.Count > 0; i++)
        {
            var current = frontier;
            // Read to decide (D36): only the mapping leaves this method, never a name, and a merged-away name counts
            // whether or not it has since been deleted.
            var merged = await _db.Names.AsNoTracking()
                .ReadToDecide(_db.Access)
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId != null && current.Contains(n.MergedIntoNameId.Value))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToListAsync(cancellationToken);
            frontier = [];
            foreach (var m in merged)
                if (personOf.TryAdd(m.Id, personOf[m.Into]))
                    frontier.Add(m.Id);
        }
        return personOf;
    }
}

public sealed class GetWarrantOptionsHandler : IRequestHandler<GetWarrantOptionsQuery, WarrantOptionsDto>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenant;
    private readonly ISender _sender;

    public GetWarrantOptionsHandler(IApplicationDbContext db, ITenantProvider tenant, ISender sender)
    {
        _db = db;
        _tenant = tenant;
        _sender = sender;
    }

    public async Task<WarrantOptionsDto> Handle(GetWarrantOptionsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenant.GetAgencyId();
        var agency = await WarrantAgency.ReadAsync(_db, agencyId, cancellationToken);
        string[] types = [PicklistTypes.WarrantType, PicklistTypes.WarrantCaution, PicklistTypes.WarrantBondType, PicklistTypes.WarrantAttemptResult];

        // A list the agency has never used is seeded with its state's defaults, as every picklist is on first use.
        var held = await _db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && types.Contains(p.PicklistType))
            .Select(p => p.PicklistType)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var type in types.Except(held))
            await _sender.Send(new SeedDefaultPicklistItemsCommand(type), cancellationToken);

        var items = await _db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.IsActive && types.Contains(p.PicklistType))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Label)
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.Label })
            .ToListAsync(cancellationToken);

        // D4: another state's items are never offered, whatever the picklist holds.
        IReadOnlyList<WarrantOptionDto> Of(string type) => items
            .Where(i => i.PicklistType == type && StateMarkedValues.IsAvailableFor(i.Value, agency.State.Code))
            .Select(i => new WarrantOptionDto(i.Id, i.Value, i.Label))
            .ToList();

        return new WarrantOptionsDto(
            Of(PicklistTypes.WarrantType),
            Of(PicklistTypes.WarrantCaution),
            Of(PicklistTypes.WarrantBondType),
            Of(PicklistTypes.WarrantAttemptResult),
            Enum.GetValues<ExtraditionLimit>().Select(e => new WarrantExtraditionOptionDto(
                e, ExtraditionCodes.Describe(e), ExtraditionCodes.For(e, WarrantLevel.Felony), ExtraditionCodes.For(e, WarrantLevel.Misdemeanor),
                ExtraditionCodes.NeedsLimitsText(e))).ToList(),
            agency.FirstValidationDays,
            agency.ValidationMonths,
            agency.SealedNotice);
    }
}

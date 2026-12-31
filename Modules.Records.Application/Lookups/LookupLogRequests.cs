using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Lookups;

/// <summary>One's own lookups, the latest first, with what was asked as typed (roadmap 1G.1, D18, D32): to see what one ran, and to run it again.</summary>
/// <param name="From">The first day, on the agency's calendar; null for the first there is.</param>
[RequiresPermission(Permissions.LookupRun)]
[Audited(AuditKind.List)]
public sealed record GetMyLookupsQuery(
    LookupKind? Kind = null, DateOnly? From = null, DateOnly? To = null, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<MyLookupDto>>;

/// <param name="Asked">What was asked; null on a refused one, which kept none of it, and where the record it was run for may not be seen any more.</param>
public sealed record MyLookupDto(LookupLogRowDto Lookup, LookupFields? Asked) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => Lookup.GetAuditSubject();

    public override string ToString() => Lookup.ToString();
}

public sealed class GetMyLookupsValidator : AbstractValidator<GetMyLookupsQuery>
{
    public GetMyLookupsValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        this.AddLookupDayRules(x => x.Kind, x => x.From, x => x.To);
    }
}

public sealed class GetMyLookupsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users, IFieldProtector protector)
    : IRequestHandler<GetMyLookupsQuery, PagedResult<MyLookupDto>>
{
    public async Task<PagedResult<MyLookupDto>> Handle(GetMyLookupsQuery request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var me = tenant.GetUserId();
        var reading = new LookupLogReading(db, tenant, user, users, protector, tokens: null, limiter: null, LookupLogUse.List, ownList: true);
        var mine = await reading.BetweenAsync(reading.OfAgency().Where(l => l.AskedByUserId == me), request.Kind, request.From, request.To, cancellationToken);
        var page = await reading.PageOfAsync(mine, request.PageNumber, request.PageSize, cancellationToken);
        var rows = await reading.ToDtosAsync(page.Items, cancellationToken);
        return new PagedResult<MyLookupDto>(rows.Zip(page.Items, (row, read) => new MyLookupDto(row, read.Text?.Fields)).ToList(), page.TotalCount, page.PageNumber, page.PageSize);
    }
}

/// <summary>
/// The lookups run for one record, the latest first (roadmap 1G.1, D18): who, when and which kind, for whoever can see the record. What was asked is told to the person who asked it
/// alone; a holder of <c>lookup.audit</c> opens it in the log (<see cref="OpenLookupAskedQuery"/>), which records that they did.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetRecordLookupsQuery([property: AuditKeep] string RecordType, Guid RecordId, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<RecordLookupDto>>, IAuditSubjectSource
{
    /// <summary>The record whose lookups are listed.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(RecordType, RecordId)];
}

/// <param name="Mine">The reader ran it.</param>
/// <param name="Asked">What was asked, where the reader ran it; null for everybody else's.</param>
public sealed record RecordLookupDto(
    Guid Id, DateTime AskedAtUtc, string AskedBy, LookupKind Kind, LookupOutcome Outcome, string Ended, bool Mine, LookupFields? Asked) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Lookup, Id);

    public override string ToString() => $"(lookup {Id} of a record)";
}

public sealed class GetRecordLookupsValidator : AbstractValidator<GetRecordLookupsQuery>
{
    public GetRecordLookupsValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.RecordType).Must(t => LookupReasonRecords.Types.Contains(t)).WithMessage("Choose a report, a case, a contact, a warrant, an evidence item or a call.");
        RuleFor(x => x.RecordId).NotEmpty();
    }
}

public sealed class GetRecordLookupsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users, IFieldProtector protector, IAgencyModules modules)
    : IRequestHandler<GetRecordLookupsQuery, PagedResult<RecordLookupDto>>
{
    public const string RecordNotFound = "Record not found.";

    public async Task<PagedResult<RecordLookupDto>> Handle(GetRecordLookupsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        // The permission is of the records, so the module that these belong to is asked about here.
        if (!modules.IsEnabled(agencyId, ModuleCatalog.Lookups))
            throw PermissionRefusal.For(modules, agencyId, Permissions.LookupRun);
        if (!await LookupReasonRecords.SeesAsync(db, request.RecordType, request.RecordId, cancellationToken))
            throw new InvalidOperationException(RecordNotFound);

        var me = tenant.GetUserId();
        var reading = new LookupLogReading(db, tenant, user, users, protector, tokens: null, limiter: null, LookupLogUse.List, ownList: true);
        var (rows, total, page) = await LookupLogReading.NewestFirst(reading.OfAgency().Where(l => l.RecordType == request.RecordType && l.RecordId == request.RecordId))
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        // Nobody else's is even opened.
        var mine = (await reading.ReadAsync(rows.Where(r => r.AskedByUserId == me).ToList(), cancellationToken)).ToDictionary(r => r.Row.Id);
        var names = await users.GetDisplayNamesAsync(rows.Select(r => r.AskedByUserId).Distinct(), cancellationToken);
        return new PagedResult<RecordLookupDto>(rows.Select(r => new RecordLookupDto(
            r.Id, r.AskedAtUtc, names.GetValueOrDefault(r.AskedByUserId, LookupLogReading.UnknownUser), r.Kind, r.Outcome, LookupLogWords.Of(r.Outcome, r.Refusal), mine.ContainsKey(r.Id),
            mine.GetValueOrDefault(r.Id)?.Text?.Fields)).ToList(), total, page, request.PageSize);
    }
}

/// <summary>
/// The agency's lookups, the latest first, for its terminal coordinator and its auditors (roadmap 1G.1, D11, D18, D32): who ran what kind, when, why, for whom and how it ended, by
/// person, day, kind and outcome, and by an identifier that was asked. It never says what was asked (<see cref="OpenLookupAskedQuery"/>), and nothing of an answer is there to say.
/// </summary>
/// <param name="Find">An identifier that was asked: only lookups that withhold nothing from the reader are found by it, and only those are counted.</param>
[RequiresPermission(Permissions.LookupAudit)]
[Audited(AuditKind.Search)]
public sealed record GetLookupLogQuery(
    Guid? AskedByUserId = null, LookupKind? Kind = null, LookupOutcome? Outcome = null, DateOnly? From = null, DateOnly? To = null, LookupLogFind? Find = null, int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<LookupLogRowDto>>, ILookupLogFilter;

public sealed class GetLookupLogValidator : AbstractValidator<GetLookupLogQuery>
{
    public GetLookupLogValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        this.AddLookupLogFilterRules();
    }
}

public sealed class GetLookupLogHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users, IFieldProtector protector, IAuditIdentifierTokenLookup? tokens = null,
    AuditIdentifierLookupLimiter? limiter = null) : IRequestHandler<GetLookupLogQuery, PagedResult<LookupLogRowDto>>
{
    public async Task<PagedResult<LookupLogRowDto>> Handle(GetLookupLogQuery request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var reading = new LookupLogReading(db, tenant, user, users, protector, tokens, limiter, LookupLogUse.List);
        var page = await reading.PageAsync(request, request.PageNumber, request.PageSize, cancellationToken);
        return new PagedResult<LookupLogRowDto>(await reading.ToDtosAsync(page.Items, cancellationToken), page.TotalCount, page.PageNumber, page.PageSize);
    }
}

/// <summary>
/// What was asked in one lookup of the log (roadmap 1G.1, D18): a view of its own in the audit trail, which names the lookup, and the victim's pseudonym where a holder of
/// <c>records.pseudonym</c> may have been shown the name behind it (D32).
/// </summary>
[RequiresPermission(Permissions.LookupAudit)]
[Audited(AuditKind.View, Subject = AuditSubjects.Lookup, SubjectKey = nameof(Id))]
public sealed record OpenLookupAskedQuery(Guid Id) : IRequest<LookupAskedDto>;

/// <param name="Asked">The fields as they were sent; null on a refused lookup, which kept none, and where they cannot be read.</param>
/// <param name="Ori">The agency's ORI as sent.</param>
/// <param name="StateUserId">The operator's state-issued ID as sent.</param>
/// <param name="ConnectionName">The connection it went through, as it is called now.</param>
/// <param name="RunAgainOfId">The person's earlier lookup that this one ran again.</param>
public sealed record LookupAskedDto(
    LookupLogRowDto Lookup, LookupFields? Asked, string? Ori, string? StateUserId, string? DeviceName, string? ConnectionName, Guid? RunAgainOfId)
{
    public override string ToString() => $"(what was asked in lookup {Lookup.Id})";
}

public sealed class OpenLookupAskedHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext user, IUserLookupService users, IFieldProtector protector, IAuditIdentifierTokenLookup? tokens = null)
    : IRequestHandler<OpenLookupAskedQuery, LookupAskedDto>
{
    public async Task<LookupAskedDto> Handle(OpenLookupAskedQuery request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var reading = new LookupLogReading(db, tenant, user, users, protector, tokens, limiter: null, LookupLogUse.Opening);
        var row = await reading.OfAgency().Include(l => l.Sources).Include(l => l.Tokens).SingleOrDefaultAsync(l => l.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException(GetLookupHandler.NotFound);
        var read = (await reading.ReadAsync([row], cancellationToken)).Single();
        if (read.Withheld != LookupWithheld.None)
            throw new LookupWithheldException(read.Withheld);
        // Before it is handed over, as every showing of a protected name is.
        LookupProtectedNames.RecordShown(read.Protection);
        var connection = row.ConnectionId is { } id
            ? await db.InterfaceConnections.AsNoTracking().Where(c => c.Id == id).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken) : null;
        return new LookupAskedDto(
            (await reading.ToDtosAsync([read], cancellationToken)).Single(), read.Text?.Fields, row.Ori, row.StateUserId, row.DeviceName, connection, row.RunAgainOfId);
    }
}

using System.Globalization;
using System.Text.Json.Serialization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Public;

// Outside the agency (roadmap 1.21, Documents/specs/1.21-reports.md, D37 to D43): the media blotter and public statistics are
// prepared by one person, read and issued by another (D40), and stored as they left. Every request needs reports.public; the
// handlers add the restricted permissions and the reads (PublicOutputAccess), and preparing the agency's preparer roles.

// ---------------------------------------------------------------------------------------------
// Prepare
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Prepares the media blotter for one agency-local date (D38, D39, D40), with the preparer's decisions about held rows: the
/// people whose age they confirm "not under the age at the time" (<see cref="ConfirmedAges"/>) and the held rows they leave out
/// (<see cref="LeftOutRows"/>). Audited as a List naming every record on it, held rows included; the records left out under
/// D39(a) are counted for the preparer, never named.
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.List)]
public sealed record PrepareMediaBlotterCommand(
    DateOnly Date,
    [property: AuditKeep] IReadOnlyList<string>? ConfirmedAges = null,
    [property: AuditKeep] IReadOnlyList<string>? LeftOutRows = null) : IRequest<PreparedBlotterDto>;

/// <summary>
/// Prepares a table of public statistics from the fixed catalogue (D41) for one complete calendar period, starting on
/// <see cref="Start"/>, once the period's media blotters have all closed (<c>public-output-period-open</c>, 422, until then:
/// the owner's ruling of 4 December, <see cref="PublicPeriods"/>). Audited as a Report naming no record (D30), with its figures
/// and how many were suppressed.
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.Report)]
public sealed record PreparePublicStatisticsCommand(
    [property: AuditKeep] string Table,
    [property: AuditKeep] string Period,
    DateOnly Start) : IRequest<PreparedStatisticsDto>;

/// <summary>A prepared blotter as its preparer or issuer reads it: every row with its record and treatment, and what prints.</summary>
/// <param name="LeftOut">Records left out under D39(a), counted for the preparer only: null when read back.</param>
/// <param name="Held">Held rows not yet decided (D39(c)): it cannot be issued while any is.</param>
public sealed record PreparedBlotterDto(
    Guid Id, string Version, DateOnly Date, string Fingerprint, string Status, DateTime PreparedAtUtc, string? PreparedBy,
    bool MayIssue, int? LeftOut, int Held, int Entries, string Marking, IReadOnlyList<string> Notes, IReadOnlyList<BlotterRowContent> Rows) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Rows.Select(r => AuditSubject.ById(r.RecordType, r.RecordId)).Distinct();
}

/// <summary>A cell of a public table as a client reads it: a suppressed figure's value is null (D43), never the count.</summary>
public sealed record PublicTableCellDto(string Column, int? Value, PublicSuppression Suppression, string Shown);

public sealed record PublicTableRowDto(string Key, string Label, IReadOnlyList<PublicTableCellDto> Cells);

/// <summary>A prepared public table as it will print.</summary>
public sealed record PublicTableDto(
    string Table, string Title, string Period, DateOnly From, DateOnly To, string Unit, string RowHeading, IReadOnlyList<PublicHeading> Columns,
    IReadOnlyList<PublicTableRowDto> Rows, PublicTableRowDto? Total, string Marking, IReadOnlyList<string> Notes, string Counting, int Minimum)
{
    internal static PublicTableDto Of(PublicTableContent c)
    {
        PublicTableRowDto Row(PublicTableRow r) => new(r.Key, r.Label,
            r.Cells.Select(cell => new PublicTableCellDto(cell.Column, cell.Suppressed ? null : cell.Value, cell.Suppression, cell.Printed(c.Minimum))).ToList());
        return new PublicTableDto(c.Table, c.Title, c.Period, c.From, c.To, c.Unit, c.RowHeading, c.Columns, c.Rows.Select(Row).ToList(),
            c.Total is null ? null : Row(c.Total), c.Marking, c.Notes, c.Counting, c.Minimum);
    }
}

/// <summary>A prepared table of public statistics. Its audit row says what ran and how many figures it suppressed (D30).</summary>
public sealed record PreparedStatisticsDto(
    Guid Id, string Version, string Fingerprint, string Status, DateTime PreparedAtUtc, string? PreparedBy, bool MayIssue, PublicTableDto Table,
    [property: JsonIgnore] int RecordsCounted) : IAuditReportSummary
{
    public AuditReportSummary GetAuditReportSummary()
    {
        var cells = Table.Rows.Append(Table.Total).OfType<PublicTableRowDto>().SelectMany(r => r.Cells).ToList();
        return new(Table.Table, null, 1, ReportAudience.Public, Table.From, Table.To, PreparedAtUtc, RecordsCounted, cells.Count,
            cells.Count(c => c.Suppression != PublicSuppression.None));
    }
}

public sealed class PrepareMediaBlotterValidator : AbstractValidator<PrepareMediaBlotterCommand>
{
    public PrepareMediaBlotterValidator()
    {
        RuleFor(x => x.Date).Must(d => d.Year is >= 2000 and <= 2100).WithMessage("Choose a date from 2000 on.");
        RuleFor(x => x.ConfirmedAges).Must(Fits).WithMessage($"At most {PublicOutputs.MaxDecisions} keys, each at most {PublicOutputs.KeyMaxLength} characters.");
        RuleFor(x => x.LeftOutRows).Must(Fits).WithMessage($"At most {PublicOutputs.MaxDecisions} keys, each at most {PublicOutputs.KeyMaxLength} characters.");
        // The prepared output records both lists as its decisions, at most MaxDecisions in all: refused here, before the blotter is built.
        RuleFor(x => x.LeftOutRows)
            .Must((x, _) => (x.ConfirmedAges?.Count ?? 0) + (x.LeftOutRows?.Count ?? 0) <= PublicOutputs.MaxDecisions)
            .WithMessage($"At most {PublicOutputs.MaxDecisions} decisions, confirmed ages and left-out rows together, can be recorded at once.");
    }

    private static bool Fits(IReadOnlyList<string>? keys) =>
        keys is null || (keys.Count <= PublicOutputs.MaxDecisions && keys.All(k => !string.IsNullOrWhiteSpace(k) && k.Length <= PublicOutputs.KeyMaxLength));
}

public sealed class PreparePublicStatisticsValidator : AbstractValidator<PreparePublicStatisticsCommand>
{
    public PreparePublicStatisticsValidator()
    {
        RuleFor(x => x.Table).Must(t => PublicTables.Find(t) is not null)
            .WithMessage($"Choose a public table: {string.Join(", ", PublicTables.All.Select(t => t.Key))}.");
        RuleFor(x => x.Period).Must((x, period) => PublicTables.Find(x.Table)?.Periods.Contains(period) ?? PublicOutputs.Periods.Contains(period))
            .WithMessage(x => PublicTables.Find(x.Table) is { } t
                ? $"The table {t.Key} is issued for: {string.Join(", ", t.Periods)}."
                : $"Choose a period: {string.Join(", ", PublicOutputs.Periods)}.");
        RuleFor(x => x.Start).Must(d => d.Year is >= 2000 and <= 2100).WithMessage("Choose a period from 2000 on.");
        RuleFor(x => x.Start).Must((x, start) => !PublicOutputs.Periods.Contains(x.Period) || PublicOutputs.CalendarPeriod(x.Period, start).Start == start)
            .WithMessage("Start on the first day of a calendar month, quarter or year.");
    }
}

public sealed class PrepareMediaBlotterHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory, IUserLookupService users, IMugshotStorageService storage)
    : IRequestHandler<PrepareMediaBlotterCommand, PreparedBlotterDto>
{
    public async Task<PreparedBlotterDto> Handle(PrepareMediaBlotterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);
        await PublicOutputAccess.RequirePreparerRoleAsync(db, currentUser, agencyId, settings, cancellationToken);
        var reads = PublicOutputRules.BlotterReads(currentUser, modules, agencyId);
        if (request.Date > PublicOutputRules.Today(settings))
            throw new DomainException("public-output.date", "A media blotter is for today or a day before it.");
        await PublicOutputAccess.RequireReadyAsync(db, agencyId, settings, cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var confirmed = (request.ConfirmedAges ?? []).ToHashSet(StringComparer.Ordinal);
        var leftOut = (request.LeftOutRows ?? []).ToHashSet(StringComparer.Ordinal);
        var build = await MediaBlotter.BuildAsync(db, printer, settings, reads, request.Date, confirmed, leftOut, cancellationToken);

        // A decision names a person held on this blotter, or a held row: anything else is refused, never kept unused.
        if (confirmed.FirstOrDefault(k => !build.AgeKeys.Contains(k)) is { } person)
            throw new DomainException("public-output.decision", $"\"{person}\" is not a person held on this blotter.");
        if (leftOut.FirstOrDefault(k => !build.HeldRowKeys.Contains(k)) is { } row)
            throw new DomainException("public-output.decision", $"\"{row}\" is not a row held on this blotter. Only a held row can be left out.");

        var userId = tenant.GetUserId();
        var decisions = confirmed.Order(StringComparer.Ordinal).Select(k => (PublicOutputs.AgeConfirmed, k))
            .Concat(leftOut.Order(StringComparer.Ordinal).Select(k => (PublicOutputs.LeftOut, k)))
            .ToList();
        var prepared = PreparedPublicOutput.PrepareBlotter(tenant.GetJurisdictionId(), agencyId, request.Date,
            PublicOutputContent.Serialize(build.Content), PublicOutputContent.Fingerprint(build.Content),
            build.Content.Rows.Count(r => r.Prints), build.UndecidedHeld, decisions, userId, DateTime.UtcNow);
        db.PreparedPublicOutputs.Add(prepared);
        await db.SaveChangesAsync(cancellationToken);

        var name = await users.GetDisplayNameAsync(userId, cancellationToken);
        return PublicOutputRules.Blotter(prepared, new ShownBlotter(build.Content, prepared.RowCount, prepared.HeldCount), name,
            PublicOutputRules.MayIssue(prepared, currentUser, modules, agencyId, settings, userId, prepared.HeldCount), build.LeftOut);
    }
}

public sealed class PreparePublicStatisticsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory, IUserLookupService users, IMugshotStorageService storage)
    : IRequestHandler<PreparePublicStatisticsCommand, PreparedStatisticsDto>
{
    public async Task<PreparedStatisticsDto> Handle(PreparePublicStatisticsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);
        await PublicOutputAccess.RequirePreparerRoleAsync(db, currentUser, agencyId, settings, cancellationToken);
        var table = PublicTables.Find(request.Table)!;
        PublicOutputRules.RequireTableReads(currentUser, modules, agencyId, table);
        var (from, to) = PublicOutputs.CalendarPeriod(request.Period, request.Start);
        if (to >= PublicOutputRules.Today(settings))
            throw new DomainException("public-output.period", "Public statistics are issued only for a calendar period that has ended.");
        await PublicOutputAccess.RequireReadyAsync(db, agencyId, settings, cancellationToken);
        // The owner's ruling of 4 December: never for a period still being blottered.
        await PublicPeriods.RequireBlottersClosedAsync(db, settings, table, request.Period, from, to, cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var before = await PublicOutputRules.EarlierIssuesAsync(db, table.Key, request.Period, from, cancellationToken);
        var content = await PublicStatistics.BuildAsync(db, settings, printer, table, request.Period, from, to, now, before, cancellationToken);

        var userId = tenant.GetUserId();
        var prepared = PreparedPublicOutput.PrepareStatistics(tenant.GetJurisdictionId(), agencyId, table.Key, request.Period, from, to,
            PublicOutputContent.Serialize(content), PublicOutputContent.Fingerprint(content), content.AllCells.Count(), userId, now);
        db.PreparedPublicOutputs.Add(prepared);
        await db.SaveChangesAsync(cancellationToken);

        var name = await users.GetDisplayNameAsync(userId, cancellationToken);
        return PublicOutputRules.Statistics(prepared, content, name,
            PublicOutputRules.MayIssue(prepared, currentUser, modules, agencyId, settings, userId, prepared.HeldCount));
    }
}

// ---------------------------------------------------------------------------------------------
// Read what was prepared
// ---------------------------------------------------------------------------------------------

/// <summary>
/// A prepared output as it will print, for the issuer to read before issuing (D40): a blotter with every row and the record
/// it is about, or a table with every figure as it prints (a suppressed figure's value null). It needs the preparer's reads,
/// since a blotter row names its record for the reader; audited as a view of the output, naming the blotter's records.
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.View, Subject = AuditSubjects.PublicOutput, SubjectKey = nameof(Id))]
public sealed record GetPreparedPublicOutputQuery(Guid Id) : IRequest<PreparedPublicOutputDto?>;

/// <summary>One prepared output: a blotter or a statistics table.</summary>
public sealed record PreparedPublicOutputDto(string Kind, PreparedBlotterDto? Blotter, PreparedStatisticsDto? Statistics) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Blotter?.GetAuditSubjects() ?? [];
}

public sealed class GetPreparedPublicOutputValidator : AbstractValidator<GetPreparedPublicOutputQuery>
{
    public GetPreparedPublicOutputValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class GetPreparedPublicOutputHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, IUserLookupService users)
    : IRequestHandler<GetPreparedPublicOutputQuery, PreparedPublicOutputDto?>
{
    public async Task<PreparedPublicOutputDto?> Handle(GetPreparedPublicOutputQuery request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var prepared = await PublicOutputRules.Prepared(db).AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (prepared is null)
            return null;
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);
        var name = await users.GetDisplayNameAsync(prepared.PreparedByUserId, cancellationToken);
        if (prepared.Kind == PublicOutputs.MediaBlotter)
        {
            PublicOutputRules.BlotterReads(currentUser, modules, agencyId);
            var shown = (await PublicOutputRules.ShownAsync(db, [prepared], cancellationToken))[prepared.Id];
            return new(prepared.Kind, PublicOutputRules.Blotter(prepared, shown, name,
                PublicOutputRules.MayIssue(prepared, currentUser, modules, agencyId, settings, tenant.GetUserId(), shown.Held), leftOut: null), null);
        }
        var mayIssue = PublicOutputRules.MayIssue(prepared, currentUser, modules, agencyId, settings, tenant.GetUserId(), prepared.HeldCount);
        if (PublicTables.Find(prepared.Table) is { } table)
            PublicOutputRules.RequireTableReads(currentUser, modules, agencyId, table);
        var statistics = PublicOutputContent.Deserialize<PublicTableContent>(prepared.ContentJson);
        return new(prepared.Kind, null, PublicOutputRules.Statistics(prepared, statistics, name, mayIssue));
    }
}

/// <summary>The outputs prepared and waiting for issue, newest first (at most 100). Names no record: a reference read.</summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.Reference)]
public sealed record GetPreparedPublicOutputsQuery : IRequest<IReadOnlyList<PreparedPublicOutputSummary>>;

/// <summary>A prepared output in the list: what it is, who prepared it, and whether the reader may issue it.</summary>
public sealed record PreparedPublicOutputSummary(
    Guid Id, string Kind, string Version, DateOnly? Date, string? Table, string? Period, DateOnly? From, DateOnly? To, int Entries, int Held,
    DateTime PreparedAtUtc, string? PreparedBy, bool PreparedByYou, bool MayIssue);

public sealed class GetPreparedPublicOutputsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, IUserLookupService users)
    : IRequestHandler<GetPreparedPublicOutputsQuery, IReadOnlyList<PreparedPublicOutputSummary>>
{
    public const int Max = 100;

    public async Task<IReadOnlyList<PreparedPublicOutputSummary>> Handle(GetPreparedPublicOutputsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);
        var prepared = await db.PreparedPublicOutputs.AsNoTracking()
            .Where(p => p.Status == PublicOutputs.Prepared)
            .OrderByDescending(p => p.PreparedAtUtc)
            .Take(Max)
            .ToListAsync(cancellationToken);
        var names = await users.GetDisplayNamesAsync(prepared.Select(p => p.PreparedByUserId).Distinct(), cancellationToken);
        var userId = tenant.GetUserId();
        var shown = await PublicOutputRules.ShownAsync(db, prepared.Where(p => p.Kind == PublicOutputs.MediaBlotter).ToList(), cancellationToken);
        return prepared.Select(p =>
        {
            var (entries, held) = shown.TryGetValue(p.Id, out var blotter) ? (blotter.Entries, blotter.Held) : (p.RowCount, p.HeldCount);
            return new PreparedPublicOutputSummary(p.Id, p.Kind, p.ContentVersion.ToString(), p.BlotterDate, p.Table, p.Period,
                p.PeriodStart, p.PeriodEnd, entries, held, p.PreparedAtUtc, names.GetValueOrDefault(p.PreparedByUserId),
                p.PreparedByUserId == userId, PublicOutputRules.MayIssue(p, currentUser, modules, agencyId, settings, userId, held));
        }).ToList();
    }
}

// ---------------------------------------------------------------------------------------------
// Issue
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Issues a prepared output (D40): the output is built again now, and refused when it differs from what was prepared
/// (<c>public-output-changed</c>, 409), a held row is undecided (<c>public-output-held-rows</c>, 422), or a table's period is
/// being blottered again (<c>public-output-period-open</c>, 422; <see cref="PublicPeriods"/>). With the agency's
/// default separation, nobody who prepared it or decided a held row may issue it (<c>reports.separation</c>, 422). The PDF
/// is drawn here, before the save, and stored as issued with its SHA-256; the output log row (kind Release), the issued
/// output with its records or figures, and its file are saved together. Audited as an Export naming the prepared output
/// asked for, so a refused or not-found issue names it too (as 1.19's issue names its copy), then the issued output and the
/// records the blotter holds (none for statistics). A correction is a new issue, which replaces the last one of the same
/// date, or of the same table and period.
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.Export, Subject = AuditSubjects.PublicOutput, SubjectKey = nameof(Id))]
public sealed record IssuePublicOutputCommand(Guid Id, Guid? ExpectedVersion) : IRequest<IssuedPublicOutputDto>;

/// <summary>An issued output: its number, the SHA-256 of its stored file, and the records it holds (none for statistics).</summary>
public sealed record IssuedPublicOutputDto(
    Guid Id, string Kind, string OutputNumber, string Sha256, int Entries, Guid? ReplacesId, DateTime IssuedAtUtc,
    [property: JsonIgnore] IReadOnlyList<AuditSubject> Records) : IAuditSubjects
{
    /// <summary>The issued output itself, then the records it holds (none for statistics), so its row says which output left.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Records.Prepend(AuditSubject.ById(AuditSubjects.PublicOutput, Id));
}

public sealed class IssuePublicOutputValidator : AbstractValidator<IssuePublicOutputCommand>
{
    public IssuePublicOutputValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        // D40: the issuer issues what they read, never an output prepared again since.
        RuleFor(x => x.ExpectedVersion).NotNull().WithMessage("Send the prepared output's version as you read it.");
    }
}

public sealed class IssuePublicOutputHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules, IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory, IUserLookupService users, IMugshotStorageService storage, IPublicOutputRenderer renderer)
    : IRequestHandler<IssuePublicOutputCommand, IssuedPublicOutputDto>
{
    public async Task<IssuedPublicOutputDto> Handle(IssuePublicOutputCommand request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var prepared = await PublicOutputRules.Prepared(db).FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException("Prepared output not found.");
        var settings = await ReportSettings.ReadAsync(db, agencyId, cancellationToken);

        // D40: what is issued cannot be recalled, so by default someone other than its preparer issues it.
        var userId = tenant.GetUserId();
        if (settings.RequiresAnotherIssuer && prepared.WasPreparedOrDecidedBy(userId))
            throw new DomainException(PublicOutputCodes.Separation,
                "You prepared this output or decided one of its held rows. Another user must issue it (the agency's issue separation setting).");

        // The same reads its preparer needed (D27, D37); no preparer role. Checked before an earlier issue is confirmed, as
        // 1.19's copies check theirs, so nobody without them hands an output over.
        IReadOnlySet<string> reads = prepared.Kind == PublicOutputs.MediaBlotter
            ? PublicOutputRules.BlotterReads(currentUser, modules, agencyId)
            : PublicOutputRules.RequireTableReads(currentUser, modules, agencyId,
                PublicTables.Find(prepared.Table) ?? throw new DomainException(PublicOutputCodes.Changed, "This table is no longer published. Prepare another."));

        // Issued and saved, but the request's audit row was never written, so its output was not confirmed (as 1.19's #330):
        // issuing again confirms it with this request's row. Nothing is built or stored again.
        if (prepared.IsIssued && prepared.IssuedOutputId is { } issuedId)
        {
            var issued = await PublicOutputRules.Issued(db).FirstOrDefaultAsync(o => o.Id == issuedId, cancellationToken);
            if (issued is not null
                && await db.RecordOutputs.FirstOrDefaultAsync(o => o.Id == issued.OutputId, cancellationToken) is { Outcome: RecordOutputs.Prepared } unconfirmed)
            {
                AuditScope.Current?.ConfirmOutput(unconfirmed.Id);
                return await PublicOutputRules.IssuedAsync(db, issued, cancellationToken);
            }
            throw new DomainException("public-output.issued", "This output was already issued. Prepare it again to issue a correction.");
        }
        // Checked after the retry above: issuing changed the version the issuer read, and confirming it needs no new content.
        prepared.EnsureVersion(request.ExpectedVersion);

        await PublicOutputAccess.RequireReadyAsync(db, agencyId, settings, cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);

        // D40: built again now, with the preparer's decisions; refused when anything changed since it was prepared.
        BlotterContent? blotter = null;
        PublicTableContent? statistics = null;
        if (prepared.Kind == PublicOutputs.MediaBlotter)
        {
            var build = await MediaBlotter.BuildAsync(db, printer, settings, reads, prepared.BlotterDate!.Value, prepared.ConfirmedAges,
                prepared.LeftOutRows, cancellationToken);
            prepared.EnsureIssuable(PublicOutputContent.Fingerprint(build.Content), build.UndecidedHeld);
            blotter = build.Content;
        }
        else
        {
            var table = PublicTables.Find(prepared.Table)!;
            // The owner's ruling of 4 December, checked again: since it was prepared, a late report of the period may have been
            // begun, a deleted draft restored, or a draft of another period dated into this one.
            await PublicPeriods.RequireBlottersClosedAsync(db, settings, table, prepared.Period!, prepared.PeriodStart!.Value, prepared.PeriodEnd!.Value,
                cancellationToken);
            var before = await PublicOutputRules.EarlierIssuesAsync(db, table.Key, prepared.Period!, prepared.PeriodStart!.Value, cancellationToken);
            statistics = await PublicStatistics.BuildAsync(db, settings, printer, table, prepared.Period!, prepared.PeriodStart!.Value,
                prepared.PeriodEnd!.Value, prepared.PreparedAtUtc, before, cancellationToken);
            prepared.EnsureIssuable(PublicOutputContent.Fingerprint(statistics), 0);
        }

        // A correction replaces the last issue of the same date, or of the same table and period (D40).
        var replaces = await db.IssuedPublicOutputs.AsNoTracking()
            .Where(o => o.Kind == prepared.Kind && o.BlotterDate == prepared.BlotterDate && o.Table == prepared.Table && o.Period == prepared.Period
                        && o.PeriodStart == prepared.PeriodStart)
            .OrderByDescending(o => o.IssuedAtUtc)
            .Select(o => new { o.Id, o.IssuedAtUtc, o.OutputNumber })
            .FirstOrDefaultAsync(cancellationToken);

        // The number first, in its own save (nothing else has changed on the context yet).
        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        var header = await printer.PublicHeaderAsync(reservation, PublicOutputDocument.Marking(settings.BlotterMarking), "Issued for the public", cancellationToken);
        // One with a record on it that was sealed since is told of to nobody outside the agency: the new blotter does not name it, and the
        // register keeps what it replaces for the custodian of records.
        var replacesLine = replaces is null || await PublicOutputRules.HoldsSealedAsync(db, replaces.Id, cancellationToken)
            ? null
            : $"Replaces output {replaces.OutputNumber}, issued {printer.Time(replaces.IssuedAtUtc)}.";
        var document = blotter is not null
            ? PublicOutputDocument.Blotter(blotter, header, replacesLine)
            : PublicOutputDocument.Statistics(statistics!, header, replacesLine);

        // Drawn before the save: an output that cannot be drawn is never recorded as issued.
        var content = renderer.Render(document);
        var sha = IssuedPublicOutputFile.HashOf(content);
        var now = reservation.AtUtc;
        var records = blotter?.Rows.Where(r => r.Prints).Select(r => (r.RecordType, r.RecordId)).Distinct().ToList() ?? [];
        var cells = statistics?.AllCells.Select(c => (c.Row, c.Cell.Column, c.Cell.Value, c.Cell.Suppressed)).ToList() ?? [];
        var output = log.AddPublicRelease(reservation, prepared.Kind, PublicOutputRules.Describe(prepared, statistics), prepared.RowCount);
        var issuedOutput = IssuedPublicOutput.Issue(prepared, output.Id, reservation.DisplayNumber, sha, records, cells, replaces?.Id, userId, now);
        db.IssuedPublicOutputs.Add(issuedOutput);
        db.IssuedPublicOutputFiles.Add(IssuedPublicOutputFile.For(issuedOutput, content, now));
        prepared.MarkIssued(issuedOutput.Id);
        await db.SaveChangesAsync(cancellationToken);
        return await PublicOutputRules.IssuedAsync(db, issuedOutput, cancellationToken);
    }
}

/// <summary>
/// The issued outputs, newest first (at most 200), less a media blotter with a record on it that was sealed since (<see cref="PublicOutputRules.Issued(IApplicationDbContext)"/>).
/// Names no record: a reference read.
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.Reference)]
public sealed record GetIssuedPublicOutputsQuery : IRequest<IReadOnlyList<IssuedPublicOutputSummary>>;

/// <summary>An issued output in the list: what it is, its number, who prepared and who issued it, and what it replaced.</summary>
/// <param name="PreparedId">The prepared output it was issued from: an issue whose audit row was not written is confirmed by
/// issuing that prepared output again.</param>
public sealed record IssuedPublicOutputSummary(
    Guid Id, string Kind, DateOnly? Date, string? Table, string? Period, DateOnly? From, DateOnly? To, string OutputNumber, string Sha256,
    int Entries, DateTime IssuedAtUtc, string? IssuedBy, string? PreparedBy, Guid? ReplacesId, Guid PreparedId);

public sealed class GetIssuedPublicOutputsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<GetIssuedPublicOutputsQuery, IReadOnlyList<IssuedPublicOutputSummary>>
{
    public const int Max = 200;

    public async Task<IReadOnlyList<IssuedPublicOutputSummary>> Handle(GetIssuedPublicOutputsQuery request, CancellationToken cancellationToken)
    {
        PublicOutputRules.RequireAgency(tenant);
        var issued = await PublicOutputRules.Issued(db)
            .OrderByDescending(o => o.IssuedAtUtc)
            .Take(Max)
            .Select(o => new
            {
                o.Id, o.Kind, o.BlotterDate, o.Table, o.Period, o.PeriodStart, o.PeriodEnd, o.OutputNumber, o.Sha256, o.RowCount, o.IssuedAtUtc,
                o.IssuedByUserId, o.PreparedByUserId, o.ReplacesId, o.PreparedOutputId,
            })
            .ToListAsync(cancellationToken);
        var names = await users.GetDisplayNamesAsync(issued.SelectMany(o => new[] { o.IssuedByUserId, o.PreparedByUserId }).Distinct(), cancellationToken);
        // What a correction replaced is named only to who is shown it: one with a sealed record on it was corrected by the day's next blotter.
        var replaced = issued.Select(o => o.ReplacesId).OfType<Guid>().Distinct().ToList();
        var shown = replaced.Count == 0 ? [] : await PublicOutputRules.Issued(db).Where(o => replaced.Contains(o.Id)).Select(o => o.Id).ToHashSetAsync(cancellationToken);
        return issued.Select(o => new IssuedPublicOutputSummary(o.Id, o.Kind, o.BlotterDate, o.Table, o.Period, o.PeriodStart, o.PeriodEnd, o.OutputNumber,
                o.Sha256, o.RowCount, o.IssuedAtUtc, names.GetValueOrDefault(o.IssuedByUserId), names.GetValueOrDefault(o.PreparedByUserId),
                o.ReplacesId is { } earlier && shown.Contains(earlier) ? earlier : null, o.PreparedOutputId))
            .ToList();
    }
}

/// <summary>
/// The stored file of an issued output, exactly as it left the agency (D40, as 1.19 D21), whatever the records or settings
/// say since, to a reader of what it holds (the read permission of each type it reads, as 1.19's copies). Audited as an
/// Export naming the output and the records the blotter holds (none for statistics). Handed over only once its issue was
/// confirmed by the issuing request's audit row. One that does not exist, another agency's, or a blotter with a record on it that
/// was sealed since (to anybody but the custodian of records), is not found (thrown, so the audit row says NotFound and names the output asked for, as a refusal's does, never a successful export of nothing).
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.Export, Subject = AuditSubjects.PublicOutput, SubjectKey = nameof(Id))]
public sealed record GetIssuedPublicOutputFileQuery(Guid Id) : IRequest<IssuedPublicOutputFileDto>;

public sealed record IssuedPublicOutputFileDto(
    Guid Id, string FileName, [property: AuditRedact(AuditMask.Omit)] byte[] Content, string Sha256, IReadOnlyList<AuditSubject> Records) : IAuditSubjects
{
    /// <summary>The issued output itself, then the records it holds (none for statistics), as a 1.19 copy names its copy.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Records.Prepend(AuditSubject.ById(AuditSubjects.PublicOutput, Id));
}

public sealed class GetIssuedPublicOutputFileValidator : AbstractValidator<GetIssuedPublicOutputFileQuery>
{
    public GetIssuedPublicOutputFileValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class GetIssuedPublicOutputFileHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyModules modules)
    : IRequestHandler<GetIssuedPublicOutputFileQuery, IssuedPublicOutputFileDto>
{
    public async Task<IssuedPublicOutputFileDto> Handle(GetIssuedPublicOutputFileQuery request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var issued = await PublicOutputRules.Issued(db).FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException(PublicOutputRules.IssuedNotFound);
        // Handed out, and audited as an export of the records it holds, only to a reader of what it holds, as 1.19's copies
        // are: the read permission of each type it reads, its module on. Not the restricted permissions: it holds no juvenile
        // or sensitive record (D39(a)).
        var reads = issued.Kind == PublicOutputs.MediaBlotter ? MediaBlotter.Reads : PublicTables.Find(issued.Table)?.Reads ?? [];
        if (reads.FirstOrDefault(r => modules.Allows(agencyId, r) && !PublicOutputAccess.HoldsAgencyWide(currentUser, r)) is { } missing)
            throw new ReportNeedsPermissionException(missing, agencyWide: currentUser.HasPermission(missing));
        var outcome = await db.RecordOutputs.AsNoTracking().Where(o => o.Id == issued.OutputId).Select(o => o.Outcome).FirstOrDefaultAsync(cancellationToken);
        if (outcome != RecordOutputs.Completed)
            throw new DomainException("public-output.unconfirmed",
                "This output's issue was not confirmed in the audit trail. Issue it again to confirm it before handing it out.");
        var file = await db.IssuedPublicOutputFiles.AsNoTracking().FirstOrDefaultAsync(f => f.IssuedOutputId == issued.Id, cancellationToken)
            ?? throw new InvalidOperationException(PublicOutputRules.IssuedNotFound);
        var name = issued.Kind == PublicOutputs.MediaBlotter
            ? $"media-blotter-{issued.BlotterDate:yyyy-MM-dd}-{issued.OutputNumber}.pdf"
            : $"public-statistics-{issued.Table}-{issued.PeriodStart:yyyy-MM}-{issued.OutputNumber}.pdf";
        return new IssuedPublicOutputFileDto(issued.Id, name, file.Content, file.Sha256,
            issued.Records.Select(r => AuditSubject.ById(r.RecordType, r.RecordId)).ToList());
    }
}

// ---------------------------------------------------------------------------------------------
// The catalogue
// ---------------------------------------------------------------------------------------------

/// <summary>
/// The fixed catalogue of public tables the agency can issue (D41): those whose reads are all switched on, each with its
/// periods and the reads its preparer needs. Names no record: a reference read.
/// </summary>
[RequiresPermission(Permissions.ReportsPublic)]
[Audited(AuditKind.Reference)]
public sealed record GetPublicTablesQuery : IRequest<IReadOnlyList<PublicTableDefinition>>;

public sealed class GetPublicTablesHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyModules modules)
    : IRequestHandler<GetPublicTablesQuery, IReadOnlyList<PublicTableDefinition>>
{
    public async Task<IReadOnlyList<PublicTableDefinition>> Handle(GetPublicTablesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = PublicOutputRules.RequireAgency(tenant);
        var areas = await PublicAreas.ReadAsync(db, await ReportSettings.ReadAsync(db, agencyId, cancellationToken), cancellationToken);
        return PublicTables.All
            .Where(t => t.Reads.All(r => modules.Allows(agencyId, r)))
            .Select(t => t with { Counting = PublicTables.CountingBy(t, areas) })
            .ToList();
    }
}

// ---------------------------------------------------------------------------------------------
// Shared
// ---------------------------------------------------------------------------------------------

/// <summary>A prepared blotter as one reader is shown it, with how many of its rows print and how many are held.</summary>
internal sealed record ShownBlotter(BlotterContent Content, int Entries, int Held);

internal static class PublicOutputRules
{
    /// <summary>An issued output that does not exist, or another agency's: a NotFound audit row naming it, and a 404.</summary>
    public const string IssuedNotFound = "Issued output not found.";

    public static Guid RequireAgency(ITenantProvider tenant) =>
        tenant.GetAgencyId() is var agencyId && agencyId != Guid.Empty
            ? agencyId
            : throw new UnauthorizedAccessException("Outputs for the public need an agency.");

    /// <summary>The agency's today, in its zone.</summary>
    public static DateOnly Today(ReportSettings settings) => settings.Today(DateTime.UtcNow);

    /// <summary>A blotter's reads (D37): incidents must be on; arrests and locations are absent when their module is off.</summary>
    public static IReadOnlySet<string> BlotterReads(ICurrentUserContext user, IAgencyModules modules, Guid agencyId)
    {
        if (!modules.Allows(agencyId, Permissions.IncidentRead))
            throw ReportRefusal.Needs(modules, agencyId, Permissions.IncidentRead);
        return PublicOutputAccess.RequireReads(user, modules, agencyId, MediaBlotter.Reads);
    }

    /// <summary>A table's reads (D37, D11): a table that reads a switched-off module is not issued.</summary>
    public static IReadOnlySet<string> RequireTableReads(ICurrentUserContext user, IAgencyModules modules, Guid agencyId, PublicTableDefinition table)
    {
        foreach (var read in table.Reads)
        {
            if (!modules.Allows(agencyId, read))
                throw ReportRefusal.Needs(modules, agencyId, read);
        }
        return PublicOutputAccess.RequireReads(user, modules, agencyId, table.Reads);
    }

    /// <summary>
    /// Whether the reader may issue it: waiting, holding reports.public and what issuing needs (the restricted permissions and
    /// each read, its module on, as <see cref="IssuePublicOutputHandler"/> requires), and not barred by the agency's
    /// separation (D40). What a screen offers; the issue checks each again.
    /// </summary>
    /// <param name="held">The held rows that wait, of those the reader is shown (<see cref="ShownAsync"/>).</param>
    public static bool MayIssue(
        PreparedPublicOutput prepared, ICurrentUserContext user, IAgencyModules modules, Guid agencyId, ReportSettings settings, Guid userId, int held) =>
        !prepared.IsIssued && held == 0 && user.HasPermission(Permissions.ReportsPublic)
        && HoldsIssueReads(prepared, user, modules, agencyId)
        && (!settings.RequiresAnotherIssuer || !prepared.WasPreparedOrDecidedBy(userId));

    /// <summary>What <see cref="BlotterReads"/> or <see cref="RequireTableReads"/> requires, answered without refusing.</summary>
    private static bool HoldsIssueReads(PreparedPublicOutput prepared, ICurrentUserContext user, IAgencyModules modules, Guid agencyId)
    {
        if (!PublicOutputAccess.Restricted.All(r => PublicOutputAccess.HoldsAgencyWide(user, r)))
            return false;
        IReadOnlyList<string> reads;
        if (prepared.Kind == PublicOutputs.MediaBlotter)
        {
            if (!modules.Allows(agencyId, Permissions.IncidentRead))
                return false;
            reads = MediaBlotter.Reads;
        }
        else if (PublicTables.Find(prepared.Table) is { } table && table.Reads.All(r => modules.Allows(agencyId, r)))
            reads = table.Reads;
        else
            return false;
        return reads.All(r => !modules.Allows(agencyId, r) || PublicOutputAccess.HoldsAgencyWide(user, r));
    }

    /// <summary>
    /// What earlier issues of the same table and period withheld and printed (D43, across issues), with those of the other
    /// tables of the period that print the same total (the owner's ruling of 6 December, ruling 3).
    /// </summary>
    public static async Task<PublicEarlierIssues> EarlierIssuesAsync(
        IApplicationDbContext db, string table, string period, DateOnly start, CancellationToken cancellationToken)
    {
        var tables = PublicTables.SharedTotalGroup(table).ToList();
        var cells = await db.IssuedPublicOutputs.AsNoTracking()
            .Where(o => o.Kind == PublicOutputs.PublicStatistics && o.Table != null && tables.Contains(o.Table) && o.Period == period && o.PeriodStart == start)
            .SelectMany(o => o.Cells, (o, c) => new { o.Table, c.RowKey, c.ColumnKey, c.Value, c.Suppressed })
            .Distinct()
            .ToListAsync(cancellationToken);
        PublicEarlierIssues Of(string key)
        {
            var own = cells.Where(c => c.Table == key).ToList();
            return new PublicEarlierIssues(
                own.Where(c => c.Suppressed).Select(c => (c.RowKey, c.ColumnKey)).ToHashSet(),
                own.Where(c => !c.Suppressed).GroupBy(c => (c.RowKey, c.ColumnKey))
                    .ToDictionary(g => g.Key, g => (IReadOnlySet<int>)g.Select(c => c.Value).ToHashSet()));
        }
        return Of(table) with { SharedTotalTables = tables.Where(t => t != table).ToDictionary(t => t, Of) };
    }

    /// <summary>What the output log says it is (D40): the blotter's date, or the table and its period. Never an identifier.</summary>
    public static string Describe(PreparedPublicOutput prepared, PublicTableContent? statistics) =>
        prepared.Kind == PublicOutputs.MediaBlotter
            ? $"Media blotter for {prepared.BlotterDate!.Value.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}"
            : statistics?.Title ?? $"{prepared.Table}, {prepared.Period}";

    public static PreparedBlotterDto Blotter(PreparedPublicOutput prepared, ShownBlotter blotter, string? preparedBy, bool mayIssue, int? leftOut) =>
        new(prepared.Id, prepared.ContentVersion.ToString(), blotter.Content.Date, prepared.Fingerprint, prepared.Status, prepared.PreparedAtUtc, preparedBy,
            mayIssue, leftOut, blotter.Held, blotter.Entries, blotter.Content.Marking, blotter.Content.Notes, blotter.Content.Rows);

    /// <summary>
    /// The agency's issued outputs that the reader may know of (roadmap 1.20; 3.3 D25): not a media blotter with a record on it whose seal is
    /// closed to them. It is kept as it left the agency, with the sealed record on it, so to anybody but the custodian of records it is one that
    /// does not exist. Statistics hold no record.
    /// </summary>
    public static IQueryable<IssuedPublicOutput> Issued(IApplicationDbContext db)
    {
        var closed = db.RestrictedRecords.SealsClosedTo(db.Access);
        return db.IssuedPublicOutputs.AsNoTracking().Where(o => !o.Records.Any(r => closed.Contains(r.RecordId)));
    }

    /// <summary>
    /// The agency's prepared outputs that the reader may know of: not one that was issued as an output they may not know of (<see cref="Issued(IApplicationDbContext)"/>).
    /// </summary>
    public static IQueryable<PreparedPublicOutput> Prepared(IApplicationDbContext db)
    {
        var closed = db.RestrictedRecords.SealsClosedTo(db.Access);
        return db.PreparedPublicOutputs.Where(p => !db.IssuedPublicOutputs.Any(o => o.PreparedOutputId == p.Id && o.Records.Any(r => closed.Contains(r.RecordId))));
    }

    /// <summary>Whether a record on an issued output is sealed, whoever asks.</summary>
    public static Task<bool> HoldsSealedAsync(IApplicationDbContext db, Guid issuedId, CancellationToken cancellationToken)
    {
        var sealedRecords = SealedRecords.Ids(db);
        return db.IssuedPublicOutputs.AsNoTracking().AnyAsync(o => o.Id == issuedId && o.Records.Any(r => sealedRecords.Contains(r.RecordId)), cancellationToken);
    }

    /// <summary>
    /// The prepared blotters as the reader is shown them: a row whose record was sealed since, and is closed to them, is not on it nor in its
    /// numbers, nor is its number on an arrest's row. A row that asks for the age of somebody on such a record asks for nobody's: it is one
    /// that could not be read, held until it is left out. On a blotter that was issued the row went out, and stays as it did, less that question.
    /// One that waits is not issued as it was: prepared again it has the same rows, but for that of an arrest made on a sealed report, which it
    /// drops (D37).
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, ShownBlotter>> ShownAsync(
        IApplicationDbContext db, IReadOnlyCollection<PreparedPublicOutput> blotters, CancellationToken cancellationToken)
    {
        var contents = blotters.ToDictionary(p => p.Id, p => PublicOutputContent.Deserialize<BlotterContent>(p.ContentJson));
        var records = contents.Values.SelectMany(c => c.Rows).SelectMany(r => r.HeldPeople.SelectMany(p => IdsIn(p.Key)).Prepend(r.RecordId)).Distinct().ToList();
        var closed = records.Count == 0
            ? []
            : await db.RestrictedRecords.SealsClosedTo(db.Access).Where(id => records.Contains(id)).ToHashSetAsync(cancellationToken);
        return blotters.ToDictionary(p => p.Id, p =>
        {
            var content = contents[p.Id];
            var left = content.Rows.Where(r => closed.Contains(r.RecordId)).ToList();
            var numbers = left.Select(r => r.Reference).ToHashSet(StringComparer.Ordinal);
            BlotterRowContent Shown(BlotterRowContent row)
            {
                if (row.Printed.LinkedIncident is { } linked && numbers.Contains(linked))
                    row = row with { Printed = row.Printed with { LinkedIncident = null } };
                var told = row.HeldPeople.Where(person => !IdsIn(person.Key).Any(closed.Contains)).ToList();
                if (told.Count == row.HeldPeople.Count)
                    return row;
                return p.IsIssued ? row with { HeldPeople = told } : row with
                {
                    HeldPeople = [],
                    Unreadable = true,
                    Treatment = row.Treatment == BlotterTreatment.LeftOut ? BlotterTreatment.LeftOut : BlotterTreatment.Held,
                };
            }
            var rows = content.Rows.Except(left).Select(Shown).ToList();
            return new ShownBlotter(content with { Rows = rows }, rows.Count(r => r.Prints), rows.Count(r => r.Treatment == BlotterTreatment.Held));
        });
    }

    /// <summary>The ids in a held person's key: <c>arrest.{id}.name.{id}</c>, <c>citation.{id}.involvement.{id}</c>, <c>name.{id}.child</c>.</summary>
    private static IEnumerable<Guid> IdsIn(string key) =>
        key.Split('.').Select(part => Guid.TryParse(part, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty);

    public static PreparedStatisticsDto Statistics(PreparedPublicOutput prepared, PublicTableContent content, string? preparedBy, bool mayIssue) =>
        new(prepared.Id, prepared.ContentVersion.ToString(), prepared.Fingerprint, prepared.Status, prepared.PreparedAtUtc, preparedBy, mayIssue,
            PublicTableDto.Of(content), content.RecordsCounted);

    /// <summary>The answer to an issue. What it replaces is named only to who may know of it (<see cref="Issued(IApplicationDbContext)"/>).</summary>
    public static async Task<IssuedPublicOutputDto> IssuedAsync(IApplicationDbContext db, IssuedPublicOutput issued, CancellationToken cancellationToken) =>
        new(issued.Id, issued.Kind, issued.OutputNumber, issued.Sha256, issued.RowCount,
            issued.ReplacesId is { } earlier && await Issued(db).AnyAsync(o => o.Id == earlier, cancellationToken) ? earlier : null, issued.IssuedAtUtc,
            issued.Records.Select(r => AuditSubject.ById(r.RecordType, r.RecordId)).ToList());
}

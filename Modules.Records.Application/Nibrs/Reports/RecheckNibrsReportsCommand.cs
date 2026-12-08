using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Reports;

/// <summary>
/// Re-evaluates the stored status of the agency's reports the state accepted (roadmap 1.10N, D14): each one's projection is
/// rebuilt and applied (<see cref="NibrsReportState.ApplyCurrent"/>), as the tracker does on an event. Records staff run it
/// after a deploy that changes what is projected (1.10N PRs 3 and 5), since the work queue reads the stored status and
/// nothing else re-evaluates a report no event touched. Idempotent: a second run changes nothing. Each status change raises
/// the existing <see cref="Domain.DomainEvents.NibrsReportStatusChangedDomainEvent"/>.
/// </summary>
/// <remarks>
/// It re-checks the reports the work queue would list for the caller: of their agency, whose source they may read and
/// their <c>nibrs.report</c> scope covers. Each report is still built as the agency's, from every record it draws on
/// whatever the caller may see, exactly as the tracker builds it, so the stored status never depends on who ran the
/// re-check. It writes report rows only, never a record. So a run after a deploy reaches every report only for a user
/// whose <c>nibrs.report</c> scope and restricted-record access cover all of them (an administrator or a records supervisor
/// with the agency's restricted access); the tracker keeps the rest current as their records change.
/// </remarks>
[ScopeCheckedInHandler("Re-checks only the reports whose source record the user's nibrs.report scope covers, as the work queue lists them.")]
[RequiresPermission(Permissions.NibrsReport)]
[Audited(AuditKind.Change)]
public sealed record RecheckNibrsReportsCommand : IRequest<NibrsReportsRecheckedDto>;

/// <summary>What a re-check did.</summary>
/// <param name="Checked">The reports re-evaluated: the caller's agency's accepted reports, deleted ones left out, that the caller's work queue reaches.</param>
/// <param name="Changed">How many of them had a stored status or change summary that was out of date, now corrected.</param>
/// <param name="Failed">How many could not be rebuilt (logged with the report's id); their stored status is left as it was.</param>
public sealed record NibrsReportsRecheckedDto(int Checked, int Changed, int Failed = 0);

public sealed class RecheckNibrsReportsHandler(IApplicationDbContext db, ITenantProvider tenant, ILogger<RecheckNibrsReportsHandler> logger)
    : IRequestHandler<RecheckNibrsReportsCommand, NibrsReportsRecheckedDto>
{
    public async Task<NibrsReportsRecheckedDto> Handle(RecheckNibrsReportsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var access = db.Access;

        // The rows the work queue would list for this caller (GetNibrsWorkQueueQuery), whatever their status but Deleted.
        var scope = access.ScopeFor(Permissions.NibrsReport);
        var ids = await db.NibrsReportStates.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == access.AgencyId && s.Status != NibrsReportStatus.Deleted)
            .WhereInScope(access, scope, RestrictableRecordTypes.Incident, s => s.SourceKind == NibrsReportSourceKind.Incident, s => s.SourceId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Arrest, s => s.SourceKind == NibrsReportSourceKind.Arrest, s => s.SourceId)
            .WhereInScope(access, scope, RestrictableRecordTypes.Citation, s => s.SourceKind == NibrsReportSourceKind.Citation, s => s.SourceId)
            .OrderBy(s => s.Id)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        var (changed, failed) = await NibrsReportRecheck.ApplyAsync(db, jurisdictionId, access.AgencyId, ids, logger, cancellationToken);
        return new NibrsReportsRecheckedDto(ids.Count, changed, failed);
    }
}

/// <summary>
/// Re-evaluates stored report rows of one agency against their records as they stand (roadmap 1.10N, D14): for the
/// re-check command, and for the tracker when a setting the projection reads changes. In pages, each saved and its rows let
/// go before the next is read, so a long run keeps its progress and its memory bounded.
/// </summary>
internal static class NibrsReportRecheck
{
    /// <summary>Rows read, rebuilt and saved together.</summary>
    internal const int PageSize = 50;

    /// <summary>Every accepted report of the agency, deleted ones left out: the tracker's share of a setting change.</summary>
    public static async Task<(int Changed, int Failed)> AgencyAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger, CancellationToken cancellationToken)
    {
        var ids = await db.NibrsReportStates.AsNoTracking()
            .Where(s => s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId && s.Status != NibrsReportStatus.Deleted)
            .OrderBy(s => s.Id)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);
        return await ApplyAsync(db, jurisdictionId, agencyId, ids, logger, cancellationToken);
    }

    /// <summary>
    /// Rebuilds and applies the report of each row <paramref name="rowIds"/> names, read inside the agency; returns how many
    /// changed. Each report is the agency's, built from every record it draws on whatever the caller may see (system mode,
    /// as the tracker's delivery runs), so the stored status is the same whoever ran it. A report that cannot be rebuilt is
    /// logged and left as it was, so one bad record does not stop the agency's other reports from being re-checked.
    /// </summary>
    public static async Task<(int Changed, int Failed)> ApplyAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyList<Guid> rowIds, ILogger logger, CancellationToken cancellationToken)
    {
        if (rowIds.Count == 0)
            return (0, 0);

        using var system = SystemAccess.Begin();
        var settings = await AgencyNibrsSettings.GetAsync(db, agencyId, cancellationToken);
        var changed = 0;
        var failed = 0;
        foreach (var page in rowIds.Chunk(PageSize))
        {
            var rows = await db.NibrsReportStates
                .Where(s => page.Contains(s.Id) && s.JurisdictionId == jurisdictionId && s.AgencyId == agencyId
                            && s.Status != NibrsReportStatus.Deleted)
                .OrderBy(s => s.Id)
                .ToListAsync(cancellationToken);

            var now = DateTime.UtcNow;
            var pageChanged = 0;
            foreach (var row in rows)
            {
                NibrsReportAssessment current;
                try
                {
                    current = await NibrsReportSources.CurrentAsync(db, row, _ => Task.FromResult(settings), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Ids only: the log names the report row, never its data.
                    logger.LogError(ex, "NIBRS re-check could not rebuild report {ReportStateId} ({SourceKind} {SourceId}); its stored status is left as it was.",
                        row.Id, row.SourceKind, row.SourceId);
                    failed++;
                    continue;
                }

                if (row.ApplyCurrent(current, now))
                    pageChanged++;
            }

            if (pageChanged > 0)
                await db.SaveChangesAsync(cancellationToken);
            changed += pageChanged;

            // Only this page's rows: the reports are read with no tracking, and a context shared with the caller (the
            // outbox processor's, where the host scopes it) keeps whatever the caller tracks.
            foreach (var row in rows)
                db.Detach(row);
        }

        return (changed, failed);
    }
}

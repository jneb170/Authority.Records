using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// A filing goes with the arrest it names (roadmap 1.20 PR 7b-1b; 3.3 B15 g): once a court seals the arrest, the filing against the person for it is
/// closed with it, to everybody but a custodian of records, and it is out of the case's numbers for everybody. A filing has no mark of its own, so both
/// are asked of its arrest's, and the two questions are never mixed (3.3 D25): what one reader is shown, and what is counted or decided once for all.
/// A filing of a case whose report is sealed is closed with the case, which is asked before any filing of it is read.
/// </summary>
internal static class CaseFilingSeals
{
    /// <summary>
    /// The filings whose arrest no seal closes to the reader, and those that name none. In system mode every one: whatever runs there (a court order
    /// carried out, a rebuild) answers for nobody in particular.
    /// </summary>
    public static IQueryable<CaseFiling> WhereArrestOpenTo(this IQueryable<CaseFiling> filings, RecordAccess access)
    {
        if (SystemAccess.IsActive || access.SeesEverySeal)
            return filings;
        var closed = access.RestrictedRecords!.SealsClosedTo(access);
        return filings.Where(f => f.ArrestId == null || !closed.Contains(f.ArrestId.Value));
    }

    /// <summary>
    /// The filings whose arrest is not sealed, for a count or a decision that is one for everybody, the custodian too: how many filings a case has, whether
    /// one still waits for the prosecutor, what its clock says.
    /// </summary>
    public static IQueryable<CaseFiling> WhereArrestNotSealed(this IQueryable<CaseFiling> filings, IApplicationDbContext db)
    {
        var sealedRecords = SealedRecords.Ids(db);
        return filings.Where(f => f.ArrestId == null || !sealedRecords.Contains(f.ArrestId.Value));
    }

    /// <summary>
    /// When each filing of <paramref name="caseIds"/> that is closed to the reader with its arrest was sent and answered, with its case. What the product wrote on
    /// the case in that moment tells of the filing: why the case's status changed, and what the task a returned filing gave asks for.
    /// </summary>
    public static async Task<IReadOnlySet<(Guid CaseId, DateTime OnUtc)>> MomentsOfClosedAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> caseIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (SystemAccess.IsActive || access.SeesEverySeal)
            return new HashSet<(Guid, DateTime)>();
        var closed = access.RestrictedRecords!.SealsClosedTo(access);
        return await MomentsAsync(db.CaseFilings.AsNoTracking()
            .Where(f => caseIds.Contains(f.CaseId) && f.ArrestId != null && closed.Contains(f.ArrestId.Value)), cancellationToken);
    }

    /// <summary>
    /// The same moments of the case's filings that name one of <paramref name="arrestIds"/>, for a paper that says nothing of those arrests whoever makes it
    /// (<see cref="Printing.Reports.ReportPrinter.LeavesOut"/>).
    /// </summary>
    public static async Task<IReadOnlySet<(Guid CaseId, DateTime OnUtc)>> MomentsOfAsync(
        IApplicationDbContext db, Guid caseId, IReadOnlyCollection<Guid> arrestIds, CancellationToken cancellationToken) =>
        arrestIds.Count == 0 ? new HashSet<(Guid, DateTime)>() : await MomentsAsync(db.CaseFilings.AsNoTracking()
            .Where(f => f.CaseId == caseId && f.ArrestId != null && arrestIds.Contains(f.ArrestId.Value)), cancellationToken);

    private static async Task<IReadOnlySet<(Guid CaseId, DateTime OnUtc)>> MomentsAsync(IQueryable<CaseFiling> filings, CancellationToken cancellationToken)
    {
        var moments = await filings.Select(f => new { f.CaseId, f.FiledAtUtc, f.DecidedAtUtc }).ToListAsync(cancellationToken);
        return moments.SelectMany(m => new[] { (m.CaseId, On: m.FiledAtUtc), (m.CaseId, On: m.DecidedAtUtc) })
            .Where(m => m.On is not null).Select(m => (m.CaseId, m.On!.Value)).ToHashSet();
    }
}

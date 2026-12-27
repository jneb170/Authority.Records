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
}

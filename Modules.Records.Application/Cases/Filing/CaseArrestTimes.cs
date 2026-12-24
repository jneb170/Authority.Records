using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// The times of arrests on the case list, the "To file" queue and the case page, as one reader may see them (roadmap 1.3, D17;
/// 1.20): when the earliest arrest with no filing was made, and since when a defendant with a draft filing has been in custody.
/// The case's row holds them for whoever may open every arrest on the report. For a reader who may not open one of them,
/// restricted or outside their arrest scope, they are worked out again from the others (<see cref="CaseFilingClock"/>), so
/// neither a time, nor the case's place in the queue, nor a count says that there is another.
/// </summary>
internal sealed class CaseArrestTimes
{
    /// <summary>What a case's row says, for a case on whose report there is an arrest the reader may not open.</summary>
    private sealed record Stored(
        Guid Id, Guid IncidentId, Guid AgencyId, int FilingDraftCount, bool FilingNeedsRefiling, DateTime? UnfiledArrestAtUtc, DateTime? FilingInCustodySinceUtc);

    private static readonly CaseArrestTimes AsStored = new(null, []);

    /// <summary>What the reader may see of the cases that have such an arrest; null for a reader of no arrest at all.</summary>
    private readonly IReadOnlyDictionary<Guid, CaseFilingState>? _seen;

    private readonly IReadOnlyList<Stored> _behind;

    private CaseArrestTimes(IReadOnlyDictionary<Guid, CaseFilingState>? seen, IReadOnlyList<Stored> behind, bool isWithheld = false)
    {
        _seen = seen;
        _behind = behind;
        IsWithheld = isWithheld;
    }

    /// <summary>True when the reader reads no arrests: the times are withheld, which is not the same as saying that there are none.</summary>
    public bool IsWithheld { get; }

    /// <summary>True when the rows hold what the reader may see, so the database can filter, order and count by them.</summary>
    public bool AreAsStored => !IsWithheld && _seen is null;

    /// <summary>The times on <paramref name="cases"/>, which the caller limited to those the reader may see.</summary>
    public static async Task<CaseArrestTimes> AsSeenAsync(
        IApplicationDbContext db, IQueryable<CaseReadModel> cases, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (!access.CanReadArrests)
            return new CaseArrestTimes(null, [], isWithheld: true);

        // One too many is harmless (a deleted arrest, another agency's): the state worked out below is then the row's own.
        // Asked arrest by arrest: a list of every arrest the reader may open would be gone through for each case.
        var open = db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access);
        var behind = await cases
            .Where(c => (c.UnfiledArrestAtUtc != null || c.FilingInCustodySinceUtc != null)
                        && db.IncidentArrestLinks.Any(l => l.IncidentId == c.IncidentId && !open.Any(a => a.Id == l.ArrestId)))
            .Select(c => new Stored(c.Id, c.IncidentId, c.AgencyId, c.FilingDraftCount, c.FilingNeedsRefiling, c.UnfiledArrestAtUtc, c.FilingInCustodySinceUtc))
            .ToListAsync(cancellationToken);
        if (behind.Count == 0)
            return AsStored;

        var seen = await CaseFilingClock.ReadAsync(
            db, behind.Select(c => new CaseFilingClock.CaseKey(c.Id, c.IncidentId, c.AgencyId)).ToList(), anyJurisdiction: false, cancellationToken);
        return new CaseArrestTimes(seen, behind);
    }

    /// <summary><see cref="CaseReadModel.UnfiledArrestAtUtc"/> as the reader may see it.</summary>
    public DateTime? UnfiledArrest(CaseReadModel row) =>
        IsWithheld ? null : Seen(row.Id) is { } seen ? seen.UnfiledArrestAtUtc : row.UnfiledArrestAtUtc;

    /// <summary><see cref="CaseReadModel.FilingInCustodySinceUtc"/> as the reader may see it.</summary>
    public DateTime? InCustodySince(CaseReadModel row) =>
        IsWithheld ? null : Seen(row.Id) is { } seen ? seen.InCustodySinceUtc : row.FilingInCustodySinceUtc;

    /// <summary>Whether a case the queue's filter let through has something to file that the reader may know of.</summary>
    public bool IsToFile(CaseReadModel row) => row.FilingDraftCount > 0 || row.FilingNeedsRefiling || UnfiledArrest(row) is not null;

    /// <summary>How many of the cases have nothing to file but an arrest the reader may not open: the queue's count is too high by them.</summary>
    public int OnlyHiddenToFile =>
        _behind.Count(c => c.FilingDraftCount == 0 && !c.FilingNeedsRefiling && Seen(c.Id) is { UnfiledArrestAtUtc: null });

    /// <summary>How many of the cases have a defendant in custody since before <paramref name="cutoffUtc"/> by an arrest the reader may not open alone.</summary>
    public int OnlyHiddenInCustodyBefore(DateTime cutoffUtc) =>
        _behind.Count(c => c.FilingInCustodySinceUtc < cutoffUtc && Seen(c.Id) is { } seen && !(seen.InCustodySinceUtc < cutoffUtc));

    private CaseFilingState? Seen(Guid caseId) => _seen?.GetValueOrDefault(caseId);
}

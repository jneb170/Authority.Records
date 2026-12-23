using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Duplicates;

/// <summary>
/// The possible duplicates as a reviewer may be told of them (roadmap 1.20; 3.3 D18). The queue is the jurisdiction's, and its scan matches
/// every detail of every name; one learned from a report closed to the reviewer must neither put a pair before them nor be named as a
/// reason. So a pair with a name that has such a detail (<see cref="ClosedNameDetails"/>) is scored again on what the reviewer sees, and is
/// theirs to review only where the scan would have put it on the queue for that alone. So is a pair already dealt with, a merged one
/// included: it is scored by what the two records, the retired one's own too, still say.
/// </summary>
internal static class DuplicatePairsAsSeen
{
    /// <summary>
    /// How each of <paramref name="pairs"/>, whose names have a detail closed to the reader, scores for them, by the pair's key; null for a
    /// pair that is not theirs to know of: it would not be on the queue, or cannot be scored any more (a name of it was deleted).
    /// </summary>
    public static async Task<Dictionary<TKey, NameMatchResult?>> ScoreAsync<TKey>(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<(TKey Key, Guid FirstNameId, Guid SecondNameId)> pairs,
        CancellationToken cancellationToken) where TKey : notnull
    {
        var scores = (await new NameMatchFinder(db).ScorePairsAsync(
                jurisdictionId, pairs.Select(p => (p.FirstNameId, p.SecondNameId)).Distinct().ToList(), cancellationToken, withRetired: true))
            .ToDictionary(s => (s.ProbeId, s.OtherId), s => s.Result);
        return pairs.ToDictionary(p => p.Key, p =>
            scores.TryGetValue((p.FirstNameId, p.SecondNameId), out var result) && ScanNameDuplicatesHandler.Qualifies(result) ? result : null);
    }
}

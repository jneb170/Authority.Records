using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Matching;

namespace Modules.Records.Application.Names.Duplicates;

/// <summary>
/// What the duplicate queue and the merges still say of a detail that a court order removed from a name (roadmap 1.20; 3.3 D18): while the
/// detail was there, <see cref="Profile.ClosedNameDetails"/> told whose it was, and with it gone nothing says that a pair was matched on it.
/// So the pairs of the names it was on are matched again on what is left, and their merges no longer say why.
/// </summary>
internal static class MatchesOfRemovedDetails
{
    /// <summary>
    /// Part of the removal, in its transaction and in system mode, once the match keys of the names that stay are written again: every detail
    /// that is left counts, as it does for the scan, and what each reviewer may be told of it is still worked out when they ask. The caller saves.
    /// </summary>
    public static async Task ForgetAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (nameIds.Count == 0)
            return;
        var pairs = await db.NameDuplicateCandidates
            .Where(c => c.JurisdictionId == jurisdictionId && (nameIds.Contains(c.FirstNameId) || nameIds.Contains(c.SecondNameId)))
            .ToListAsync(cancellationToken);
        var scores = await DuplicatePairsAsSeen.ScoreAsync(
            db, jurisdictionId, pairs.Select(p => (p.Id, p.FirstNameId, p.SecondNameId)).ToList(), cancellationToken);
        foreach (var pair in pairs)
            if (scores[pair.Id] is { } score)
                pair.MatchedAgain(score);
            else
                // A pair that nothing makes one any more says by being there that something did, whatever was decided of it. A merged one can go
                // for less: what its retired name was matched on is on the other since. The merge says that the two were, and one undone is found again.
                db.NameDuplicateCandidates.Remove(pair);

        foreach (var merge in await db.NameMerges
                     .Where(m => m.JurisdictionId == jurisdictionId && (nameIds.Contains(m.SurvivorNameId) || nameIds.Contains(m.RetiredNameId)))
                     .ToListAsync(cancellationToken))
            merge.ForgetEvidence();
    }
}

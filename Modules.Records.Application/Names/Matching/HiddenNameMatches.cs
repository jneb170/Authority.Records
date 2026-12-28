using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Commands.CreateName;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// The warrant and protection-order checks on a name look past D15 (roadmap 1.3; the owner's decision 6c of 6 December
/// 2026, on #516). An officer who may not see a name that is only a juvenile subject does not find it, and creates a new
/// name for the same person (the smaller harm D15 accepts); the checks run by name record, so they would find nothing on
/// the new one until someone who may see both merges them. So a check on a name also asks which names hidden from the
/// caller the duplicate check on create would have held this one on (<see cref="NameCreateDuplicateCheck"/>: the same FBI
/// number, SID, driver licence or SSN, or a strong match such as the same name and date of birth), and counts the warrants
/// or orders on those as one restricted item that names neither the hidden name nor the warrant or order: the hidden record
/// stays not found (D17).
/// </summary>
/// <remarks>
/// Read to decide: the hidden names, and the warrants or orders on them, never leave the caller's handler; only that one
/// exists does, and the access row names each warrant or order behind the item by its id. A name hidden from the caller is
/// never a probe (its own check answers not found), and a caller from whom no name is hidden is answered from what they see.
/// </remarks>
internal static class HiddenNameMatches
{
    /// <summary>
    /// For each of <paramref name="probes"/> the caller may see, the names among <paramref name="candidates"/> hidden from them
    /// by D15 that match it as the duplicate check on create would stop on. Probes with none are left out. A candidate held for a
    /// court order (roadmap 1.20, D29) is not told of: the order removed that name, so nothing says that it is back.
    /// </summary>
    public static async Task<Dictionary<Guid, HashSet<Guid>>> FindAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        IReadOnlyCollection<Guid> probes,
        IReadOnlyCollection<Guid> candidates,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, HashSet<Guid>>();
        var access = db.Access;
        if (probes.Count == 0 || candidates.Count == 0 || access.SeesEveryName)
            return found;

        var hidden = await AgencyScopeExtensions.HiddenNamesAsync(db.JuvenileOnlyNameRecords, access, candidates, cancellationToken);
        hidden.ExceptWith(await AgencyScopeExtensions.HeldNamesAsync(access, candidates, cancellationToken));
        if (hidden.Count == 0)
            return found;
        var hiddenProbes = await AgencyScopeExtensions.HiddenNamesAsync(db.JuvenileOnlyNameRecords, access, probes, cancellationToken);
        var seenProbes = probes.Where(p => !hiddenProbes.Contains(p) && !hidden.Contains(p)).Distinct().ToList();
        if (seenProbes.Count == 0)
            return found;

        // The whole index: the candidates are hidden from the caller by definition.
        var scores = await new NameMatchFinder(db, wholeIndex: true).ScoreAsync(jurisdictionId, seenProbes, [.. hidden], cancellationToken);
        foreach (var (probe, other, result) in scores)
        {
            if (NameCreateDuplicateCheck.ActionFor(result, identifierMatchBlocks: true, strongMatchRequiresReason: false)
                == NameCreateMatchAction.None)
                continue;
            if (!found.TryGetValue(probe, out var names))
                found[probe] = names = [];
            names.Add(other);
        }
        return found;
    }
}

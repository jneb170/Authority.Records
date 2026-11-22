using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Nicknames;

/// <summary>
/// Builds the part of a jurisdiction's nickname table that one search needs, so a search reads
/// a few rows rather than thousands.
/// </summary>
internal static class NicknameLookup
{
    /// <summary>
    /// A <see cref="NicknameTable"/> that answers <see cref="NicknameTable.AreEquivalent"/> and
    /// <see cref="NicknameTable.EquivalentsOf"/> correctly for <paramref name="firstNames"/>
    /// against any other name. It holds the active pairs that touch those names, and every pair
    /// of the given names they are nicknames of (William's other nicknames, for a search on Bill).
    /// </summary>
    public static async Task<NicknameTable> LoadForAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        IEnumerable<string?> firstNames,
        CancellationToken cancellationToken)
    {
        var names = firstNames
            .Select(MatchNormalizer.Name)
            .Where(n => n.Length > 0)
            .Distinct()
            .ToList();
        if (names.Count == 0)
            return NicknameTable.Empty;

        var active = db.NameNicknames
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.IsActive);

        var touching = await active
            .Where(n => names.Contains(n.GivenNameKey) || names.Contains(n.NicknameKey))
            .Select(n => new { n.GivenNameKey, n.NicknameKey })
            .ToListAsync(cancellationToken);

        var roots = touching
            .Where(p => names.Contains(p.NicknameKey))
            .Select(p => p.GivenNameKey)
            .Concat(names)
            .Distinct()
            .ToList();

        var ofRoots = await active
            .Where(n => roots.Contains(n.GivenNameKey))
            .Select(n => new { n.GivenNameKey, n.NicknameKey })
            .ToListAsync(cancellationToken);

        return new NicknameTable(touching.Concat(ofRoots).Select(p => (p.GivenNameKey, p.NicknameKey)));
    }
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// The Names search by an organization's identifier (roadmap 1.13, D8): the organizations of the jurisdiction holding a
/// current identifier row whose letters and digits, upper-cased (<see cref="MatchNormalizer.Identifier"/>), are those of the
/// number searched, of any type and issuer, so "12-3456789" finds "123456789". A person's identifiers are never searched
/// here. The number is matched exactly, never as a part, and reaches the trail only as its token.
/// </summary>
internal static class OrganizationIdentifierSearch
{
    /// <summary>The longest number searched: the identifier column's length.</summary>
    public const int MaxLength = 50;

    /// <summary>
    /// The fewest letters and digits searched. The number is matched whole, and a shorter one would only make the database
    /// narrowing below load most of the jurisdiction's identifier rows for nothing.
    /// </summary>
    public const int MinimumLength = 4;

    /// <summary>The refusal of a number written as a Social Security Number (A5).</summary>
    public const string SocialSecurityNumberMessage =
        "A number written as a Social Security Number is not searched as an organization's identifier.";

    /// <summary>The organizations holding <paramref name="value"/>; empty when it has no letter or digit.</summary>
    public static async Task<IReadOnlyCollection<Guid>> NameIdsAsync(
        IApplicationDbContext db, Guid jurisdictionId, string value, CancellationToken cancellationToken)
    {
        var key = MatchNormalizer.Identifier(value);
        if (key.Length == 0)
            return [];

        // A stored number holds the searched letters and digits in order, whatever separators it was written with, so the
        // database narrows the rows by that (both sides upper-cased: PostgreSQL compares case-sensitively) and the exact
        // comparison follows here, as the stored number is normalized in code. The key holds only letters and digits, so
        // nothing in the pattern needs escaping.
        var pattern = "%" + string.Join('%', key.ToCharArray()) + "%";
        var candidates = await db.Names.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business && n.MergedIntoNameId == null)
            .SelectMany(n => n.Identifiers)
            .Where(i => i.RemovedAtUtc == null && EF.Functions.Like(i.Value.ToUpper(), pattern))
            .WhereSourceAllows(db.Access, i => i.SourceOwnerId) // not one learned from a report closed to the reader (3.3 D18)
            .Select(i => new { i.NameId, i.Value })
            .ToListAsync(cancellationToken);

        return candidates
            .Where(c => MatchNormalizer.Identifier(c.Value) == key)
            .Select(c => c.NameId)
            .ToHashSet();
    }

    /// <summary>True for a number written as a Social Security Number is written, which the search refuses (A5).</summary>
    public static bool LooksLikeSocialSecurityNumber(string? value) => NameProfileRules.LooksLikeSocialSecurityNumber(value);
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Profile;

/// <summary>
/// The details on names of the shared index that the reader may not see because of where they were learned (roadmap 1.20; 3.3 D18): an
/// alias, another date of birth, a number or an address whose source is a report closed to them. The name's page leaves such a
/// row out whole (<see cref="AgencyScopeExtensions.WhereSourceAllows{T}"/>), and the name search and the matcher leave its key out by
/// these ids, so that nobody finds a person by what a sealed report says of them, or learns that it says so.
/// </summary>
internal static class ClosedNameDetails
{
    /// <summary>
    /// The ids of the detail rows a match key is made from (aliases, dates of birth, identifiers, addresses) that are closed to
    /// the reader; <paramref name="nameIds"/> narrows them to those names. Empty for a reader from whom no record is closed.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> IdsAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid>? nameIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        if (SystemAccess.IsActive || access.SeesEveryRestriction || nameIds is { Count: 0 })
            return [];
        // Read to decide, deleted and hidden names included: only ids leave here, to be left out.
        var names = db.Names.ReadToDecide(access).Where(n => n.JurisdictionId == jurisdictionId);
        if (nameIds is not null)
            names = names.Where(n => nameIds.Contains(n.Id));
        return await Closed(names.SelectMany(n => n.Aliases))
            .Concat(Closed(names.SelectMany(n => n.AdditionalDatesOfBirth)))
            .Concat(Closed(names.SelectMany(n => n.Identifiers)))
            .Concat(Closed(names.SelectMany(n => n.Addresses)))
            .ToListAsync(cancellationToken);

        IQueryable<Guid> Closed<T>(IQueryable<T> rows) where T : NameProfileItem =>
            rows.Where(i => i.RemovedAtUtc == null).WhereSourceCloses(access, i => i.SourceOwnerId).Select(i => i.Id);
    }
}

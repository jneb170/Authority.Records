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
        return nameIds is { Count: 0 } || Rows(db, jurisdictionId, nameIds, takenOffToo: false) is not { } rows
            ? []
            : await rows.Select(r => r.Id).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// The names that have such a detail, of the jurisdiction or among <paramref name="nameIds"/>: what the duplicate queue, which is kept
    /// for the whole jurisdiction and matched on every detail, says of one of them is worked out again for the reader. A detail since taken
    /// off its name counts too: the queue keeps the pair it made, open until the next scan and closed after it, and a merge keeps its reason.
    /// One that a merge or its undoing has moved counts on the name it is on now alone (a known limit: 3.3, "After PR 7a, the scheduled scan").
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> NamesAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid>? nameIds, CancellationToken cancellationToken) =>
        nameIds is { Count: 0 } || Rows(db, jurisdictionId, nameIds, takenOffToo: true) is not { } rows
            ? []
            : await rows.Select(r => r.NameId).Distinct().ToListAsync(cancellationToken);

    /// <summary>
    /// Null for a reader from whom nothing is closed, and in system mode, where nobody reads: the duplicate scan matches the whole index,
    /// and the queue it keeps is worked out again for each reviewer (<see cref="Duplicates.DuplicatePairsAsSeen"/>).
    /// </summary>
    private static IQueryable<ClosedRow>? Rows(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid>? nameIds, bool takenOffToo)
    {
        // Before the reader is asked for: a background service has none, and the host's user context throws there.
        if (SystemAccess.IsActive)
            return null;
        var access = db.Access;
        if (access.SeesEverySeal)
            return null;
        // Read to decide, deleted and hidden names included: only ids leave here, to be left out.
        var names = db.Names.ReadToDecide(access).Where(n => n.JurisdictionId == jurisdictionId);
        if (nameIds is not null)
            names = names.Where(n => nameIds.Contains(n.Id));
        return Closed(names.SelectMany(n => n.Aliases))
            .Concat(Closed(names.SelectMany(n => n.AdditionalDatesOfBirth)))
            .Concat(Closed(names.SelectMany(n => n.Identifiers)))
            .Concat(Closed(names.SelectMany(n => n.Addresses)));

        IQueryable<ClosedRow> Closed<T>(IQueryable<T> rows) where T : NameProfileItem =>
            rows.Where(i => takenOffToo || i.RemovedAtUtc == null).WhereSourceCloses(access, i => i.SourceOwnerId)
                .Select(i => new ClosedRow { Id = i.Id, NameId = i.NameId });
    }

    private sealed class ClosedRow
    {
        public Guid Id { get; init; }
        public Guid NameId { get; init; }
    }
}

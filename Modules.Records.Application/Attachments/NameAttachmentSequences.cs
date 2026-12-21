using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The numbers a name merge gave files on its survivor (roadmap 1.8, D35), kept in the merge's
/// <see cref="NameMergeEntryKinds.Attachment"/> entries as <c>{old}&gt;{new}</c>. An unmerge moves those files back, but their
/// numbers on the survivor stay spent: a reference ("NAME-A2") is never reused on a record (D4), since an audit row, an output
/// and a file's <c>PreviousReference</c> may name it.
/// </summary>
internal static class NameAttachmentSequences
{
    private const char Separator = '>';

    /// <summary>An entry's detail: the file's sequence on the retired name, then the one the merge gave it on the survivor.</summary>
    public static string Detail(int oldSequence, int newSequence) =>
        string.Create(CultureInfo.InvariantCulture, $"{oldSequence}{Separator}{newSequence}");

    /// <summary>The sequence on the retired name an entry names, or 0 when it names none.</summary>
    public static int OldSequence(string? detail) => Part(detail, 0);

    /// <summary>
    /// For each agency (all of them when <paramref name="everyAgency"/>, else the caller's, as the agency filter reads), the
    /// highest number any merge gave one of its files on <paramref name="nameId"/>, whether or not the file is still there.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, int>> SpentOnSurvivorAsync(
        IApplicationDbContext db, Guid nameId, bool everyAgency, CancellationToken cancellationToken)
    {
        var entries = await db.NameMerges.AsNoTracking()
            .Where(m => m.SurvivorNameId == nameId)
            .SelectMany(m => m.Entries)
            .Where(e => e.Kind == NameMergeEntryKinds.Attachment && e.ItemId != null)
            .Select(e => new { ItemId = e.ItemId!.Value, e.Detail })
            .ToListAsync(cancellationToken);
        if (entries.Count == 0)
            return new Dictionary<Guid, int>();

        var ids = entries.Select(e => e.ItemId).Distinct().ToList();
        var files = everyAgency
            ? db.Attachments.IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            : db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);
        var agencyOf = await files.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.AgencyId })
            .ToDictionaryAsync(a => a.Id, a => a.AgencyId, cancellationToken);

        var spent = new Dictionary<Guid, int>();
        foreach (var entry in entries)
            if (agencyOf.TryGetValue(entry.ItemId, out var agency))
                spent[agency] = Math.Max(spent.GetValueOrDefault(agency), Part(entry.Detail, 1));
        return spent;
    }

    private static int Part(string? detail, int index)
    {
        var parts = detail?.Split(Separator);
        return parts is not null && parts.Length == 2
               && int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : 0;
    }
}

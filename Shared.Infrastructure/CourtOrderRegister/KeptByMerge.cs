using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What a merge of two name records did to the names and the birth dates of the one that stayed.</summary>
/// <param name="Added">The rows it made there, to keep a name or a birth date that is no longer the first.</param>
/// <param name="Gave">What that record went by from then on, by the key of the field, as the merge wrote it down.</param>
internal sealed record KeptByMerge(
    Guid Id, Guid SurvivorId, Guid RetiredId, DateTime MergedAtUtc, DateTime? UndoneAtUtc,
    IReadOnlyList<(string Table, Guid ItemId)> Added, IReadOnlyDictionary<string, string> Gave)
{
    private const string Aliases = "NameAliases", BirthDates = "NameAdditionalDatesOfBirth";

    private static readonly string[] Parts = [NameMergeFields.LastOrBusinessName, NameMergeFields.FirstName, NameMergeFields.MiddleName, NameMergeFields.DateOfBirth];
    private static readonly string[] Kinds = [NameMergeEntryKinds.AddedAlias, NameMergeEntryKinds.AddedDateOfBirth, NameMergeEntryKinds.Field];

    public static async Task<IReadOnlyList<KeptByMerge>> ReadAsync(AppDbContext db, Expression<Func<NameMerge, bool>> which, CancellationToken cancellationToken) =>
        [.. (await db.NameMerges.IgnoreQueryFilters().AsNoTracking().Where(which).OrderBy(m => m.MergedAtUtc)
                .Select(m => new
                {
                    m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc,
                    Entries = m.Entries.Where(e => Kinds.Contains(e.Kind)).Select(e => new { e.Kind, e.ItemId, e.FieldKey, e.MergedValue }).ToList(),
                }).ToListAsync(cancellationToken))
            .Select(m => new KeptByMerge(m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc,
                [.. m.Entries.Where(e => e.ItemId is not null).Select(e => (e.Kind == NameMergeEntryKinds.AddedAlias ? Aliases : BirthDates, e.ItemId!.Value))],
                m.Entries.Where(e => Parts.Contains(e.FieldKey) && !string.IsNullOrWhiteSpace(e.MergedValue)).DistinctBy(e => e.FieldKey).ToDictionary(e => e.FieldKey!, e => e.MergedValue!)))];

    /// <summary>
    /// Those of the rows it made that say any of <paramref name="names"/>, which <paramref name="holder"/> went by. The merge does not say which of its two records a row was
    /// made of: one that says what the other record is called now is that one's own.
    /// </summary>
    public async Task<IReadOnlyList<(string Table, Guid ItemId)>> SayingAsync(
        AppDbContext db, IReadOnlyDictionary<string, string> names, Guid holder, CancellationToken cancellationToken)
    {
        if (Added.Count == 0)
            return [];
        var (rows, other) = (Added.Select(a => a.ItemId).ToList(), SurvivorId == holder ? RetiredId : SurvivorId);
        var said = (await db.Names.IgnoreQueryFilters().AsNoTracking().SelectMany(n => n.Aliases).Where(a => rows.Contains(a.Id)).ToListAsync(cancellationToken))
            .Select(a => (Row: (Aliases, a.Id), Says: Of(a.LastOrBusinessName, a.FirstName, a.MiddleName)))
            .Concat((await db.Names.IgnoreQueryFilters().AsNoTracking().SelectMany(n => n.AdditionalDatesOfBirth).Where(d => rows.Contains(d.Id)).ToListAsync(cancellationToken))
                .Select(d => (Row: (BirthDates, d.Id), Says: new Dictionary<string, string?> { [NameMergeFields.DateOfBirth] = Written(d.DateOfBirth) })))
            .Where(x => x.Says.Any(part => names.TryGetValue(part.Key, out var name) && Same(name, part.Value))).ToList();
        if (said.Count == 0)
            return [];
        var its = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => n.Id == other)
            .Select(n => new { n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth }).SingleOrDefaultAsync(cancellationToken);
        var own = Of(its?.LastOrBusinessName, its?.FirstName, its?.MiddleName);
        own[NameMergeFields.DateOfBirth] = Written(its?.DateOfBirth);
        return [.. said.Where(x => !x.Says.All(part => Same(part.Value, own[part.Key]))).Select(x => x.Row)];

        static Dictionary<string, string?> Of(string? last, string? first, string? middle) =>
            new() { [NameMergeFields.LastOrBusinessName] = last, [NameMergeFields.FirstName] = first, [NameMergeFields.MiddleName] = middle };
        static bool Same(string? one, string? another) => string.Equals(one?.Trim() ?? string.Empty, another?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        static string? Written(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

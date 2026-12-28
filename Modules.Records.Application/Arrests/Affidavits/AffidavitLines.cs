using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>
/// How a list of an arrest's documents names its affidavits (post-MVP item 12, PR 2): by number and state, never by their text, which
/// stands on the affidavit alone.
/// </summary>
internal static class AffidavitLines
{
    /// <summary>"Sworn" for an oath; a declaration under penalty of perjury is signed unsworn, so it is "declared".</summary>
    public static string SwornWord(string? form) => form == AffidavitForms.Declaration ? "declared" : "sworn";

    private const string NotSworn = "Not sworn", Sworn = "Sworn", Declared = "Declared";

    /// <summary>Everything that <see cref="StatesAsync"/> says of one.</summary>
    internal static readonly IReadOnlyList<string> States = [NotSworn, Sworn, Declared];

    /// <summary>What stands before the statement of each of <paramref name="narrativeIds"/> that is an affidavit's, where narratives are sent to a prosecutor: their title does not say whether it was sworn.</summary>
    internal static async Task<IReadOnlyDictionary<Guid, string>> StatesAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> narrativeIds, CancellationToken cancellationToken) =>
        (await db.ArrestAffidavits.AsNoTracking().Where(a => narrativeIds.Contains(a.NarrativeId))
            .Select(a => new { a.NarrativeId, a.SignedHow, a.SwornForm }).ToListAsync(cancellationToken))
        .ToDictionary(a => a.NarrativeId, a => a.SignedHow is null ? NotSworn : a.SwornForm == AffidavitForms.Declaration ? Declared : Sworn);

    /// <summary>One line for each affidavit whose statement is not deleted, e.g. "Probable cause affidavit 1: sworn 12/27/2026 14:05.".</summary>
    /// <param name="title">What the state's law calls the document.</param>
    /// <param name="time">The report's own way to write an instant.</param>
    public static async Task<IReadOnlyList<string>> OfArrestAsync(
        IApplicationDbContext db, Guid arrestId, string title, Func<DateTime, string> time, CancellationToken cancellationToken)
    {
        var rows = await (
                from affidavit in db.ArrestAffidavits.AsNoTracking()
                where affidavit.ArrestId == arrestId
                join narrative in db.Narratives.AsNoTracking() on affidavit.NarrativeId equals narrative.Id
                orderby affidavit.Number
                select new { affidavit.Id, affidavit.Number, affidavit.SwornAtUtc, affidavit.SignedHow, affidavit.SwornForm, affidavit.ReplacesAffidavitId })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(a =>
        {
            var replacedBy = rows.LastOrDefault(r => r.ReplacesAffidavitId == a.Id && r.SignedHow != null);
            var state = a.SignedHow is null || a.SwornAtUtc is not { } at ? "not sworn"
                : replacedBy is null ? $"{SwornWord(a.SwornForm)} {time(at)}"
                : $"{SwornWord(a.SwornForm)} {time(at)}, replaced by affidavit {replacedBy.Number}";
            return $"{title} {a.Number}: {state}.";
        })];
    }
}

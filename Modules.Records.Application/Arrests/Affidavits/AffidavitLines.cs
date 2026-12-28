using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>
/// How a list of an arrest's documents names its affidavits (post-MVP item 12, PR 2): by number and state, never by their text, which
/// stands on the affidavit alone.
/// </summary>
internal static class AffidavitLines
{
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
                select new { affidavit.Id, affidavit.Number, affidavit.SwornAtUtc, affidavit.SignedHow, affidavit.ReplacesAffidavitId })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(a =>
        {
            var replacedBy = rows.LastOrDefault(r => r.ReplacesAffidavitId == a.Id && r.SignedHow != null);
            var state = a.SignedHow is null || a.SwornAtUtc is not { } at ? "not sworn"
                : replacedBy is null ? $"sworn {time(at)}"
                : $"sworn {time(at)}, replaced by affidavit {replacedBy.Number}";
            return $"{title} {a.Number}: {state}.";
        })];
    }
}

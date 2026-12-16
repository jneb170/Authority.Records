using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Property (roadmap 1.14, D6, A2, A4): the record number; the term as a serial or owner-applied number's run, in their
/// normal form, on an item that can be told apart (as the serial search); or every word in the item's make or model,
/// lower-cased: contained, or for one or two characters the start of a word (A5). Not the description, which is free
/// text (D9), nor a gun's make code, which the Property list's make filter does not search either. The candidates are a
/// union of one id set a reading, each served by its own index (A2), and the read model's <c>WhereVisibleTo</c> and the
/// jurisdiction apply to the union (whose Agency filter keeps an item that cannot be told apart to the agency that
/// entered it). Ranked: the record number, the serial or owner-applied number typed whole, then the newest.
/// </summary>
internal sealed class PropertySearchSource : ISearchSource
{
    public string Kind => SearchKinds.Property;

    public bool IsReadable(RecordAccess access) => access.CanReadProperty;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var (db, term, jurisdictionId) = (context.Db, context.Term, context.JurisdictionId);
        var number = term.RecordNumber ?? ReportNumberMatch.NoRecordNumber;
        var sets = new List<IQueryable<Guid>>();
        if (term.RecordNumber is not null)
            sets.Add(db.PropertyItemReadModels.Where(p => p.JurisdictionId == jurisdictionId && p.RecordNumber == number).Select(p => p.Id));

        var exact = new List<Expression<Func<PropertyItemReadModel, bool>>> { p => p.RecordNumber == number };
        if (!term.IsRecordNumberOnly)
        {
            if (term.SerialFragment is { } fragment)
            {
                var run = SearchText.Contains(fragment);
                var identifiable = db.PropertyItemReadModels.Where(p => p.JurisdictionId == jurisdictionId && p.IsIdentifiable);
                sets.Add(identifiable
                    .Where(p => p.SerialNumber != null && EF.Functions.Like(p.SerialNumber, run, SearchText.Escape))
                    .Select(p => p.Id));
                sets.Add(identifiable
                    .Where(p => p.OwnerAppliedNumber != null && EF.Functions.Like(p.OwnerAppliedNumber, run, SearchText.Escape))
                    .Select(p => p.Id));
                exact.Add(p => p.SerialNumber == fragment || p.OwnerAppliedNumber == fragment);
            }

            var byWords = db.PropertyItemReadModels.Where(p => p.JurisdictionId == jurisdictionId);
            foreach (var word in term.Words)
                byWords = byWords.Where(WordTest(word));
            sets.Add(byWords.Select(p => p.Id));
        }

        var candidates = SearchPredicates.Union(sets);
        if (candidates is null)
            return [];
        return await db.PropertyItemReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(p => p.JurisdictionId == jurisdictionId && candidates.Contains(p.Id))
            .OrderBy(SearchPredicates.FirstWhen(SearchPredicates.Any(exact)))
            .ThenByDescending(p => p.RecordNumber)
            .Select(p => p.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = await context.Db.PropertyItemReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id, p.RecordNumber, p.PropertyDescriptionCode, p.Make, p.Model, p.SerialNumber, p.SerialNumberAsMarked,
                p.OwnerAppliedNumber,
            })
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var term = context.Term;

        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r =>
        {
            var details = new List<string>();
            var makeModel = string.Join(' ', new[] { r.Make, r.Model }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
            if (makeModel.Length > 0)
                details.Add(makeModel);
            var serial = string.IsNullOrWhiteSpace(r.SerialNumberAsMarked) ? r.SerialNumber : r.SerialNumberAsMarked.Trim();
            if (!string.IsNullOrWhiteSpace(serial))
                details.Add($"Serial {serial}");
            var matchedOn = r.RecordNumber == term.RecordNumber ? "Record number"
                : term.SerialFragment is { } fragment && r.SerialNumber?.Contains(fragment, StringComparison.Ordinal) == true ? "Serial number"
                : term.SerialFragment is { } run && r.OwnerAppliedNumber?.Contains(run, StringComparison.Ordinal) == true ? "Owner-applied number"
                : "Make or model";
            return new SearchResultItemDto(Kind, r.Id, r.RecordNumber, PropertyItemRules.DescriptionLabel(r.PropertyDescriptionCode),
                details, null, null, matchedOn);
        }).ToList();
    }

    /// <summary>The word in the make or the model, lower-cased: contained from three characters, else the start of a word (A5).</summary>
    private static Expression<Func<PropertyItemReadModel, bool>> WordTest(string word)
    {
        if (word.Length >= 3)
        {
            var contains = SearchText.ContainsLowered(word);
            return p => (p.Make != null && EF.Functions.Like(p.Make.ToLower(), contains, SearchText.Escape))
                        || (p.Model != null && EF.Functions.Like(p.Model.ToLower(), contains, SearchText.Escape));
        }

        var start = SearchText.StartsWithLowered(word);
        var afterSpace = SearchPredicates.AfterSpaceLowered(word);
        return p => (p.Make != null && (EF.Functions.Like(p.Make.ToLower(), start, SearchText.Escape)
                                        || EF.Functions.Like(p.Make.ToLower(), afterSpace, SearchText.Escape)))
                    || (p.Model != null && (EF.Functions.Like(p.Model.ToLower(), start, SearchText.Escape)
                                            || EF.Functions.Like(p.Model.ToLower(), afterSpace, SearchText.Escape)));
    }
}

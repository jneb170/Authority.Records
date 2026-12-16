using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Vehicles (roadmap 1.14, D6, A2, A4): the record number; the term as a plate pattern against every plate not removed,
/// current or past (as the plate search); as a whole VIN or, six to eight characters, a VIN's end (as the VIN search);
/// as an owner-applied number's run, in its normal form; or every word in a field of the vehicle: a model year as the
/// year, any other word as a make (resolved to make codes first, <see cref="VehicleMakeWords"/>) or in the model,
/// lower-cased: contained, or for one or two characters the start of a word (A5). The plates are a table apart from the
/// read model, so the candidates are a union of one id set a reading, each served by its own index, and the read
/// model's <c>WhereVisibleTo</c> and the jurisdiction apply to the union (whose Agency filter keeps a vehicle with no
/// VIN, plate or owner-applied number to the agency that entered it). Ranked: the record number, the VIN, the
/// owner-applied number or the current plate typed whole, then the newest.
/// </summary>
internal sealed class VehicleSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Vehicle;

    public bool IsReadable(RecordAccess access) => access.CanReadVehicles;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var (db, term, jurisdictionId) = (context.Db, context.Term, context.JurisdictionId);
        var number = term.RecordNumber ?? ReportNumberMatch.NoRecordNumber;
        var sets = new List<IQueryable<Guid>>();
        if (term.RecordNumber is not null)
            sets.Add(db.VehicleReadModels.Where(v => v.JurisdictionId == jurisdictionId && v.RecordNumber == number).Select(v => v.Id));

        var exact = new List<Expression<Func<VehicleReadModel, bool>>> { v => v.RecordNumber == number };
        if (!term.IsRecordNumberOnly)
        {
            if (term.PlatePattern is { } plate)
            {
                sets.Add(db.VehiclePlates
                    .Where(p => p.JurisdictionId == jurisdictionId && p.RemovedAtUtc == null && EF.Functions.Like(p.Number, plate))
                    .Select(p => p.VehicleId));
                if (!plate.Contains('_') && !plate.Contains('%'))
                    exact.Add(v => v.CurrentPlateNumber == plate);
            }

            if (term.Vin is { } vin)
            {
                var known = db.VehicleReadModels.Where(v => v.JurisdictionId == jurisdictionId && v.VinState == VehicleVinStates.Known);
                if (term.VinIsSuffix)
                {
                    var end = "%" + SearchText.EscapeLike(vin);
                    sets.Add(known.Where(v => v.Vin != null && EF.Functions.Like(v.Vin, end, SearchText.Escape)).Select(v => v.Id));
                }
                else
                    sets.Add(known.Where(v => v.Vin == vin).Select(v => v.Id));
                exact.Add(v => v.Vin == vin);
            }

            if (term.SerialFragment is { } fragment)
            {
                var run = SearchText.Contains(fragment);
                sets.Add(db.VehicleReadModels
                    .Where(v => v.JurisdictionId == jurisdictionId && v.OwnerAppliedNumber != null
                                && EF.Functions.Like(v.OwnerAppliedNumber, run, SearchText.Escape))
                    .Select(v => v.Id));
                exact.Add(v => v.OwnerAppliedNumber == fragment);
            }

            var byWords = db.VehicleReadModels.Where(v => v.JurisdictionId == jurisdictionId);
            foreach (var test in await WordTestsAsync(context, cancellationToken))
                byWords = byWords.Where(test);
            sets.Add(byWords.Select(v => v.Id));
        }

        var candidates = SearchPredicates.Union(sets);
        if (candidates is null)
            return [];
        return await db.VehicleReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(v => v.JurisdictionId == jurisdictionId && candidates.Contains(v.Id))
            .OrderBy(SearchPredicates.FirstWhen(SearchPredicates.Any(exact)))
            .ThenByDescending(v => v.RecordNumber)
            .Select(v => v.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = await context.Db.VehicleReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(v => ids.Contains(v.Id))
            .Select(v => new Row(v.Id, v.RecordNumber, v.VinState, v.Vin, v.ModelYear, v.MakeCode, v.Model, v.OwnerAppliedNumber,
                v.CurrentPlateNumber, v.CurrentPlateStateCode))
            .ToDictionaryAsync(v => v.Id, cancellationToken);
        var labels = await VehicleRules.LabelsAsync(context.Db, context.Access.AgencyId,
            rows.Values.Select(r => (PicklistTypes.VehicleMake, r.MakeCode)), cancellationToken);

        return ids.Where(rows.ContainsKey).Select(id => rows[id]).Select(r =>
        {
            var make = labels(PicklistTypes.VehicleMake, r.MakeCode) ?? r.MakeCode;
            var title = string.Join(' ', new[] { r.ModelYear?.ToString(CultureInfo.InvariantCulture), make, r.Model?.Trim() }
                .Where(p => !string.IsNullOrWhiteSpace(p)));
            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(r.Plate))
                details.Add($"Plate {r.Plate} ({(string.IsNullOrWhiteSpace(r.PlateState) ? "state unknown" : r.PlateState)})");
            if (r.VinState == VehicleVinStates.Known && !string.IsNullOrWhiteSpace(r.Vin))
                details.Add($"VIN {r.Vin}");
            return new SearchResultItemDto(Kind, r.Id, r.RecordNumber, title.Length > 0 ? title : $"#{r.RecordNumber}", details,
                null, null, MatchedOn(context.Term, r, make));
        }).ToList();
    }

    private sealed record Row(
        Guid Id, long RecordNumber, string VinState, string? Vin, int? ModelYear, string? MakeCode, string? Model,
        string? OwnerAppliedNumber, string? Plate, string? PlateState);

    /// <summary>
    /// What the term matched, best first, worked out from the row as the query decided it: a plate the row does not show
    /// (a past plate, or a second current one) is "Other plate".
    /// </summary>
    private static string MatchedOn(SearchTerm term, Row r, string? make)
    {
        if (r.RecordNumber == term.RecordNumber)
            return "Record number";
        if (term.Vin is { } vin && r.VinState == VehicleVinStates.Known && r.Vin is not null
            && (r.Vin == vin || (term.VinIsSuffix && r.Vin.EndsWith(vin, StringComparison.Ordinal))))
            return "VIN";
        if (term.SerialFragment is { } fragment && r.OwnerAppliedNumber?.Contains(fragment, StringComparison.Ordinal) == true)
            return "Owner-applied number";
        if (term.PlatePattern is { } plate && SearchPredicates.FitsLike(r.Plate, plate))
            return "Plate";
        if (term.PlatePattern is not null && !term.Words.All(w => WordFits(term, w, r, make)))
            return "Other plate";
        return "Year, make or model";
    }

    /// <summary>The word against the row as the query matches it, the make by its code or the start of its label.</summary>
    private static bool WordFits(SearchTerm term, string word, Row r, string? make)
    {
        if (IsModelYear(term, word))
            return r.ModelYear == term.ModelYear;
        var lower = SearchText.Lower(word);
        var model = r.Model is null ? null : SearchText.Lower(r.Model);
        return string.Equals(r.MakeCode, word, StringComparison.OrdinalIgnoreCase)
               || make?.StartsWith(word, StringComparison.OrdinalIgnoreCase) == true
               || (model is not null && (word.Length >= 3
                   ? model.Contains(lower, StringComparison.Ordinal)
                   : model.StartsWith(lower, StringComparison.Ordinal) || model.Contains(" " + lower, StringComparison.Ordinal)));
    }

    /// <summary>A word the model-year reading claimed: matched as the year, not as text (A4).</summary>
    private static bool IsModelYear(SearchTerm term, string word) =>
        term.ModelYear is { } year && word == year.ToString(CultureInfo.InvariantCulture);

    /// <summary>One test a word of the term, each true when the word matches the vehicle somewhere (A4).</summary>
    private static async Task<List<Expression<Func<VehicleReadModel, bool>>>> WordTestsAsync(
        SearchContext context, CancellationToken cancellationToken)
    {
        var term = context.Term;
        var jurisdictionId = context.JurisdictionId;
        var makes = await VehicleMakeWords.CodesAsync(context, term.Words.Where(w => !IsModelYear(term, w)).ToList(), cancellationToken);
        var tests = new List<Expression<Func<VehicleReadModel, bool>>>();
        foreach (var word in term.Words)
        {
            if (IsModelYear(term, word))
            {
                var year = term.ModelYear;
                tests.Add(v => v.ModelYear == year);
                continue;
            }

            var branches = new List<Expression<Func<VehicleReadModel, bool>>>();
            if (makes.TryGetValue(word, out var codes) && codes.Count > 0)
                // The jurisdiction again, so that the (jurisdiction, make, year) index serves the branch inside the OR.
                branches.Add(v => v.JurisdictionId == jurisdictionId && v.MakeCode != null && codes.Contains(v.MakeCode!));
            if (word.Length >= 3)
            {
                var contains = SearchText.ContainsLowered(word);
                branches.Add(v => v.Model != null && EF.Functions.Like(v.Model.ToLower(), contains, SearchText.Escape));
            }
            else
            {
                var start = SearchText.StartsWithLowered(word);
                var afterSpace = SearchPredicates.AfterSpaceLowered(word);
                branches.Add(v => v.Model != null && (EF.Functions.Like(v.Model.ToLower(), start, SearchText.Escape)
                                                      || EF.Functions.Like(v.Model.ToLower(), afterSpace, SearchText.Escape)));
            }

            tests.Add(SearchPredicates.Any(branches));
        }

        return tests;
    }
}

/// <summary>
/// The make codes a word of the term names (roadmap 1.14, D6): a code equal to the word, or a make whose name begins with
/// it, in the agency's make picklist (active or not: a vehicle keeps the code it was given) and in the NCIC table its
/// labels fall back to (<c>VehicleRules.LabelsAsync</c>).
/// Read before the query, so a vehicle's make is matched by its code, which an index serves: "Ford" is FORD, not every
/// model holding the letters.
/// </summary>
internal static class VehicleMakeWords
{
    public static async Task<Dictionary<string, List<string>>> CodesAsync(
        SearchContext context, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var distinct = words.Distinct(StringComparer.Ordinal).ToList();
        var agencyId = context.Access.AgencyId;
        var jurisdictionId = context.JurisdictionId;
        List<(string Value, string Label)> items = [];
        if (distinct.Count > 0 && agencyId != Guid.Empty)
        {
            var tests = distinct.Select(word =>
            {
                var upper = word.ToUpperInvariant();
                var start = SearchText.StartsWithLowered(word);
                return (Expression<Func<PicklistItem, bool>>)(p => p.Value.ToUpper() == upper
                                                                   || EF.Functions.Like(p.Label.ToLower(), start, SearchText.Escape));
            }).ToList();
            items = (await context.Db.PicklistItems.AsNoTracking()
                    .Where(p => p.JurisdictionId == jurisdictionId && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.VehicleMake)
                    .Where(SearchPredicates.Any(tests))
                    .Select(p => new { p.Value, p.Label })
                    .ToListAsync(cancellationToken))
                .Select(p => (p.Value, p.Label))
                .ToList();
        }

        return distinct.ToDictionary(w => w, w => Resolve(w, items), StringComparer.Ordinal);
    }

    /// <summary>The codes <paramref name="word"/> names among the agency's items and the NCIC table, in capitals.</summary>
    public static List<string> Resolve(string word, IEnumerable<(string Value, string Label)> agencyItems)
    {
        var table = NcicCodeTables.For(PicklistTypes.VehicleMake)?.Codes ?? [];
        return agencyItems.Concat(table)
            .Where(c => string.Equals(c.Value.Trim(), word, StringComparison.OrdinalIgnoreCase)
                        || c.Label.TrimStart().StartsWith(word, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Value.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}

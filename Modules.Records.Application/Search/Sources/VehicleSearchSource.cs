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
        if (term.PlatePattern is not null && !Enumerable.Range(0, term.Words.Count).All(i => WordFits(term, i, r, make)))
            return "Other plate";
        return "Year, make or model";
    }

    /// <summary>
    /// The word at <paramref name="index"/> against the row as the query matches it: the make by its code, or by the
    /// start of the label shown or of the NCIC name, alone or with the words beside it.
    /// </summary>
    private static bool WordFits(SearchTerm term, int index, Row r, string? make)
    {
        var word = term.Words[index];
        if (IsModelYear(term, word))
            return r.ModelYear == term.ModelYear;
        var lower = SearchText.Lower(word);
        var model = r.Model is null ? null : SearchText.Lower(r.Model);
        var ncic = VehicleMakeWords.NcicLabel(r.MakeCode);
        return string.Equals(r.MakeCode, word, StringComparison.OrdinalIgnoreCase)
               || VehicleMakeWords.Runs(MakeWords(term)).Any(run => run.Start <= index && index <= run.End
                   && (VehicleMakeWords.Begins(make, run.Text) || VehicleMakeWords.Begins(ncic, run.Text)))
               || (model is not null && (word.Length >= 3
                   ? model.Contains(lower, StringComparison.Ordinal)
                   : model.StartsWith(lower, StringComparison.Ordinal) || model.Contains(" " + lower, StringComparison.Ordinal)));
    }

    /// <summary>A word the model-year reading claimed: matched as the year, not as text (A4).</summary>
    private static bool IsModelYear(SearchTerm term, string word) =>
        term.ModelYear is { } year && word == year.ToString(CultureInfo.InvariantCulture);

    /// <summary>The term's words that may name a make, in place: null for a model year, which ends a run of words.</summary>
    private static List<string?> MakeWords(SearchTerm term) =>
        term.Words.Select(w => IsModelYear(term, w) ? null : w).ToList();

    /// <summary>One test a word of the term, each true when the word matches the vehicle somewhere (A4).</summary>
    private static async Task<List<Expression<Func<VehicleReadModel, bool>>>> WordTestsAsync(
        SearchContext context, CancellationToken cancellationToken)
    {
        var term = context.Term;
        var jurisdictionId = context.JurisdictionId;
        var makes = await VehicleMakeWords.CodesAsync(context, MakeWords(term), cancellationToken);
        var tests = new List<Expression<Func<VehicleReadModel, bool>>>();
        for (var i = 0; i < term.Words.Count; i++)
        {
            var word = term.Words[i];
            if (IsModelYear(term, word))
            {
                var year = term.ModelYear;
                tests.Add(v => v.ModelYear == year);
                continue;
            }

            var branches = new List<Expression<Func<VehicleReadModel, bool>>>();
            var codes = makes[i];
            if (codes.Count > 0)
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
/// The make codes the words of the term name (roadmap 1.14, D6): the word itself as a code (whether or not a table here
/// holds it: another agency's own code on a vehicle all agencies share), or a make whose name begins with a word or with
/// a run of words beside each other, hyphens read as spaces ("Land Rover", "Mercedes-Benz" for MERCEDES
/// BENZ), in the agency's make picklist (active or not: a vehicle keeps the code it was given) and in the NCIC table its
/// labels fall back to (<c>VehicleRules.LabelsAsync</c>). Each word of a run is matched by the run's makes, so a make of
/// more than one word typed whole does not leave a word to match nothing (A4).
/// Read before the query, so a vehicle's make is matched by its code, which an index serves: "Ford" is FORD, not every
/// model holding the letters.
/// </summary>
internal static class VehicleMakeWords
{
    private static readonly Lazy<(List<(string Value, string Label)> Codes, Dictionary<string, string> Labels)> Ncic = new(() =>
    {
        var codes = (NcicCodeTables.For(PicklistTypes.VehicleMake)?.Codes ?? [])
            .Select(c => (Value: c.Value.Trim().ToUpperInvariant(), Label: Normal(c.Label)))
            .ToList();
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (value, label) in codes)
            labels.TryAdd(value, label);
        return (codes, labels);
    });

    /// <summary>
    /// The codes each word names, by its place in <paramref name="words"/> (empty for a null word, a model year, which
    /// also ends a run).
    /// </summary>
    public static async Task<List<string>[]> CodesAsync(
        SearchContext context, IReadOnlyList<string?> words, CancellationToken cancellationToken)
    {
        var agencyId = context.Access.AgencyId;
        var jurisdictionId = context.JurisdictionId;
        var present = words.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        List<(string Value, string Label)> items = [];
        if (present.Count > 0 && agencyId != Guid.Empty)
        {
            // A run begins with a word, so the labels that begin with a word's first part hold every run's makes.
            var tests = present.Select(word =>
            {
                var upper = word.ToUpperInvariant();
                var start = SearchText.StartsWithLowered(Normal(word).Split(' ')[0]);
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

        var normal = Normalize(items);
        var codes = words.Select(_ => new HashSet<string>(StringComparer.Ordinal)).ToArray();
        foreach (var run in Runs(words))
        {
            // A word is also taken as a code whatever the tables hold: another agency's own code on a shared vehicle.
            if (run.Start == run.End)
                codes[run.Start].Add(run.Text.Trim().ToUpperInvariant());
            var named = ResolveNormal(run.Text, normal);
            for (var i = run.Start; i <= run.End; i++)
                codes[i].UnionWith(named);
        }

        return codes.Select(c => c.Order(StringComparer.Ordinal).ToList()).ToArray();
    }

    /// <summary>
    /// The codes <paramref name="text"/> names among the agency's items and the NCIC table, in capitals: a code equal to
    /// it, or a make whose name begins with it, hyphens read as spaces.
    /// </summary>
    public static List<string> Resolve(string text, IEnumerable<(string Value, string Label)> agencyItems) =>
        ResolveNormal(text, Normalize(agencyItems));

    private static List<(string Value, string Label)> Normalize(IEnumerable<(string Value, string Label)> items) =>
        items.Select(c => (Value: c.Value.Trim().ToUpperInvariant(), Label: Normal(c.Label))).ToList();

    private static List<string> ResolveNormal(string text, List<(string Value, string Label)> agencyItems)
    {
        var typed = Normal(text);
        if (typed.Length == 0)
            return [];
        var code = text.Trim().ToUpperInvariant();
        return agencyItems.Concat(Ncic.Value.Codes)
            .Where(c => c.Value == code || c.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Every run of words beside each other (one word or more, none of them null), with its text joined by spaces.
    /// </summary>
    public static IEnumerable<(int Start, int End, string Text)> Runs(IReadOnlyList<string?> words)
    {
        for (var start = 0; start < words.Count; start++)
        {
            var text = "";
            for (var end = start; end < words.Count && words[end] is { } word; end++)
            {
                text = end == start ? word : text + " " + word;
                yield return (start, end, text);
            }
        }
    }

    /// <summary>Whether a make's name begins with <paramref name="text"/>, case and hyphens aside.</summary>
    public static bool Begins(string? label, string text)
    {
        var typed = Normal(text);
        return label is not null && typed.Length > 0 && Normal(label).StartsWith(typed, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The NCIC name of a make code, or null.</summary>
    public static string? NcicLabel(string? code) =>
        code is not null && Ncic.Value.Labels.TryGetValue(code.Trim().ToUpperInvariant(), out var label) ? label : null;

    /// <summary>The text with each hyphen read as a space and every run of spaces as one.</summary>
    private static string Normal(string text) =>
        string.Join(' ', text.Replace('-', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

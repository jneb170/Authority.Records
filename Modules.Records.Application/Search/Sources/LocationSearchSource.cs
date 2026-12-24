using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Locations;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// Locations (roadmap 1.14, D7, A4, A5): every word must match, each in any field of the address. A word beginning with
/// a digit is a street number's start, ignoring case ("100B" finds "100b"), and five digits a ZIP code's start; it also
/// matches the start of a word of the street name or place name, for a numbered route ("FM 544", "Highway 75"). A
/// direction or street type ("E", "East", "St", "Street"), which a location stores as a picklist id, is resolved to the
/// jurisdiction's items first and matches the location's id columns or, as a whole word, the street name, city or place
/// name as typed ("East" does not find a street name stored as "E 14th St" without the ids). Any other word matches the street name, city or place name,
/// lower-cased: contained, or for one or two characters the start of a word (A5). A term of digits alone is also the
/// record number. A word is looked for in an intersection's second street and in the place's other names too, by their match
/// keys (roadmap 1.12 PR 4); a protected person's own place is not found by a name of theirs (<see cref="PlaceNameScreen"/>).
/// Through the read model's <c>WhereVisibleTo</c> and the jurisdiction. Ranked: the record number, the
/// street name typed, a street name beginning with it, then by street.
/// </summary>
internal sealed class LocationSearchSource : ISearchSource
{
    public string Kind => SearchKinds.Location;

    public bool IsReadable(RecordAccess access) => access.CanReadLocations;

    public async Task<IReadOnlyList<Guid>> MatchAsync(SearchContext context, int take, CancellationToken cancellationToken)
    {
        var term = context.Term;
        var (jurisdictionId, number) = (context.JurisdictionId, term.RecordNumber ?? ReportNumberMatch.NoRecordNumber);
        var query = context.Db.LocationReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(l => l.JurisdictionId == jurisdictionId);

        if (term.IsRecordNumberOnly)
            query = query.Where(l => l.JurisdictionId == jurisdictionId && l.RecordNumber == number);
        else
        {
            var tests = await WordTestsAsync(context.Db, jurisdictionId, term.Words, context.PlaceNames, cancellationToken);
            if (term.RecordNumber is not null)
            {
                // Digits alone are one word: the record number, or that word as a street number or ZIP code.
                tests[0] = SearchPredicates.Any<LocationReadModel>(
                    [l => l.JurisdictionId == jurisdictionId && l.RecordNumber == number, tests[0]]);
            }

            foreach (var test in tests)
                query = query.Where(test);
        }

        // The street name typed first: the record number, then that street itself, then streets that begin with it
        // ("Elm" before "Belmont"), then by street.
        var lead = term.Words.Select(AddressWords.Clean)
            .FirstOrDefault(w => w.Length > 0 && !char.IsAsciiDigit(w[0])
                                 && AddressWords.DirectionForms(w).Count == 0 && AddressWords.StreetTypeForms(w).Count == 0);
        var ordered = lead is null
            ? query.OrderBy(l => l.RecordNumber == number ? 0 : 1)
            : RankedByStreet(query, number, SearchText.Lower(lead), SearchText.StartsWithLowered(lead));
        return await ordered
            .ThenBy(l => l.StreetAddress)
            .ThenBy(l => l.StreetNumber)
            .ThenByDescending(l => l.RecordNumber)
            .Select(l => l.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    private static IOrderedQueryable<LocationReadModel> RankedByStreet(
        IQueryable<LocationReadModel> query, long number, string exact, string prefix) =>
        query.OrderBy(l => l.RecordNumber == number ? 0
            : l.StreetAddress.ToLower() == exact ? 1
            : EF.Functions.Like(l.StreetAddress.ToLower(), prefix, SearchText.Escape) ? 2
            : 3);

    public async Task<IReadOnlyList<SearchResultItemDto>> RowsAsync(
        SearchContext context, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = await context.Db.LocationReadModels.AsNoTracking().WhereVisibleTo(context.Access)
            .Where(l => ids.Contains(l.Id))
            .ToListAsync(cancellationToken);
        var dtos = (await LocationAddressFormatter.ToDtosAsync(context.Db, context.JurisdictionId, rows, cancellationToken))
            .ToDictionary(l => l.Id);
        context.PlaceNames.Shown(dtos.Keys);
        var textWords = context.Term.Words.Where(w => !w.All(char.IsAsciiDigit)).Select(LocationMatchKeyBuilder.Text).OfType<string>().ToList();
        static bool Holds(string? text, string word) => LocationMatchKeyBuilder.Text(text)?.Contains(word, StringComparison.Ordinal) == true;

        return ids.Where(dtos.ContainsKey).Select(id => dtos[id]).Select(l =>
        {
            var street = LocationAddressFormatter.StreetLine(l);
            var place = string.IsNullOrWhiteSpace(l.CommonPlaceName) ? null : l.CommonPlaceName.Trim();
            var title = !string.IsNullOrWhiteSpace(street) ? street : place ?? $"#{l.RecordNumber}";
            var cityZip = string.Join(' ', new[] { l.City, l.Zip }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
            // A named place's title already begins with its name (roadmap 1.12).
            var said = place == title || l.Kind == LocationKinds.NamedPlace;
            // Another of its names, where only that says why it was found.
            var other = l.PlaceNames.Skip(1).FirstOrDefault(n => textWords.Any(w => Holds(n, w) && !Holds($"{title} {place} {cityZip}", w)));
            var details = new[] { said ? null : place, other, cityZip }.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d!).ToList();
            var matchedOn = l.RecordNumber == context.Term.RecordNumber ? "Record number"
                : textWords.Count > 0 && l.PlaceNames.Any(n => textWords.All(w => Holds(n, w)))
                    ? "Place name"
                    : "Address";
            return new SearchResultItemDto(Kind, l.Id, l.RecordNumber, title, details, null, null, matchedOn);
        }).ToList();
    }

    /// <summary>
    /// One test a word typed, each true when the word matches the location somewhere (A4); none when no word holds a letter or
    /// digit. The search of field contacts by an address (roadmap 1.17 PR 4c) reads its words by the same tests.
    /// </summary>
    internal static async Task<List<Expression<Func<LocationReadModel, bool>>>> WordTestsAsync(
        IApplicationDbContext db, Guid jurisdictionId, IEnumerable<string> typed, PlaceNameScreen placeNames, CancellationToken cancellationToken)
    {
        var words = typed.Select(AddressWords.Clean).Where(w => w.Any(char.IsLetterOrDigit)).ToList();
        var items = await AddressItemsAsync(db, jurisdictionId, words, cancellationToken);
        var tests = new List<Expression<Func<LocationReadModel, bool>>>();
        foreach (var word in words)
        {
            var branches = new List<Expression<Func<LocationReadModel, bool>>>();
            if (char.IsAsciiDigit(word[0]))
            {
                // The street number is stored as typed ("100b"). Its leading digits, which have no case, are the prefix
                // the column's text_pattern_ops index serves; the rest of the word is compared lower-cased on both sides.
                var digits = new string(word.TakeWhile(char.IsAsciiDigit).ToArray());
                var numberStart = SearchText.StartsWith(digits);
                if (digits.Length == word.Length)
                    branches.Add(l => l.StreetNumber != null && EF.Functions.Like(l.StreetNumber, numberStart, SearchText.Escape));
                else
                {
                    var wordStart = SearchText.StartsWithLowered(word);
                    branches.Add(l => l.StreetNumber != null && EF.Functions.Like(l.StreetNumber, numberStart, SearchText.Escape)
                                      && EF.Functions.Like(l.StreetNumber.ToLower(), wordStart, SearchText.Escape));
                }
                if (word.Length == 5 && word.All(char.IsAsciiDigit))
                {
                    var zip = SearchText.StartsWith(word);
                    branches.Add(l => l.Zip != null && EF.Functions.Like(l.Zip, zip, SearchText.Escape));
                }
            }

            var directions = items.Where(i => i.Type == PicklistTypes.Direction && AddressWords.DirectionForms(word).Contains(i.Form)).Select(i => i.Id).Distinct().ToList();
            if (directions.Count > 0)
                branches.Add(l => (l.PreDirectionId != null && directions.Contains(l.PreDirectionId.Value))
                                  || (l.PostDirectionId != null && directions.Contains(l.PostDirectionId.Value)));
            var streetTypes = items.Where(i => i.Type == PicklistTypes.StreetType && AddressWords.StreetTypeForms(word).Contains(i.Form)).Select(i => i.Id).Distinct().ToList();
            if (streetTypes.Count > 0)
                branches.Add(l => l.StreetTypeId != null && streetTypes.Contains(l.StreetTypeId.Value));

            // A4's "failing that, the text": a direction or street type is matched in the text as a whole word, so "S"
            // finds neither 100 N Main St by its city (San Antonio) nor by a street word (Sunset), while "North Richland
            // Hills", "St Paul" and "Highway 75" are found by the words they hold, whatever ids the location has.
            var wholeWord = directions.Count > 0 || streetTypes.Count > 0;
            branches.AddRange(wholeWord ? WholeWordBranches(word) : TextBranches(word));
            branches.Add(placeNames.ByName(wholeWord ? WholeWordOfPlaceName(word) : TextOfPlaceName(word)));
            branches.AddRange(CrossStreetBranches(word, wholeWord));
            if (await NamedByKeyAsync(db, jurisdictionId, word, wholeWord, cancellationToken) is { Count: > 0 } known)
                branches.Add(placeNames.ByName(l => known.Contains(l.Id)));
            tests.Add(SearchPredicates.Any(branches));
        }

        return tests;
    }

    /// <summary>
    /// The word in the street name or city, lower-cased: contained when it has three or more characters and
    /// is not digits alone, else only as the start of a word (A5; digits alone as a numbered route's number).
    /// </summary>
    private static IEnumerable<Expression<Func<LocationReadModel, bool>>> TextBranches(string word)
    {
        if (IsContained(word))
        {
            var contains = SearchText.ContainsLowered(word);
            yield return l => EF.Functions.Like(l.StreetAddress.ToLower(), contains, SearchText.Escape);
            yield return l => EF.Functions.Like(l.City.ToLower(), contains, SearchText.Escape);
            yield break;
        }

        var start = SearchText.StartsWithLowered(word);
        var afterSpace = SearchPredicates.AfterSpaceLowered(word);
        yield return l => EF.Functions.Like(l.StreetAddress.ToLower(), start, SearchText.Escape)
                          || EF.Functions.Like(l.StreetAddress.ToLower(), afterSpace, SearchText.Escape);
        if (!word.All(char.IsAsciiDigit))
            yield return l => EF.Functions.Like(l.City.ToLower(), start, SearchText.Escape)
                              || EF.Functions.Like(l.City.ToLower(), afterSpace, SearchText.Escape);
    }

    /// <summary>The word in the place's first name, as <see cref="TextBranches"/> looks for it.</summary>
    private static Expression<Func<LocationReadModel, bool>> TextOfPlaceName(string word)
    {
        if (IsContained(word))
        {
            var contains = SearchText.ContainsLowered(word);
            return l => l.CommonPlaceName != null && EF.Functions.Like(l.CommonPlaceName.ToLower(), contains, SearchText.Escape);
        }

        var start = SearchText.StartsWithLowered(word);
        var afterSpace = SearchPredicates.AfterSpaceLowered(word);
        return l => l.CommonPlaceName != null
                    && (EF.Functions.Like(l.CommonPlaceName.ToLower(), start, SearchText.Escape)
                        || EF.Functions.Like(l.CommonPlaceName.ToLower(), afterSpace, SearchText.Escape));
    }

    /// <summary>Whether a word is looked for anywhere in the text (A5), or else only as the start of a word.</summary>
    private static bool IsContained(string word) => word.Length >= 3 && !word.All(char.IsAsciiDigit);

    /// <summary>
    /// The word in an intersection's second street, by its match key: a direction or street type as a whole word, which the key holds
    /// as its abbreviation where it is one, and any other as <see cref="TextBranches"/> looks for it.
    /// </summary>
    private static IEnumerable<Expression<Func<LocationReadModel, bool>>> CrossStreetBranches(string word, bool wholeWord)
    {
        var standard = AddressWords.DirectionForms(word).Concat(AddressWords.StreetTypeForms(word)).FirstOrDefault();
        foreach (var pattern in KeyPatterns(word, wholeWord).Union(standard is null ? [] : KeyPatterns(standard, wholeWord: true)))
            yield return l => l.CrossStreetKey != null && EF.Functions.Like(l.CrossStreetKey, pattern, SearchText.Escape);
    }

    /// <summary>
    /// The locations one of whose names has the word by its key and not by the first name's text, which is a test of its own: the names
    /// after the first, and a first one with a mark in the word ("Wendy's" by "wendys"). Read first, as ids, so that this stays a branch
    /// the read model's own index serves; few places have such a name.
    /// </summary>
    private static async Task<IReadOnlyCollection<Guid>> NamedByKeyAsync(
        IApplicationDbContext db, Guid jurisdictionId, string word, bool wholeWord, CancellationToken cancellationToken)
    {
        var tests = KeyPatterns(word, wholeWord)
            .Select(pattern => (Expression<Func<LocationPlaceName, bool>>)(n => n.NameKey != null && EF.Functions.Like(n.NameKey, pattern, SearchText.Escape)))
            .ToList();
        var asTyped = SearchText.ContainsLowered(word);
        return tests.Count == 0 ? [] : await db.LocationPlaceNames.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && (n.SortOrder > 0 || !EF.Functions.Like(n.Name.ToLower(), asTyped, SearchText.Escape)))
            .Where(SearchPredicates.Any(tests))
            .Select(n => n.LocationId).Distinct()
            .ToListAsync(cancellationToken);
    }

    /// <summary>The LIKE patterns of a word in a match key (<see cref="LocationMatchKeyBuilder.Text"/>), whose words single spaces part.</summary>
    private static IReadOnlyList<string> KeyPatterns(string word, bool wholeWord)
    {
        if (LocationMatchKeyBuilder.Text(word) is not { } key)
            return [];
        var escaped = SearchText.EscapeLike(key);
        return wholeWord ? [escaped, $"{escaped} %", $"% {escaped}", $"% {escaped} %"]
            : IsContained(word) ? [$"%{escaped}%"]
            : [$"{escaped}%", $"% {escaped}%"];
    }

    /// <summary>
    /// The word as a whole word of the street name or city, lower-cased: the whole text, or a word of it
    /// between the text's ends, spaces and a period after it ("St. Paul").
    /// </summary>
    private static IEnumerable<Expression<Func<LocationReadModel, bool>>> WholeWordBranches(string word)
    {
        var exact = SearchText.Lower(word);
        var escaped = SearchText.EscapeLike(exact);
        string first = escaped + " %", firstDot = escaped + ".%", last = "% " + escaped, middle = "% " + escaped + " %",
            middleDot = "% " + escaped + ".%";
        yield return l => l.StreetAddress.ToLower() == exact
                          || EF.Functions.Like(l.StreetAddress.ToLower(), first, SearchText.Escape)
                          || EF.Functions.Like(l.StreetAddress.ToLower(), firstDot, SearchText.Escape)
                          || EF.Functions.Like(l.StreetAddress.ToLower(), last, SearchText.Escape)
                          || EF.Functions.Like(l.StreetAddress.ToLower(), middle, SearchText.Escape)
                          || EF.Functions.Like(l.StreetAddress.ToLower(), middleDot, SearchText.Escape);
        yield return l => l.City.ToLower() == exact
                          || EF.Functions.Like(l.City.ToLower(), first, SearchText.Escape)
                          || EF.Functions.Like(l.City.ToLower(), firstDot, SearchText.Escape)
                          || EF.Functions.Like(l.City.ToLower(), last, SearchText.Escape)
                          || EF.Functions.Like(l.City.ToLower(), middle, SearchText.Escape)
                          || EF.Functions.Like(l.City.ToLower(), middleDot, SearchText.Escape);
    }

    /// <summary>The word as a whole word of the place's first name, as <see cref="WholeWordBranches"/> looks for it.</summary>
    private static Expression<Func<LocationReadModel, bool>> WholeWordOfPlaceName(string word)
    {
        var exact = SearchText.Lower(word);
        var escaped = SearchText.EscapeLike(exact);
        string first = escaped + " %", firstDot = escaped + ".%", last = "% " + escaped, middle = "% " + escaped + " %",
            middleDot = "% " + escaped + ".%";
        return l => l.CommonPlaceName != null
                    && (l.CommonPlaceName.ToLower() == exact
                        || EF.Functions.Like(l.CommonPlaceName.ToLower(), first, SearchText.Escape)
                        || EF.Functions.Like(l.CommonPlaceName.ToLower(), firstDot, SearchText.Escape)
                        || EF.Functions.Like(l.CommonPlaceName.ToLower(), last, SearchText.Escape)
                        || EF.Functions.Like(l.CommonPlaceName.ToLower(), middle, SearchText.Escape)
                        || EF.Functions.Like(l.CommonPlaceName.ToLower(), middleDot, SearchText.Escape));
    }

    /// <summary>
    /// The jurisdiction's direction and street-type items whose value or label is a form of a word typed, each with the
    /// form it holds. Active or not: a location keeps the item it was given.
    /// </summary>
    private static async Task<List<(Guid Id, string Type, string Form)>> AddressItemsAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var forms = words.SelectMany(w => AddressWords.DirectionForms(w).Concat(AddressWords.StreetTypeForms(w))).Distinct().ToList();
        if (forms.Count == 0)
            return [];
        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId
                        && (p.PicklistType == PicklistTypes.Direction || p.PicklistType == PicklistTypes.StreetType)
                        && (forms.Contains(p.Value.ToUpper()) || forms.Contains(p.Label.ToUpper())))
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.Label })
            .ToListAsync(cancellationToken);
        return items
            .SelectMany(i => new[] { i.Value, i.Label }.Select(f => (i.Id, i.PicklistType, Form: f.Trim().ToUpperInvariant())))
            .Where(i => forms.Contains(i.Form))
            .Distinct()
            .ToList();
    }
}

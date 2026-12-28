using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Search;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore.Query;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Matching;

/// <summary>A name word of a typed term: its key form, its lower-cased text and its Soundex (roadmap 1.14, D4, D5).</summary>
/// <param name="Key">As the match keys hold it (<see cref="MatchNormalizer.Name"/>): capitals, no accent or punctuation.</param>
/// <param name="Lower">As typed, lower-cased, for the start of a word of the name's own text.</param>
/// <param name="Soundex">Its Soundex, or null for a word under three letters, which is only ever a start (A5).</param>
/// <param name="SurnameOnly">Typed before a comma ("Doyle, Kevin"): the last or business name only (A8).</param>
/// <param name="TextOnly">
/// Holds a digit ("3M", or a plate typed in the box), or letters the keys do not keep (Cyrillic, Han: the keys hold A to Z
/// only): such a word is matched as the start of a word of the name's own text alone, never by a key its letters would make.
/// </param>
/// <param name="OrganizationKeys">
/// The key forms an organization is matched by for this word (roadmap 1.13, D9; 1.14 PR 6): its organization form
/// (<see cref="MatchNormalizer.OrganizationName"/>: "Walgreens" is WALGREEN, "AT&amp;T" is ATANDT), which a key must
/// equal, so "Walgreen Co." and "Walgreens #4412" find each other; then <paramref name="Key"/>, whose start is looked up
/// as for every name, the form every business's keys keep beside the organization forms (and the only one a business
/// whose keys are not yet rewritten holds, D10). A word whose organization form is under three letters keeps its plain
/// form only ("Bus" would be BU, "As" A). Empty for a <paramref name="TextOnly"/> word.
/// </param>
/// <param name="IsOrganizationNoise">
/// A legal-form or article word (<see cref="MatchNormalizer.OrganizationNoiseWords"/>: THE, INC, LLC, CO ...), which an
/// organization's name is matched without unless it is nothing else (<see cref="NameSearchTerm.ForOrganizations"/>).
/// </param>
internal sealed record NameSearchWord(
    string Key, string Lower, string? Soundex, bool SurnameOnly, bool TextOnly,
    IReadOnlyList<string>? OrganizationKeys = null, bool IsOrganizationNoise = false)
{
    /// <summary>The forms this word is looked up by among names of <paramref name="nameType"/>: an organization's (D9) or the key alone.</summary>
    public IReadOnlyList<string> KeysFor(string? nameType) =>
        nameType == NameTypes.Business && OrganizationKeys is { Count: > 0 } organization ? organization : [Key];
}

/// <summary>
/// A name term read once (roadmap 1.14, D4, A8), for the search box and the Names search and list alike: the words
/// with a letter, a date of birth, a year of birth beside a name word, or, for digits only, a record number and
/// nothing else.
/// </summary>
internal sealed record NameSearchTerm(
    IReadOnlyList<NameSearchWord> Words, DateOnly? DateOfBirth, int? BirthYear, long? RecordNumber)
{
    private const int SoundexMinimumLetters = 3;

    /// <summary>
    /// The most words a name term may hold, as the search box's (<see cref="SearchTermReader.MaxWords"/>): each word is
    /// a union of index reads, so the Names search and list refuse more (their validators) rather than build a statement
    /// of hundreds of them, and <see cref="Read"/> reads a term of more (the box counts words between spaces only, so
    /// "Garza,Ana" is one word there) as no name rather than drop words and find more than was typed.
    /// </summary>
    public const int MaxWords = SearchTermReader.MaxWords;

    /// <summary>
    /// The term's date of birth, for the audit's date-of-birth lookup (as <c>SearchAllQuery.DateOfBirthToken</c>): any
    /// whole date, since the audit does not know the agency's today and a future date names nothing the term does not.
    /// </summary>
    public static DateTime? DateOfBirthToken(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : Read(text, DateOnly.MaxValue).DateOfBirth?.ToDateTime(TimeOnly.MinValue);

    /// <summary>
    /// The term with each date in it replaced by "[date of birth]", for an export's filter description, which never
    /// quotes an identifier's value (1.4).
    /// </summary>
    public static string? WithoutDatesOfBirth(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;
        foreach (var word in Split(text).Where(w => SearchTermReader.DateOfBirthOf(w, DateOnly.MaxValue) is not null).Distinct())
            text = text.Replace(word, "[date of birth]", StringComparison.Ordinal);
        return text;
    }

    /// <summary>The words of <paramref name="text"/> as <see cref="Read"/> counts them: split on white space and commas.</summary>
    public static int WordCount(string? text) => Split(text ?? string.Empty).Length;

    /// <summary>Whether the term holds anything a name could match.</summary>
    public bool IsEmpty => Words.Count == 0 && DateOfBirth is null && BirthYear is null && RecordNumber is null;

    /// <summary>
    /// The term as an organization's name is matched (roadmap 1.13, D9; 1.14 PR 6): without its legal-form and article
    /// words ("Walgreen Co." is matched as "Walgreen"), as the organization keys are written without them, unless the term
    /// is nothing else ("The Company"), or nothing else holds two letters or digits: "The A" is not matched as "A" alone,
    /// a word that short being refused as a term of its own (A5). Each word is then looked up by its organization forms
    /// (<see cref="NameSearchWord.KeysFor"/>).
    /// </summary>
    public NameSearchTerm ForOrganizations()
    {
        var kept = Words.Where(w => !w.IsOrganizationNoise).ToList();
        return kept.Count == Words.Count || !kept.Any(w => w.Lower.Count(char.IsLetterOrDigit) >= 2) ? this : this with { Words = kept };
    }

    /// <summary>The term for names of <paramref name="nameType"/>: an organization's reading for businesses alone, else as read.</summary>
    public NameSearchTerm For(string? nameType) => nameType == NameTypes.Business ? ForOrganizations() : this;

    public static NameSearchTerm Read(string? text, DateOnly today)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length > 0 && trimmed.All(char.IsAsciiDigit))
            return new([], null, null,
                trimmed.Length <= SearchTermReader.MaxRecordNumberDigits ? long.Parse(trimmed, CultureInfo.InvariantCulture) : null);

        // A comma makes the words before it surname words; any later comma only separates.
        var comma = trimmed.IndexOf(',');
        var tokens = (comma < 0 ? [] : Split(trimmed[..comma]).Select(t => (Text: t, Surname: true)))
            .Concat(Split(comma < 0 ? trimmed : trimmed[(comma + 1)..]).Select(t => (Text: t, Surname: false)))
            .ToList();
        if (tokens.Count > MaxWords)
            return new([], null, null, null);

        var words = new List<NameSearchWord>();
        DateOnly? dateOfBirth = null;
        int? year = null;
        foreach (var (token, surname) in tokens)
        {
            if (SearchTermReader.DateOfBirthOf(token, today) is { } date)
            {
                dateOfBirth ??= date;
                continue;
            }

            if (token.Length == 4 && token.All(char.IsAsciiDigit)
                && int.Parse(token, CultureInfo.InvariantCulture) is var number && number >= 1900 && number <= today.Year)
            {
                year ??= number;
                continue;
            }

            // A word with no letter (a report or street number) is no name word: it would be the start of every key.
            if (!token.Any(char.IsLetter))
                continue;
            var key = MatchNormalizer.Name(token);
            var textOnly = key.Length == 0 || token.Any(char.IsAsciiDigit);
            words.Add(new NameSearchWord(key, SearchText.Lower(token),
                !textOnly && key.Length >= SoundexMinimumLetters ? Soundex.Encode(key) : null, surname, textOnly,
                textOnly ? [] : OrganizationKeysOf(token, key),
                // A word with a digit ("CO2", "PC2") is no legal-form word, whatever its letters spell.
                !textOnly && MatchNormalizer.OrganizationNoiseWords.Contains(key)));
        }

        // A year of birth only beside a name word: alone it is no name.
        return new NameSearchTerm(words, dateOfBirth, words.Count > 0 ? year : null, null);
    }

    /// <summary>A word's organization forms (<see cref="NameSearchWord.OrganizationKeys"/>): its organization form, then its key.</summary>
    private static IReadOnlyList<string> OrganizationKeysOf(string token, string key)
    {
        var organization = MatchNormalizer.OrganizationName(token);
        return organization.Length < OrganizationFormMinimumLetters || organization == key
            ? [key]
            : [organization, key];
    }

    /// <summary>An organization form under this many letters is not looked up (<see cref="NameSearchWord.OrganizationKeys"/>).</summary>
    internal const int OrganizationFormMinimumLetters = 3;

    /// <summary>Split on any white space (a pasted non-breaking space or line break too) and on commas.</summary>
    private static string[] Split(string text)
    {
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var separator = i == text.Length || char.IsWhiteSpace(text[i]) || text[i] == ',';
            if (!separator && start < 0)
                start = i;
            else if (separator && start >= 0)
            {
                words.Add(text[start..i]);
                start = -1;
            }
        }

        return [.. words];
    }
}

/// <summary>What a name search reads beside its term: the database, the jurisdiction, the agency's sounds-like setting
/// (D5), the agency's date, which bounds a date or a year of birth, and the details closed to the reader, whose keys find
/// nobody for them (<see cref="ClosedNameDetails"/>; hardly ever any).</summary>
internal sealed record NameMatchContext(
    IApplicationDbContext Db, Guid JurisdictionId, bool SoundsLike, DateOnly Today, IReadOnlyList<Guid> ClosedDetails)
{
    /// <summary>The context for the active agency, its settings read once.</summary>
    public static async Task<NameMatchContext> ReadAsync(
        IApplicationDbContext db, Guid jurisdictionId, TimeProvider time, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, db.Access.AgencyId, cancellationToken);
        return await ReadAsync(db, jurisdictionId, settings, time, cancellationToken);
    }

    /// <summary>The same with the active agency's settings already read.</summary>
    public static async Task<NameMatchContext> ReadAsync(
        IApplicationDbContext db, Guid jurisdictionId, AgencySettings settings, TimeProvider time, CancellationToken cancellationToken)
    {
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(time.GetUtcNow().UtcDateTime, zone));
        return new NameMatchContext(db, jurisdictionId,
            SearchSettings.Parse(settings.Effective(ConfigurationKeys.SearchSoundsLike)) == SearchSettings.On, today,
            await ClosedNameDetails.IdsAsync(db, jurisdictionId, nameIds: null, cancellationToken));
    }
}

/// <summary>
/// The one name matcher (roadmap 1.14, D4, D5, A2, A8), used by the search box's person and organization groups and by
/// the Names search and list. A name matches when every name word matches it somewhere: the start of the last-name or
/// first-name key of any of its match-key rows (primary, alias, other date of birth, SID), or the start of any word of
/// its last or business, first or middle name (a word of one or two letters a key's start only, A5); for a person with
/// sounds-like on, also a key row's Soundex. A date of birth must equal a key row's, a year of birth hold one (beside a
/// business name, the year is a word of it). Each word's names are a union of id sets one index serves each, so the
/// planner never reads the whole name index for an <c>OR</c>; a name is in every word's set. A name flagged
/// unidentified is found by its record number and date of birth only, as the duplicate check treats it. Where only
/// businesses are searched (the box's organizations group, a Names search or list of organizations), a word is looked up
/// by its organization forms and the legal-form and article words are left out (roadmap 1.13, D9; 1.14 PR 6:
/// <see cref="NameSearchTerm.ForOrganizations"/>), so "Walgreen Co." finds "Walgreens #4412", and a term of two or more
/// words also matches a key that its words joined start or equal, as a business's alias is keyed joined only ("Joe's
/// Diner" finds the trade name JOESDINER that no single word of it starts). Visibility, jurisdiction and merges are the
/// caller's query's.
/// </summary>
internal static class NameSearchMatcher
{
    /// <summary>The names <paramref name="term"/> matches, sounds-like ones included when the context allows them.</summary>
    public static IQueryable<NameReadModel> Matching(
        this IQueryable<NameReadModel> query, NameMatchContext context, NameSearchTerm term, string? nameType)
    {
        if (term.RecordNumber is { } number)
            return query.Where(n => n.RecordNumber == number);
        term = term.For(nameType);
        var joined = JoinedSet(context, term, nameType, equal: false);
        foreach (var word in term.Words)
        {
            var set = WordSet(context, word, nameType, soundsLike: context.SoundsLike);
            if (joined is not null)
                set = set.Union(joined);
            query = query.Where(n => set.Contains(n.Id));
        }

        if (term.DateOfBirth is { } date)
        {
            var born = BornSet(context, nameType, date, null);
            query = query.Where(n => born.Contains(n.Id));
        }

        if (term.BirthYear is { } year)
        {
            // A year of birth for a person (A8); a business has none, so for one the year is a word of its name
            // ("Club 2000"), as a word with a digit is. A union, not an OR, as every word's set (A2).
            var years = nameType == NameTypes.Business ? null : BornSet(context, NameTypes.Person, null, year);
            var named = nameType == NameTypes.Person
                ? null
                : WordSet(context, new NameSearchWord("", year.ToString(CultureInfo.InvariantCulture), null, false, true),
                    NameTypes.Business, soundsLike: false);
            var set = years is null ? named! : named is null ? years : years.Union(named);
            query = query.Where(n => set.Contains(n.Id));
        }

        return query;
    }

    /// <summary>
    /// The rank of a matched name, best first (D4, D5): 0 when every word equals a key of the name, 1 when every word
    /// matched without sounds-like, 2 a sounds-like match. Null when the term has no name word to rank by.
    /// </summary>
    public static Expression<Func<NameReadModel, int>>? Rank(NameMatchContext context, NameSearchTerm term, string? nameType)
    {
        if (term.RecordNumber is not null || term.Words.Count == 0)
            return null;
        term = term.For(nameType);
        var joined = JoinedSet(context, term, nameType, equal: true);
        var equal = InAll(term.Words.Select(w => joined is null ? EqualSet(context, w, nameType) : EqualSet(context, w, nameType).Union(joined)).ToList());
        if (!SoundsLikeApplies(context, term, nameType))
            return Ranked(equal, null);
        return Ranked(equal, InAll(term.Words.Select(w => WordSet(context, w, nameType, soundsLike: false)).ToList()));
    }

    /// <summary>Whether a matched name is a sounds-like match only (D5), for its row's mark; null when none can be.</summary>
    public static Expression<Func<NameReadModel, bool>>? IsSoundsLikeOnly(NameMatchContext context, NameSearchTerm term, string? nameType)
    {
        if (term.RecordNumber is not null || !SoundsLikeApplies(context, term, nameType))
            return null;
        term = term.For(nameType);
        var exact = InAll(term.Words.Select(w => WordSet(context, w, nameType, soundsLike: false)).ToList());
        return Expression.Lambda<Func<NameReadModel, bool>>(Expression.Not(exact.Body), exact.Parameters);
    }

    /// <summary>Sounds-like is for persons (D5), with the setting on, and for a word long enough to have a Soundex.</summary>
    private static bool SoundsLikeApplies(NameMatchContext context, NameSearchTerm term, string? nameType) =>
        context.SoundsLike && nameType != NameTypes.Business && term.Words.Any(w => w.Soundex is not null);

    private static Expression<Func<NameReadModel, int>> Ranked(
        Expression<Func<NameReadModel, bool>> equal, Expression<Func<NameReadModel, bool>>? exact)
    {
        var parameter = equal.Parameters[0];
        Expression rank = exact is null
            ? Expression.Constant(1)
            : Expression.Condition(ReplacingExpressionVisitor.Replace(exact.Parameters[0], parameter, exact.Body),
                Expression.Constant(1), Expression.Constant(2));
        return Expression.Lambda<Func<NameReadModel, int>>(Expression.Condition(equal.Body, Expression.Constant(0), rank), parameter);
    }

    private static Expression<Func<NameReadModel, bool>> InAll(IReadOnlyList<IQueryable<Guid>> sets)
    {
        Expression<Func<NameReadModel, bool>> all = n => true;
        foreach (var set in sets)
        {
            Expression<Func<NameReadModel, bool>> inSet = n => set.Contains(n.Id);
            all = Expression.Lambda<Func<NameReadModel, bool>>(
                Expression.AndAlso(all.Body, ReplacingExpressionVisitor.Replace(inSet.Parameters[0], all.Parameters[0], inSet.Body)),
                all.Parameters);
        }

        return all;
    }

    /// <summary>A word under this many letters is matched as the start of a key only (A5).</summary>
    private const int ShortWordLetters = 3;

    /// <summary>The key rows a word may match: the jurisdiction's, of the type, never an unidentified name's.</summary>
    private static IQueryable<NameMatchKeyReadModel> Keys(NameMatchContext context, string? nameType)
    {
        var jurisdictionId = context.JurisdictionId;
        var keys = Open(context, context.Db.NameMatchKeyReadModels.AsNoTracking().Where(k => k.JurisdictionId == jurisdictionId && !k.IsUnidentified));
        return nameType is null ? keys : keys.Where(k => k.NameType == nameType);
    }

    /// <summary>
    /// <paramref name="keys"/> without those made from a detail closed to the reader (3.3 D18). Without one, which is nearly
    /// always, the query is as it was.
    /// </summary>
    private static IQueryable<NameMatchKeyReadModel> Open(NameMatchContext context, IQueryable<NameMatchKeyReadModel> keys)
    {
        var closed = context.ClosedDetails;
        return closed.Count == 0 ? keys : keys.Where(k => !closed.Contains(k.SourceItemId));
    }

    /// <summary>The names a word matches, as a union of id sets one index serves each (A2).</summary>
    private static IQueryable<Guid> WordSet(NameMatchContext context, NameSearchWord word, string? nameType, bool soundsLike)
    {
        var sets = new List<IQueryable<Guid>>();
        if (!word.TextOnly)
        {
            var keys = Keys(context, nameType);
            var prefix = word.Key + "%";
            sets.Add(keys.Where(k => EF.Functions.Like(k.LastNameKey, prefix)).Select(k => k.NameId));
            if (!word.SurnameOnly)
                sets.Add(keys.Where(k => k.FirstNameKey != null && EF.Functions.Like(k.FirstNameKey, prefix)).Select(k => k.NameId));

            // An organization's word also matches a key equal to its organization form (1.13 D9): "Walgreens" finds the key
            // WALGREEN of "Walgreen Co.". Equal, not a start: the form's start would be the start of more than was typed
            // ("Ross" as ROS% would find Rosa's and Rosewood). Every word of an organization's name is a key of its own, so
            // a word typed whole meets it.
            foreach (var form in word.KeysFor(nameType).Where(f => f != word.Key))
                sets.Add(keys.Where(k => k.LastNameKey == form).Select(k => k.NameId));
        }

        // A word of one or two letters (an initial, "Vu") is the start of a key only (A5): as the start of any word of the
        // name's text it is in nearly every name, which no trigram serves.
        if (!word.TextOnly && word.Key.Length < ShortWordLetters)
            return SearchPredicates.Union(sets)!;

        var jurisdictionId = context.JurisdictionId;
        var names = context.Db.NameReadModels.AsNoTracking().Where(n => n.JurisdictionId == jurisdictionId && !n.IsUnidentified);
        if (nameType is not null)
            names = names.Where(n => n.NameType == nameType);
        var start = SearchText.StartsWithLowered(word.Lower);
        var afterSpace = SearchPredicates.AfterSpaceLowered(word.Lower);
        sets.Add(names.Where(n => EF.Functions.Like(n.LastOrBusinessName.ToLower(), start, SearchText.Escape)
                                  || EF.Functions.Like(n.LastOrBusinessName.ToLower(), afterSpace, SearchText.Escape))
            .Select(n => n.Id));
        if (!word.SurnameOnly)
        {
            sets.Add(names.Where(n => n.FirstName != null && (EF.Functions.Like(n.FirstName.ToLower(), start, SearchText.Escape)
                                                              || EF.Functions.Like(n.FirstName.ToLower(), afterSpace, SearchText.Escape)))
                .Select(n => n.Id));
            sets.Add(names.Where(n => n.MiddleName != null && (EF.Functions.Like(n.MiddleName.ToLower(), start, SearchText.Escape)
                                                               || EF.Functions.Like(n.MiddleName.ToLower(), afterSpace, SearchText.Escape)))
                .Select(n => n.Id));
        }

        if (soundsLike && nameType != NameTypes.Business && word.Soundex is { } soundex)
        {
            // Persons only (D5): a business is never matched by how it sounds.
            var persons = Keys(context, NameTypes.Person);
            sets.Add(persons.Where(k => k.LastNameSoundex == soundex).Select(k => k.NameId));
            if (!word.SurnameOnly)
                sets.Add(persons.Where(k => k.FirstNameSoundex == soundex).Select(k => k.NameId));
        }

        return SearchPredicates.Union(sets)!;
    }

    /// <summary>
    /// The organizations one of whose keys the term's words, joined, start (its plain form) or equal (its organization form;
    /// with <paramref name="equal"/>, both equal, the best rank). A business's alias is keyed by its joined forms only
    /// (<see cref="NameMatchKeyReadModel.OrganizationJoinedForms"/>, 1.13 PR 3b), so "Joe's Diner" or "Walgreens Pharmacy"
    /// typed whole meets JOESDINER or WALGREENSPHARMACY, which no word of it starts. Null unless only businesses are
    /// searched and two or more words hold a letter: one word is already looked up by its own start.
    /// </summary>
    private static IQueryable<Guid>? JoinedSet(NameMatchContext context, NameSearchTerm term, string? nameType, bool equal)
    {
        if (nameType != NameTypes.Business || term.Words.Count(w => w.Key.Length > 0) < 2)
            return null;
        var text = string.Join(' ', term.Words.Select(w => w.Lower));
        var plain = MatchNormalizer.Name(text);
        var organization = MatchNormalizer.OrganizationName(text);
        var keys = Keys(context, nameType);
        var sets = new List<IQueryable<Guid>>
        {
            equal
                ? keys.Where(k => k.LastNameKey == plain).Select(k => k.NameId)
                : keys.Where(k => EF.Functions.Like(k.LastNameKey, plain + "%")).Select(k => k.NameId),
        };
        if (organization.Length >= NameSearchTerm.OrganizationFormMinimumLetters && organization != plain)
            sets.Add(keys.Where(k => k.LastNameKey == organization).Select(k => k.NameId));
        return SearchPredicates.Union(sets);
    }

    /// <summary>The names one of whose keys the word equals (in any of its forms, an organization's too), the best rank (D4).</summary>
    private static IQueryable<Guid> EqualSet(NameMatchContext context, NameSearchWord word, string? nameType)
    {
        var keys = Keys(context, nameType);
        if (word.TextOnly)
            return keys.Where(_ => false).Select(k => k.NameId);
        var sets = new List<IQueryable<Guid>>();
        foreach (var form in word.KeysFor(nameType))
        {
            sets.Add(keys.Where(k => k.LastNameKey == form).Select(k => k.NameId));
            if (!word.SurnameOnly)
                sets.Add(keys.Where(k => k.FirstNameKey == form).Select(k => k.NameId));
        }

        return SearchPredicates.Union(sets)!;
    }

    /// <summary>The names with a key row born on the date or in the year; unidentified ones too (D4, A8).</summary>
    private static IQueryable<Guid> BornSet(NameMatchContext context, string? nameType, DateOnly? date, int? year)
    {
        var jurisdictionId = context.JurisdictionId;
        var keys = Open(context, context.Db.NameMatchKeyReadModels.AsNoTracking().Where(k => k.JurisdictionId == jurisdictionId));
        if (nameType is not null)
            keys = keys.Where(k => k.NameType == nameType);
        if (date is { } day)
        {
            var born = day.ToDateTime(TimeOnly.MinValue);
            keys = keys.Where(k => k.DateOfBirth == born);
        }

        if (year is { } y)
        {
            var from = new DateTime(y, 1, 1);
            var to = from.AddYears(1);
            keys = keys.Where(k => k.DateOfBirth >= from && k.DateOfBirth < to);
        }

        return keys.Select(k => k.NameId);
    }
}

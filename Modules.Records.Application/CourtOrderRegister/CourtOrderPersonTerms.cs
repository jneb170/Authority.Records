using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What the person of a court order is written as (roadmap 1.20 PR 5a, D23): the names, aliases, dates of birth, phones and
/// identifiers of their name records and of what the arrests, the citations and the reports on the order copied of them, and the order's own words. It
/// marks where to look first; it cannot find a nickname, a misspelling or a description, so a person reads every text all the same.
/// </summary>
internal sealed partial class CourtOrderPersonTerms
{
    private readonly StateProfile _state;
    private readonly List<ProtectedTerm> _terms = [];
    private readonly List<(string Value, ReleaseSpanKind Kind)> _identifiers = [];

    private CourtOrderPersonTerms(StateProfile state) => _state = state;

    /// <summary>
    /// Of the caller's own reading: the order's subject, and of the records on it only what they could open themselves, since a mark on a
    /// number says whose it is. Without <c>name.read</c> that is the subject alone.
    /// </summary>
    /// <param name="readable">The records the order removes that the caller may open.</param>
    /// <param name="personNames">For each line, the name records of its person.</param>
    public static async Task<CourtOrderPersonTerms> ReadAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, IReadOnlyList<CourtOrderRemovedRecord> readable, ILookup<Guid, Guid> personNames,
        StateProfile state, CancellationToken cancellationToken)
    {
        var terms = new CourtOrderPersonTerms(state);
        terms.AddSubject(order.SubjectName);
        terms.AddBirth(order.SubjectDateOfBirth?.ToDateTime(TimeOnly.MinValue));

        if (!access.CanReadNames)
            return terms;

        List<Guid> Of(string type) => readable.Where(r => r.RecordType == type).Select(r => r.RecordId).ToList();
        var theirs = await CourtOrderRules.ReadableIdsAsync(db, access, CourtOrders.NameRecord,
            readable.SelectMany(r => personNames[r.LineId]).Concat(Of(CourtOrders.NameRecord)).Distinct().ToList(), cancellationToken);
        var (names, _) = await ReleaseDecideReads.NamesAsync(db, access, theirs.ToList(), cancellationToken);
        foreach (var name in names.Values)
        {
            terms.AddName(name.LastOrBusinessName, name.FirstName, name.MiddleName);
            foreach (var (last, first, middle) in name.Aliases)
                terms.AddName(last, first, middle);
            terms.AddBirth(name.DateOfBirth);
            foreach (var birth in name.OtherDatesOfBirth)
                terms.AddBirth(birth);
            terms.AddIdentifier(name.DriversLicenseNumber, ReleaseSpanKind.LicenceOrId);
            terms.AddIdentifier(name.SocialSecurityNumber, ReleaseSpanKind.SocialSecurity);
            foreach (var identifier in name.Identifiers)
                terms.AddIdentifier(identifier, ReleaseSpanKind.LicenceOrId);
            terms.AddPhones(name.Phones);
        }
        foreach (var copy in (await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, Of(CourtOrders.ArrestRecord), cancellationToken)).Values
                     .Concat((await ReleaseDecideReads.CitationSnapshotsAsync(db, access, Of(CourtOrders.CitationRecord), cancellationToken)).Values))
        {
            terms.AddName(copy.LastOrBusinessName, copy.FirstName, copy.MiddleName);
            terms.AddBirth(copy.DateOfBirth);
            terms.AddIdentifier(copy.DriversLicenseNumber, ReleaseSpanKind.LicenceOrId);
            terms.AddIdentifier(copy.SocialSecurityNumber, ReleaseSpanKind.SocialSecurity);
            terms.AddPhones(copy.Phones);
        }
        // A report the person is taken out of says of them what they were called when they were put on it.
        foreach (var report in readable.Where(r => r is { TakenOut: not null, RecordType: CourtOrders.IncidentRecord }))
        {
            var person = personNames[report.LineId].Where(theirs.Contains).ToList();
            foreach (var copy in await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                         .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == report.RecordId && person.Contains(x.NameId) && x.Snapshot != null)
                         .Select(x => x.Snapshot!).ToListAsync(cancellationToken))
            {
                terms.AddName(copy.LastOrBusinessName, copy.FirstName, copy.MiddleName);
                terms.AddBirth(copy.DateOfBirth);
                terms.AddPhones(copy.Phone is { } phone ? [phone] : []);
            }
        }
        return terms;
    }

    /// <summary>
    /// Where the text says one of them. The finder also marks what any release copy withholds of anybody, a victim's e-mail address
    /// among it: that is not this person's, so it is left out, unless their name is in it.
    /// </summary>
    public IReadOnlyList<CourtOrderTextSpan> In(string text)
    {
        // An address hides the name in it from the finder, which marks it whole: looked for without its sign, the name is found. A mark is only
        // where to look first, so one text has no more of them than a decision can take.
        var plain = text.Replace('@', ' ');
        var anybodys = ReleaseSpanFinder.Find(plain, _state, [], []).Select(s => (s.Start, s.Length)).ToHashSet();
        // "Reyes-2026-00000001" fits a VIN's pattern: whatever a mark is of anybody, their name in it makes it theirs.
        var names = anybodys.Count == 0 ? [] : _terms.SelectMany(ReleaseSpanFinder.TermPatterns).ToList();
        var own = _identifiers.Select(i => Digits(i.Value)).Where(d => d.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var theirs = ReleaseSpanFinder.Find(plain, _state, _terms, _identifiers)
            .Where(s => !anybodys.Contains((s.Start, s.Length)) || own.Contains(Digits(text.Substring(s.Start, s.Length)))
                || ReleaseSpanFinder.FoldApostrophes(plain.Substring(s.Start, s.Length)) is var marked && names.Any(n => n.IsMatch(marked)))
            .Select(s => new CourtOrderTextSpan(s.Start, s.Length)).Take(CourtOrderTexts.MaxSpans / 2).ToList();
        if (theirs.Count == 0)
            return [];
        var whole = ReleaseSpanFinder.Find(text, _state, [], []).Select(s => new CourtOrderTextSpan(s.Start, s.Length))
            .Where(w => text.AsSpan(w.Start, w.Length).Contains('@') && theirs.Any(t => t.Start < w.End && w.Start < t.End));
        return CourtOrderTexts.Normalize(text, [.. theirs, .. whole]);
    }

    /// <summary>
    /// Whether a name, as somebody typed it, is the person's: two words of it at least, and every word but an initial one of theirs. A
    /// relative shares the last name, and a lawyer's name has more in it.
    /// </summary>
    public bool Names(string name)
    {
        var marked = In(name);
        var words = Words().Matches(name).Where(w => w.Length > 1).ToList();
        return words.Count >= 2 && words.All(w => marked.Any(s => s.Start <= w.Index && w.Index + w.Length <= s.Start + s.Length));
    }

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}'’-]+")]
    private static partial Regex Words();

    private static string Digits(string value) => string.Concat(value.Where(char.IsLetterOrDigit));

    /// <summary>The name as the order writes it, "Last, First Middle" or "First Middle Last", and its words.</summary>
    private void AddSubject(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        Add(name);
        var parts = name.Split(',', 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2)
            Add($"{parts[1]} {parts[0]}");
        foreach (var word in name.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Trim('.').Length > 1))
            Add(word);
    }

    private void AddName(string? last, string? first, string? middle)
    {
        foreach (var part in new[] { last, first, middle, Whole(first, middle, last), Whole(first, null, last) })
            Add(part);
    }

    private static string? Whole(string? first, string? middle, string? last) =>
        string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(last)
            ? null
            : string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));

    private void Add(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            _terms.Add(new ProtectedTerm(text.Trim(), IsPhone: false, null));
    }

    private void AddBirth(DateTime? birth)
    {
        if (birth is { } date)
            _terms.Add(new ProtectedTerm(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), IsPhone: false, null, IsDate: true));
    }

    private void AddPhones(IEnumerable<string> phones)
    {
        foreach (var phone in phones.Where(p => !string.IsNullOrWhiteSpace(p)))
            _terms.Add(new ProtectedTerm(phone.Trim(), IsPhone: true, null));
    }

    private void AddIdentifier(string? value, ReleaseSpanKind kind)
    {
        if (!string.IsNullOrWhiteSpace(value))
            _identifiers.Add((value.Trim(), kind));
    }
}

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3 (D36): <c>ReadToDecide</c> reads records past the caller's permissions, restrictions, module switches and
/// the deleted-record filter, so that a protective check (withholding a juvenile's row, marking a print JUVENILE, a
/// restriction decided from a linked record) does not weaken because the caller sees less. Its values decide and are never
/// shown: never selected into a DTO, a page or a file (<c>AgencyScopeExtensions</c>, "Reads to decide, not to show").
/// Until this test nothing held a use to that; the review pack said "read each use".
/// </summary>
/// <remarks>
/// <para><b>The decision: what "selected into" means, and how each is held.</b></para>
/// <list type="number">
/// <item><b>A page.</b> A Razor page or component, an endpoint, or any code outside the Application layer. The extension
/// class is <c>internal</c> and the Application assembly grants its internals to test projects only, so the compiler keeps
/// every page out; rule 1 checks both by reflection. A page sees only what a request returns, which rule 2 covers.</item>
/// <item><b>A DTO.</b> A value of any named type: a response, a DTO, a record or class, an export or print row, a read
/// model. Rule 2: in the statement that reads through <c>ReadToDecide</c>, the rows are reduced to an anonymous type, a
/// tuple, a scalar or an aggregate (<c>Select</c>, query <c>select</c>, <c>Any</c>, <c>Count</c>, ..., a
/// <c>ToDictionary</c> with a value selector). The statement is flagged when it builds a named type (collections,
/// exceptions and date, time and id values aside), when a selector hands on the row itself rather than values of it
/// (<c>n =&gt; n</c>, a method group, or the row named bare: <c>Row.From(n)</c>, <c>new { Row = n }</c>), when it
/// materializes whole rows without a projection, or when it hands the query on unreduced (stores it or returns it), since
/// the rows could then be selected into anything elsewhere. An anonymous type cannot
/// cross a method's signature, so a value it holds reaches a DTO only by a copy that a reviewer of that method sees.</item>
/// <item><b>A file.</b> A CSV, PDF, print, release copy or public output. These are written from named row types in the
/// Application layer, so rule 2 covers the read itself. What a single statement cannot show is the copy made later from an
/// anonymous projection, so rule 3 is a census: every file that calls <c>ReadToDecide</c>, or a helper in the release
/// builder that reads through it and hands on named rows, is listed with how many calls it holds and what their values
/// decide. A new use, or one more in a listed file, fails until a reviewer reads it and lists it.</item>
/// </list>
/// <para>
/// What is "shown" is a value read through <c>ReadToDecide</c> itself. A decision derived from one may be shown: a JUVENILE
/// mark, a withheld cell, a count, a pseudonym in place of a name, the names of missing fields. Three listed files do put
/// read values in output, each under a rule of its own that is named in its entry: the media blotter (numbers of records
/// the preparer already sees), the court-order candidate list (only records the caller may open) and the restricted-record
/// access log (the audit trail).
/// </para>
/// <para>
/// A source scan, not a compiler analysis, in the style of <see cref="RecordVisibilityCoverageTests"/>. A use is the
/// statement around a <c>.ReadToDecide</c>, and it goes on past a parenthesised <c>(await ...)</c>. Comments, string and
/// char literals are blanked first, so a read written inside a string (an interpolation hole) would vanish with it: none
/// may be.
/// </para>
/// </remarks>
public sealed class ReadToDecideCoverageTests
{
    // ---- 1. A page cannot call it ----

    [Fact]
    public void Only_the_Application_layer_can_call_ReadToDecide()
    {
        var reads = typeof(AgencyScopeExtensions).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "ReadToDecide")
            .ToList();
        Assert.NotEmpty(reads);
        Assert.All(reads, m => Assert.False(m.DeclaringType!.IsVisible, $"{m.DeclaringType} declares ReadToDecide and is public."));

        // Every assembly granted the Application layer's internals is a test project: no host, page or endpoint is.
        var granted = typeof(AgencyScopeExtensions).Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(a => a.AssemblyName.Split(',')[0].Trim())
            .ToList();
        Assert.NotEmpty(granted);
        Assert.All(granted, name => Assert.True(
            name.EndsWith(".Tests", StringComparison.Ordinal) || name.EndsWith("IntegrationTests", StringComparison.Ordinal),
            $"{name} is granted the Application layer's internals, so it could call ReadToDecide."));
    }

    // ---- 2. The read is reduced to decision values where it is made ----

    private const string Open = "open: the query leaves the statement unreduced";

    /// <summary>
    /// Each file holding a flagged read (rule 2), what each read is flagged for, and why its values still only decide or are
    /// shown under a rule of their own. A read is listed by its flag, not only counted, so a different kind of read in the
    /// same file (a named type where whole rows were listed) is not let through by the count alone.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (string[] Flags, string Reason)> FlaggedReadsAllowed =
        new Dictionary<string, (string[], string)>(StringComparer.Ordinal)
        {
            ["Release/Copies/IncidentReleaseBuilder.cs"] = (["named: new SnapshotFacts", "named: new SnapshotFacts"],
                "ReleaseDecideReads.SnapshotFacts: an arrest's or citation's name snapshot, held internally as the terms a release "
                + "copy redacts and the age it protects; never a field of the copy. Its callers are listed in Uses (Helpers)."),
            ["Warrants/WarrantPresenter.cs"] = (["named: new NameFacts"],
                "NameFacts holds decisions only: whether the subject is deceased, and the names of the NCIC fields missing (shown to "
                + "name readers only), never a value of the name record."),
            ["Reports/Public/MediaBlotter.cs"] = (["whole rows: ToList"],
                "Whole incidents, for IncidentPublicFacts: the flags that drop or reduce a row, and the number printed only on rows "
                + "of incidents the preparer already sees through WhereVisibleTo on the fact tables (D37)."),
            ["CourtOrderRegister/CourtOrderCandidateSearch.cs"] = ([Open, Open, Open],
                "Deleted names and the arrest and citation name snapshots, kept as queries and reduced in the next statement to ids "
                + "and a match profile (Snapshot) for the order's subject; nothing of them is shown."),
            ["Common/Scopes/RecordScopeCheck.cs"] = ([Open],
                "Non-deleted incidents as a subquery of the lookup of a case by its incident's number, which yields the case's id only."),
        };

    [Fact]
    public void Every_read_to_decide_is_reduced_to_decision_values_where_it_is_made_unless_listed()
    {
        var flagged = Sources()
            .Select(s => (s.Path, Flags: Reads(s.Code).Select(Flag).OfType<string>().ToList()))
            .Where(s => s.Flags.Count > 0)
            .ToDictionary(s => s.Path, s => s.Flags, StringComparer.Ordinal);

        var unexpected = flagged
            .Select(f => (f.Key, Extra: Except(f.Value, FlaggedReadsAllowed.TryGetValue(f.Key, out var allowed) ? allowed.Flags : [])))
            .Where(f => f.Extra.Count > 0)
            .Select(f => $"{f.Key} ({string.Join("; ", f.Extra)})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A ReadToDecide read decides and is never shown (roadmap 1.3, D36): reduce its rows in the statement that reads "
            + "them to ids, dates, flags or counts (an anonymous type, a tuple, a scalar, Any or Count), never to a named type, "
            + "the row itself, whole rows or a query handed on. Reduce it, read what is shown through WhereVisibleTo, or list "
            + "the read with why nothing it reads is shown: " + string.Join(", ", unexpected));

        var stale = FlaggedReadsAllowed
            .Select(a => (a.Key, Missing: Except(a.Value.Flags, flagged.TryGetValue(a.Key, out var found) ? found : [])))
            .Where(a => a.Missing.Count > 0)
            .Select(a => $"{a.Key} (listed but not found: {string.Join("; ", a.Missing)})")
            .ToList();
        Assert.True(stale.Count == 0, "Remove these allow-list flags: " + string.Join(", ", stale));
        Assert.All(FlaggedReadsAllowed, a => Assert.False(string.IsNullOrWhiteSpace(a.Value.Reason), $"{a.Key} is listed without a reason."));
    }

    /// <summary>The items of <paramref name="items"/> that <paramref name="minus"/> does not hold, counting repeats.</summary>
    private static List<string> Except(IEnumerable<string> items, IEnumerable<string> minus)
    {
        var left = minus.GroupBy(x => x, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var item in items)
        {
            if (left.TryGetValue(item, out var count) && count > 0)
                left[item] = count - 1;
            else
                result.Add(item);
        }

        return result;
    }

    // ---- 3. Every use is listed with what its values decide ----

    /// <summary>
    /// Every file that calls <c>ReadToDecide</c>, how many calls it holds, and what their values decide: what goes out, if
    /// anything, is a decision (a mark, a withheld cell, a count, a pseudonym), never a value read.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Calls, string Decides)> Uses =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            // Audit, access and scope.
            ["Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = (6,
                "A typed record number to its ids, a case's incident and assigned unit: which audit rows the reader sees or has withheld."),
            ["Common/Audit/RestrictedRecordAccessLog.cs"] = (6,
                "The restrictable record a request named, with its number, its case's unit or a copy's record, written into that "
                + "request's access row: the audit trail, never the requester, and only for subjects the request itself named."),
            ["Common/Extensions/RestrictedScopeExtensions.cs"] = (3, "Restricted records' owning units, for qualification at unit scope."),
            ["Common/Scopes/RecordScopeCheck.cs"] = (1, "A case found by its incident's number: the case's id only."),

            // Cases.
            ["Cases/CaseVisibility.cs"] = (2, "Whether a case's incident is deleted or hidden from the reader: the case is hidden or the work refused."),
            ["Cases/Filing/CaseFilingSupport.cs"] = (2,
                "Whether the filing's arrest still exists, and the incident's date for the charge in force: refusals, which name neither."),
            ["Cases/Filing/FilingPacketBuilder.cs"] = (1, "Whether the filing's arrest still exists: the packet is refused."),
            ["Cases/Queries/GetCaseFilings/GetCaseFilingsQuery.cs"] = (1, "Which named arrests exist but are hidden from the reader: their id and custody flag are blanked."),

            // Court orders (roadmap 1.20).
            ["CourtOrderRegister/CourtOrderCandidateSearch.cs"] = (32,
                "Every record an order may reach, past the clerk's reach (D8): numbers and dates go out only for records the clerk "
                + "may open, and only with name.read (CourtOrderQueries); the rest are counted."),
            ["CourtOrderRegister/CourtOrderQueries.cs"] = (5, "Which shown candidates are deleted: their dates are withheld (D30)."),

            // Prints and exports.
            ["Printing/Export/ExportListCommands.cs"] = (3,
                "A linked arrest's incident, a name's birth date, an incident's date: JUVENILE marks and withheld cells."),
            ["Printing/PrintPseudonyms.cs"] = (7,
                "Pseudonyms in force and the victims' names, births, phones and streets: the terms a print replaces, with the "
                + "pseudonym shown only on incidents the reader sees."),
            ["Printing/Reports/PrintCaseReportCommand.cs"] = (1, "A case found by its incident's number; the printed number comes from the case's own query."),
            ["Reports/Outputs/DailyActivityPseudonyms.cs"] = (4, "An arrestee's name and birth date, to tell a protected victim from a namesake: the pseudonym replaces the name."),
            ["Reports/Outputs/ExportJuveniles.cs"] = (6, "NIBRS ages, birth dates and victims' ages: the juvenile and child ids whose rows are withheld or marked."),

            // Protection orders and warrants.
            ["ProtectionOrders/ProtectionOrderPresenter.cs"] = (2,
                "Merge chains, for the one-person advisory, and the restrained person's birth date, for the juvenile mask."),
            ["ProtectionOrders/ProtectionOrderRules.cs"] = (1, "The restrained person's birth date: the juvenile flag and mask."),
            ["Warrants/Queries/WarrantQueries.cs"] = (2, "Deceased subjects leave the worklist; merged names widen a search that WhereVisibleTo then filters."),
            ["Warrants/WarrantPresenter.cs"] = (3, "Deceased, the names of missing NCIC fields (to name readers) and whether a service needs review."),
            ["Warrants/WarrantRules.cs"] = (2, "The subject's birth date (juvenile) and death date (an advisory)."),

            // Release (roadmap 1.19) and victim pseudonyms (1.27).
            ["Release/Copies/IncidentReleaseBuilder.cs"] = (12,
                "Ages, roles, pseudonyms and identifiers of everyone on the incident and its linked records: the juvenile refusal, "
                + "the protections and the redaction terms; only pseudonyms and withheld marks go into the copy."),
            ["Release/Pseudonyms/IncidentEntryVersions.cs"] = (1, "The incident's content version, against the form's: a conflict."),
            ["Release/Pseudonyms/ScreenPseudonyms.cs"] = (6, "Ids only (pseudonyms in force, merges, a name's incidents, linked arrests): where a pseudonym replaces a name."),
            ["Release/Pseudonyms/VictimPseudonymRequests.cs"] = (1, "The victim's true names and aliases: a pseudonym that would reveal them is refused."),
            ["Release/Requests/ReleaseRequestCommands.cs"] = (1, "Whether issued copies withheld under a ruling, and how much: the close is decided or refused."),
            ["Release/Requests/ReleaseRequestQueries.cs"] = (1, "Whether an issued copy withholds under an exception that needs a ruling: a warning."),

            // Public outputs.
            ["Reports/Public/MediaBlotter.cs"] = (5,
                "Linked incidents, arrest offenses and NIBRS ages: rows dropped, left out or reduced. The incident and arrest numbers "
                + "and the charge it prints are of records the preparer already sees through the fact tables (D37)."),
            ["Reports/Public/PublicPeriods.cs"] = (3, "Draft incidents and arrests in the period, openable or not: a reason and advice, never the record."),
            ["Reports/Public/PublicStatistics.cs"] = (7, "Id populations, child victims and juvenile arrest ages: counts and age buckets."),
        };

    /// <summary>
    /// The helpers in <c>Release/Copies/IncidentReleaseBuilder.cs</c> that read through <c>ReadToDecide</c> and hand their
    /// rows on as named types (<c>ReleaseDecideReads</c>' name and snapshot facts, <c>ReleaseProtections</c>' terms): a file
    /// that names one reads to decide through it, so it is listed in <see cref="Uses"/> whether or not it calls
    /// <c>ReadToDecide</c> itself.
    /// </summary>
    private static readonly Regex Helpers = new(@"\b(?:ReleaseDecideReads|ReleaseProtections)\b", RegexOptions.Compiled);

    [Fact]
    public void Every_file_that_reads_to_decide_is_listed_with_what_its_values_decide()
    {
        var found = Sources()
            .Select(s => (s.Path, Calls: Calls.Matches(s.Code).Count, Helper: Helpers.IsMatch(s.Code)))
            .Where(s => s.Calls > 0 || s.Helper)
            .ToDictionary(s => s.Path, s => s.Calls, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !Uses.TryGetValue(f.Key, out var listed) || f.Value > listed.Calls)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A new ReadToDecide use, direct or through ReleaseDecideReads or ReleaseProtections: read where its values go and "
            + "list the file with what they decide. They may decide what is withheld, marked, counted or refused; they are never "
            + "shown (roadmap 1.3, D36): " + string.Join(", ", unexpected));

        var stale = Uses
            .Where(u => !found.TryGetValue(u.Key, out var calls) || calls < u.Value.Calls)
            .Select(u => $"{u.Key} (listed {u.Value.Calls}, found {(found.TryGetValue(u.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these entries: " + string.Join(", ", stale));
        Assert.All(Uses, u => Assert.False(string.IsNullOrWhiteSpace(u.Value.Decides), $"{u.Key} is listed without a reason."));
    }

    [Fact]
    public void No_read_to_decide_is_written_inside_a_string_where_the_scans_cannot_see_it()
    {
        var hidden = RawSources()
            .Where(s => Literals.Matches(s.Text).Any(m => Calls.IsMatch(m.Value)))
            .Select(s => s.Path)
            .ToList();
        Assert.True(hidden.Count == 0,
            "A ReadToDecide read inside a string, such as an interpolation hole, is blanked with the string, so neither rule 2 "
            + "nor the census sees it. Read into a variable first: " + string.Join(", ", hidden));
    }

    // ---- The scan's own test: a rule that never fires proves nothing ----

    [Theory]
    [InlineData("var rows = await db.Names.AsNoTracking().ReadToDecide(access).Select(n => new NameDto(n.Id, n.LastOrBusinessName)).ToListAsync(ct);", "named")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => new NameRow { Id = n.Id }).ToListAsync(ct);", "named")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => new global::Modules.Records.Application.Rows.NameRow(n.Id)).ToListAsync(ct);", "named")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => new(n.Id, n.FirstName)).ToListAsync(ct);", "named")]
    [InlineData("var rows = (await db.Names.ReadToDecide(access).Select(n => new { n.Id, n.FirstName }).ToListAsync(ct)).Select(n => new NameDto(n.Id, n.FirstName)).ToList();", "named")]
    [InlineData("var rows = from c in db.Cases join i in db.Incidents.ReadToDecide(access) on c.IncidentId equals i.Id select new CaseRow(c.Id, i.RecordNumber);", "named")]
    [InlineData("var incidents = await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => ids.Contains(i.Id)).ToListAsync(ct);", "whole")]
    [InlineData("var name = await db.Names.ReadToDecide(access).FirstOrDefaultAsync(n => n.Id == id, ct);", "whole")]
    [InlineData("var byId = await db.Names.ReadToDecide(access).Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, ct);", "whole")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Where(n => ids.Select(x => x).Contains(n.Id)).ToListAsync(ct);", "whole")]
    [InlineData("var names = db.Names.AsNoTracking().ReadToDecide(access).Where(n => n.IsDeleted);", "open")]
    [InlineData("return db.Incidents.ReadToDecide(access);", "open")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => n).Include(n => n.Aliases).ToListAsync(ct);", "rows")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(ToRow).ToListAsync(ct);", "rows")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => NameRow.From(n)).ToListAsync(ct);", "rows")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => new { Row = n, n.Id }).ToListAsync(ct);", "rows")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select((n, i) => (n, i)).ToListAsync(ct);", "rows")]
    [InlineData("var byId = await db.Names.ReadToDecide(access).ToDictionaryAsync(n => n.Id, n => n, ct);", "rows")]
    [InlineData("var rows = (await db.Names.ReadToDecide(access).ToListAsync(ct)).Select(n => Map(n)).ToList();", "rows")]
    [InlineData("var rows = from n in db.Names.ReadToDecide(access) where n.IsDeleted select n;", "rows")]
    [InlineData("var rows = from c in db.Cases join i in db.Incidents.ReadToDecide(access) on c.IncidentId equals i.Id select new { c.Id, Incident = i };", "rows")]
    [InlineData("var rows = (await db.Names.ReadToDecide(access).ToListAsync(ct)).Where(n => n.Aliases.Any()).ToList();", "whole")]
    [InlineData("var rows = from c in db.Cases let names = db.Names.ReadToDecide(access) select new { c.Id, names };", "open")]
    [InlineData("Func<IQueryable<Name>, RecordAccess, IQueryable<Name>> read = AgencyScopeExtensions.ReadToDecide;", "open")]
    public void The_scan_flags_a_read_that_leaves_its_statement_as_more_than_decision_values(string code, string kind)
    {
        var flag = Assert.Single(Reads(Code(code)).Select(Flag).OfType<string>());
        Assert.StartsWith(kind, flag, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var ids = await db.Incidents.ReadToDecide(access).Where(i => i.IsDeleted).Select(i => i.Id).ToListAsync(ct);")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Where(n => ids.Contains(n.Id)).Select(n => new { n.Id, n.DateOfBirth }).ToListAsync(ct);")]
    [InlineData("var hidden = await db.Incidents.ReadToDecide(db.Access).AnyAsync(i => i.Id == id && i.IsDeleted, ct);")]
    [InlineData("var births = ids.Count == 0 ? new Dictionary<Guid, DateTime?>() : await db.Names.ReadToDecide(access).Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.DateOfBirth, ct);")]
    [InlineData("var occurred = await db.Incidents.ReadToDecide(access).Where(i => i.Id == id).Select(i => i.OccurredOn).FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException(\"Cannot (read); it.\");")]
    [InlineData("var cases = from c in db.Cases join i in db.Incidents.ReadToDecide(access) on c.IncidentId equals i.Id select new { c.Id, i.RecordNumber };")]
    [InlineData("var units = await db.Arrests.ReadToDecide(access).Where(a => ids.Contains(a.Id)).Select(a => (a.Id, a.OwningUnitId)).ToListAsync(ct);")]
    [InlineData("var counted = db.Incidents.ReadToDecide(access).Where(i => !i.IsDeleted).Select(i => i.Id);")]
    [InlineData("// var rows = await db.Names.ReadToDecide(access).Select(n => new NameDto(n.Id)).ToListAsync(ct);")]
    [InlineData("var text = \"db.Names.ReadToDecide(access).ToListAsync()\";")]
    [InlineData("var rows = (await db.Names.ReadToDecide(access).Select(n => new { n.Id, n.DateOfBirth }).ToListAsync(ct)).Select(n => (n.Id, Born: n.DateOfBirth)).ToList();")]
    [InlineData("var ids = await db.Incidents.ReadToDecide(access).Where(i => i.OccurredOn < new DateTime(2000, 1, 1)).Select(i => i.Id).ToListAsync(ct);")]
    [InlineData("if (cached) { row = new NameRow(1); } var ids = await db.Names.ReadToDecide(access).Select(n => n.Id).ToListAsync(ct);")]
    [InlineData("var into = await db.Names.ReadToDecide(access).Select(n => n.MergedIntoNameId!.Value).ToListAsync(ct);")]
    [InlineData("var units = from i in db.Incidents.ReadToDecide(access) group i by i.OwningUnitId into g select new { g.Key, Count = g.Count() };")]
    public void The_scan_passes_a_read_reduced_to_decision_values(string code) =>
        Assert.Empty(Reads(Code(code)).Select(Flag).OfType<string>());

    [Fact]
    public void A_read_counts_once_and_a_definition_or_comment_not_at_all()
    {
        Assert.Equal(3, Calls.Matches(Code("""
            public static IQueryable<Name> ReadToDecide(this IQueryable<Name> query, RecordAccess access) => query;
            /// Use <see cref="ReadToDecide(IQueryable{Name}, RecordAccess)"/> for a check.
            var a = await db.Names.ReadToDecide(access).AnyAsync(ct); // and not db.Names.ReadToDecide(x) here
            var b = await db.Incidents
                .ReadToDecide(access).CountAsync(ct);
            Func<IQueryable<Name>, RecordAccess, IQueryable<Name>> c = AgencyScopeExtensions.ReadToDecide;
            """)).Count);
    }

    [Fact]
    public void A_read_inside_a_string_is_found_however_the_string_is_written()
    {
        string[] hidden =
        [
            """var s = $"{db.Names.ReadToDecide(access).First().LastOrBusinessName}";""",
            """var s = $"{db.Names.ReadToDecide(access).Where(n => n.NameType == "Person").First().LastOrBusinessName}";""",
            """var s = $@"{db.Names.ReadToDecide(access).First().LastOrBusinessName}";""",
            "var s = $\"\"\"\n    {db.Names.ReadToDecide(access).First().LastOrBusinessName}\n    \"\"\";",
        ];
        Assert.All(hidden, source => Assert.Contains(Literals.Matches(source), m => Calls.IsMatch(m.Value)));
        Assert.DoesNotContain(
            Literals.Matches("""var n = await db.Names.ReadToDecide(access).CountAsync(ct); var s = $"{n} names";"""),
            m => Calls.IsMatch(m.Value));
    }

    // ---- The scan ----

    /// <summary>A read: a call of <c>ReadToDecide</c> or a reference to it as a method group.</summary>
    private static readonly Regex Calls = new(@"\.\s*ReadToDecide\b", RegexOptions.Compiled);

    /// <summary>A named type built: <c>new T(</c>, <c>new T {</c>, <c>new T&lt;U&gt;(</c>, <c>new global::N.T(</c> or target-typed <c>new(</c>.</summary>
    private static readonly Regex NamedNew = new(@"\bnew\s*(?<type>(?:global::)?[A-Z][\w.]*)?\s*(<[^;{}()]*?>)?\s*(?<open>[({])", RegexOptions.Compiled);

    /// <summary>Named types a read's statement may build (exceptions too, by their suffix): collections, and values that hold no row.</summary>
    private static readonly HashSet<string> Unnamed = new(StringComparer.Ordinal)
    {
        "Dictionary", "HashSet", "List", "SortedSet", "SortedDictionary", "Queue", "Stack",
        "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "Guid",
    };

    /// <summary>Calls that reduce rows to one value whatever their selector.</summary>
    private static readonly HashSet<string> Aggregates = new(StringComparer.Ordinal)
    {
        "Any", "All", "Count", "LongCount", "Sum", "Min", "Max", "Average", "Contains",
    };

    private static readonly HashSet<string> Materializers = new(StringComparer.Ordinal)
    {
        "ToList", "ToArray", "ToHashSet", "ToDictionary", "ToLookup", "First", "FirstOrDefault", "Single", "SingleOrDefault",
        "Last", "LastOrDefault", "ElementAt", "ElementAtOrDefault", "AsEnumerable", "AsAsyncEnumerable", "Load",
    };

    /// <summary>Why the read leaves its statement as more than decision values; null when it does not.</summary>
    private static string? Flag((string Statement, int At) read)
    {
        foreach (Match m in NamedNew.Matches(read.Statement))
        {
            var type = m.Groups["type"];
            if (!type.Success)
            {
                if (m.Groups["open"].Value == "(")
                    return "named: a target-typed new(...)";
                continue; // an anonymous type
            }

            var name = type.Value.Split('.')[^1];
            if (!Unnamed.Contains(name) && !name.EndsWith("Exception", StringComparison.Ordinal))
                return $"named: new {type.Value}";
        }

        var chain = Chain(read.Statement, read.At).ToList();
        if (chain.Any(c => Aggregates.Contains(c.Method)))
            return null;

        // A selector reduces the rows unless it hands on the row itself.
        var rangeVariable = RangeVariable(read.Statement, read.At);
        var reduced = false;
        foreach (var (method, open) in chain)
        {
            // Select's selector, or ToDictionary's value selector (its second lambda); with one lambda it keeps whole rows.
            var selector = method switch
            {
                "Select" => Arguments(read.Statement, open).FirstOrDefault(),
                "ToDictionary" => Arguments(read.Statement, open).Where(a => TopLevelArrow(a) >= 0).ElementAtOrDefault(1),
                _ => null,
            };
            var kept = selector is not null ? KeepsRows(method, selector)
                : method == "select" && rangeVariable is not null ? SelectKeepsRows(read.Statement, read.At, open, rangeVariable)
                : null;
            if (kept is not null)
                return kept;
            reduced |= selector is not null || (method == "select" && rangeVariable is not null);
        }

        if (reduced)
            return null;
        return chain.FirstOrDefault(c => Materializers.Contains(c.Method)) is { Method: not null } whole
            ? $"whole rows: {whole.Method}"
            : Open;
    }

    /// <summary>
    /// Whether a selector hands on the row itself rather than values of it: a method group or selector variable
    /// (<c>Select(ToRow)</c>), or a lambda whose body names its row bare (<c>n =&gt; n</c>, <c>Row.From(n)</c>,
    /// <c>new { Row = n }</c>, <c>(n, n.Id)</c>). A member of the row (<c>n.Id</c>) is a value: what a member holds is not
    /// typed here, which is where the scan's reach ends.
    /// </summary>
    private static string? KeepsRows(string method, string selector)
    {
        var arrow = TopLevelArrow(selector);
        if (arrow < 0)
            return $"rows kept: {method}({selector.Trim()})";
        var parameter = selector[..arrow].Trim().Trim('(', ')').Split(',')[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries) is [.., var last] ? last : string.Empty;
        return parameter.Length > 0 && parameter != "_" && NamesBare(selector[(arrow + 2)..], parameter)
            ? $"rows kept: {method} hands on {parameter} itself"
            : null;
    }

    /// <summary>Query syntax: whether the <c>select</c> that ends the read's query names its range variable bare.</summary>
    private static string? SelectKeepsRows(string statement, int at, int open, string rangeVariable)
    {
        // "group i by ... into g select ..." and "... into g" select from g.
        var into = Regex.Matches(statement[at..open], @"\binto\s+(?<v>[A-Za-z_]\w*)");
        var variable = into.Count > 0 ? into[^1].Groups["v"].Value : rangeVariable;
        var end = statement.IndexOf(" into ", open, StringComparison.Ordinal);
        var expression = end < 0 ? statement[open..] : statement[open..end];
        return NamesBare(expression, variable) ? $"rows kept: select hands on {variable} itself" : null;
    }

    /// <summary>Whether <paramref name="variable"/> appears in <paramref name="code"/> other than as <c>variable.Member</c>.</summary>
    private static bool NamesBare(string code, string variable) =>
        Regex.IsMatch(code, $@"(?<![\w.@]){Regex.Escape(variable)}\b(?!\s*[?!]?\s*\.)");

    /// <summary>
    /// The range variable a query takes from the read (<c>from n in db.Names.ReadToDecide(a)</c>, <c>join i in ...</c>),
    /// or null when the read is not a query's source (a subquery in a clause, a <c>let</c>).
    /// </summary>
    private static string? RangeVariable(string statement, int at)
    {
        var sources = Regex.Matches(statement[..at], @"\b(?:from|join)\s+(?:[\w.<>?\[\]]+\s+)?(?<v>[A-Za-z_]\w*)\s+in\b");
        if (sources.Count == 0)
            return null;
        var source = sources[^1];
        var between = statement[(source.Index + source.Length)..at];
        return Regex.IsMatch(between, @"\b(?:from|join|where|select|let|on|equals|orderby|group|into)\b")
            ? null
            : source.Groups["v"].Value;
    }

    /// <summary>
    /// The calls chained on the read, from <paramref name="at"/> on, at its own level: not inside a lambda's arguments, and
    /// once a parenthesis around the read closes, at the level outside it. <c>Async</c> is taken off; query syntax's
    /// <c>select</c> is "select". For each, where its arguments (or the select's expression) begin.
    /// </summary>
    private static IEnumerable<(string Method, int Open)> Chain(string statement, int at)
    {
        var depth = 0;
        var level = 0;
        for (var i = at; i < statement.Length; i++)
        {
            var c = statement[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') level = Math.Min(level, --depth);
            else if (depth == level && c == '.' && Identifier(statement, i + 1) is { Length: > 0 } method)
            {
                var open = i + 1 + method.Length;
                while (open < statement.Length && char.IsWhiteSpace(statement[open])) open++;
                if (open < statement.Length && statement[open] is '(' or '<')
                    yield return (method.EndsWith("Async", StringComparison.Ordinal) ? method[..^5] : method, open);
            }
            else if (depth == level && c == 's' && (i == 0 || !IsIdentifierChar(statement[i - 1]))
                     && Identifier(statement, i) == "select")
            {
                yield return ("select", i + "select".Length);
            }
        }
    }

    /// <summary>The top-level arguments of the argument list that opens at or after <paramref name="open"/>.</summary>
    private static List<string> Arguments(string statement, int open)
    {
        var arguments = new List<string>();
        var paren = statement.IndexOf('(', open);
        if (paren < 0)
            return arguments;
        for (int i = paren + 1, from = paren + 1, depth = 0; i < statement.Length; i++)
        {
            var c = statement[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']' && --depth < 0)
            {
                arguments.Add(statement[from..i]);
                break;
            }
            else if (c == ',' && depth == 0)
            {
                arguments.Add(statement[from..i]);
                from = i + 1;
            }
        }

        return arguments;
    }

    /// <summary>Where the lambda arrow of <paramref name="argument"/> is, or -1 when it is not a lambda.</summary>
    private static int TopLevelArrow(string argument)
    {
        for (int i = 0, depth = 0; i < argument.Length - 1; i++)
        {
            var c = argument[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') depth--;
            else if (depth == 0 && c == '=' && argument[i + 1] == '>') return i;
        }

        return -1;
    }

    private static string Identifier(string text, int at)
    {
        var end = at;
        while (end < text.Length && IsIdentifierChar(text[end])) end++;
        return text[at..end];
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>
    /// Each read: the statement or argument around a <c>.ReadToDecide</c> (back to the previous <c>;</c>, <c>,</c>,
    /// <c>=&gt;</c>, opening bracket or closed block, on to the next <c>;</c>, <c>,</c> or closing bracket, at its depth),
    /// carried past a parenthesised expression, and where in it the read is.
    /// </summary>
    private static IEnumerable<(string Statement, int At)> Reads(string code)
    {
        foreach (Match match in Calls.Matches(code))
        {
            var (start, end) = Around(code, match.Index, match.Index + match.Length);
            // "(await db.X.ReadToDecide(a)...ToListAsync()).ToDictionary(...)" goes on after the parentheses.
            while (start >= 0 && code[start] == '(' && end < code.Length && code[end] == ')' && IsGrouping(code, start))
                (start, end) = Around(code, start, end + 1);
            yield return (code[(start + 1)..end], match.Index - start - 1);
        }
    }

    private static (int Start, int End) Around(string code, int from, int to)
    {
        var end = to;
        for (var depth = 0; end < code.Length; end++)
        {
            var c = code[end];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']' && --depth < 0) break;
            else if (c is ';' or ',' && depth == 0) break;
        }

        var start = from - 1;
        for (var depth = 0; start >= 0; start--)
        {
            var c = code[start];
            if (c == '}' && depth == 0) break; // the block before the statement
            if (c is ')' or '}' or ']') depth++;
            else if (c is '(' or '{' or '[' && --depth < 0) break;
            else if (c is ';' or ',' && depth == 0) break;
            else if (c == '>' && depth == 0 && start > 0 && code[start - 1] == '=') break; // an expression-bodied member or lambda
        }

        return (start, end);
    }

    /// <summary>Whether the parenthesis at <paramref name="open"/> groups an expression, rather than opening a call's or a keyword's.</summary>
    private static bool IsGrouping(string code, int open)
    {
        var before = open - 1;
        while (before >= 0 && char.IsWhiteSpace(code[before])) before--;
        if (before < 0)
            return true;
        var c = code[before];
        if (c == '>')
            return before > 0 && code[before - 1] == '=';
        if (!IsIdentifierChar(c))
            return c is not (')' or ']');
        var word = before;
        while (word > 0 && IsIdentifierChar(code[word - 1])) word--;
        return code[word..(before + 1)] is "return" or "in" or "await";
    }

    // ---- The sources ----

    private static string ApplicationRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Repository root not found."), "Modules.Records.Application");
    }

    /// <summary>The Application layer's source files as written; the extension class that defines the reads is left out.</summary>
    private static IEnumerable<(string Path, string Text)> RawSources()
    {
        var root = ApplicationRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal)
                || relative == "Common/Extensions/AgencyScopeExtensions.cs")
                continue;
            yield return (relative, File.ReadAllText(file));
        }
    }

    /// <summary>The same files with comments and literals blanked.</summary>
    private static IEnumerable<(string Path, string Code)> Sources() => RawSources().Select(s => (s.Path, Code(s.Text)));

    /// <summary>
    /// Literals first (a <c>//</c> in a URL is not a comment), each kept as an empty one; then comments. A literal's
    /// brackets and semicolons would otherwise move a statement's edges.
    /// </summary>
    private static readonly Regex Literals = new(
        @"""""""[\s\S]*?""""""" // raw
        + @"|@""(?:""""|[^""])*""|\$@""(?:""""|[^""])*""|@\$""(?:""""|[^""])*""" // verbatim
        + @"|""(?:\\.|[^""\\\n])*""" // regular and interpolated
        + @"|'(?:\\.|[^'\\\n])'", // char
        RegexOptions.Compiled);

    private static readonly Regex Comments = new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Code(string source) =>
        Comments.Replace(Literals.Replace(source, m => m.Value[0] == '\'' ? "' '" : "\"\""), string.Empty);
}

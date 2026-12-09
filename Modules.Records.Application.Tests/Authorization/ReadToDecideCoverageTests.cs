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
/// <c>ToDictionary</c> with a value selector). The statement is flagged when it builds a named type (collections and
/// exceptions aside), when it materializes whole rows without a projection, or when it hands the query on unreduced
/// (stores it or returns it), since the rows could then be selected into anything elsewhere. An anonymous type cannot
/// cross a method's signature, so a value it holds reaches a DTO only by a copy that a reviewer of that method sees.</item>
/// <item><b>A file.</b> A CSV, PDF, print, release copy or public output. These are written from named row types in the
/// Application layer, so rule 2 covers the read itself. What a single statement cannot show is the copy made later from an
/// anonymous projection, so rule 3 is a census: every file that calls <c>ReadToDecide</c> is listed with how many calls it
/// holds and what their values decide. A new use, or one more in a listed file, fails until a reviewer reads it and
/// lists it.</item>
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
/// char literals are blanked first.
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

    /// <summary>
    /// Each file holding a flagged read (rule 2), how many, and why its values still only decide or are shown under a rule
    /// of their own.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Count, string Reason)> FlaggedReadsAllowed =
        new Dictionary<string, (int, string)>(StringComparer.Ordinal)
        {
            ["Release/Copies/IncidentReleaseBuilder.cs"] = (2,
                "ReleaseDecideReads.SnapshotFacts: an arrest's or citation's name snapshot, held internally as the terms a release "
                + "copy redacts and the age it protects; never a field of the copy."),
            ["Warrants/WarrantPresenter.cs"] = (1,
                "NameFacts holds decisions only: whether the subject is deceased, and the names of the NCIC fields missing (shown to "
                + "name readers only), never a value of the name record."),
            ["Reports/Public/MediaBlotter.cs"] = (1,
                "Whole incidents, for IncidentPublicFacts: the flags that drop or reduce a row, and the number printed only on rows "
                + "of incidents the preparer already sees through WhereVisibleTo on the fact tables (D37)."),
            ["CourtOrderRegister/CourtOrderCandidateSearch.cs"] = (3,
                "Deleted names and the arrest and citation name snapshots, kept as queries and reduced in the next statement to ids "
                + "and a match profile (Snapshot) for the order's subject; nothing of them is shown."),
            ["Common/Scopes/RecordScopeCheck.cs"] = (1,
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
            .Where(f => !FlaggedReadsAllowed.TryGetValue(f.Key, out var allowed) || f.Value.Count > allowed.Count)
            .Select(f => $"{f.Key} ({f.Value.Count}: {string.Join("; ", f.Value)})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A ReadToDecide read decides and is never shown (roadmap 1.3, D36): reduce its rows in the statement that reads "
            + "them to ids, dates, flags or counts (an anonymous type, a tuple, a scalar, Any or Count), never to a named type, "
            + "whole rows or a query handed on. Reduce it, read what is shown through WhereVisibleTo, or list the file with why "
            + "nothing it reads is shown: " + string.Join(", ", unexpected));

        var stale = FlaggedReadsAllowed
            .Where(a => !flagged.TryGetValue(a.Key, out var found) || found.Count < a.Value.Count)
            .Select(a => $"{a.Key} (listed {a.Value.Count}, found {(flagged.TryGetValue(a.Key, out var f) ? f.Count : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these allow-list entries: " + string.Join(", ", stale));
        Assert.All(FlaggedReadsAllowed, a => Assert.False(string.IsNullOrWhiteSpace(a.Value.Reason), $"{a.Key} is listed without a reason."));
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

    [Fact]
    public void Every_file_that_reads_to_decide_is_listed_with_what_its_values_decide()
    {
        var found = Sources()
            .Select(s => (s.Path, Calls: Calls.Matches(s.Code).Count))
            .Where(s => s.Calls > 0)
            .ToDictionary(s => s.Path, s => s.Calls, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !Uses.TryGetValue(f.Key, out var listed) || f.Value > listed.Calls)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A new ReadToDecide use: read where its values go and list the file with what they decide. They may decide what is "
            + "withheld, marked, counted or refused; they are never shown (roadmap 1.3, D36): " + string.Join(", ", unexpected));

        var stale = Uses
            .Where(u => !found.TryGetValue(u.Key, out var calls) || calls < u.Value.Calls)
            .Select(u => $"{u.Key} (listed {u.Value.Calls}, found {(found.TryGetValue(u.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these entries: " + string.Join(", ", stale));
        Assert.All(Uses, u => Assert.False(string.IsNullOrWhiteSpace(u.Value.Decides), $"{u.Key} is listed without a reason."));
    }

    // ---- The scan's own test: a rule that never fires proves nothing ----

    [Theory]
    [InlineData("var rows = await db.Names.AsNoTracking().ReadToDecide(access).Select(n => new NameDto(n.Id, n.LastOrBusinessName)).ToListAsync(ct);", "named")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => new NameRow { Id = n.Id }).ToListAsync(ct);", "named")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => new(n.Id, n.FirstName)).ToListAsync(ct);", "named")]
    [InlineData("var rows = (await db.Names.ReadToDecide(access).Select(n => new { n.Id, n.FirstName }).ToListAsync(ct)).Select(n => new NameDto(n.Id, n.FirstName)).ToList();", "named")]
    [InlineData("var rows = from c in db.Cases join i in db.Incidents.ReadToDecide(access) on c.IncidentId equals i.Id select new CaseRow(c.Id, i.RecordNumber);", "named")]
    [InlineData("var incidents = await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => ids.Contains(i.Id)).ToListAsync(ct);", "whole")]
    [InlineData("var name = await db.Names.ReadToDecide(access).FirstOrDefaultAsync(n => n.Id == id, ct);", "whole")]
    [InlineData("var byId = await db.Names.ReadToDecide(access).Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, ct);", "whole")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Where(n => ids.Select(x => x).Contains(n.Id)).ToListAsync(ct);", "whole")]
    [InlineData("var names = db.Names.AsNoTracking().ReadToDecide(access).Where(n => n.IsDeleted);", "open")]
    [InlineData("return db.Incidents.ReadToDecide(access);", "open")]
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
    public void The_scan_passes_a_read_reduced_to_decision_values(string code) =>
        Assert.Empty(Reads(Code(code)).Select(Flag).OfType<string>());

    [Fact]
    public void A_read_counts_once_and_a_definition_or_comment_not_at_all()
    {
        Assert.Equal(2, Calls.Matches(Code("""
            public static IQueryable<Name> ReadToDecide(this IQueryable<Name> query, RecordAccess access) => query;
            /// Use <see cref="ReadToDecide(IQueryable{Name}, RecordAccess)"/> for a check.
            var a = await db.Names.ReadToDecide(access).AnyAsync(ct); // and not db.Names.ReadToDecide(x) here
            var b = await db.Incidents
                .ReadToDecide(access).CountAsync(ct);
            """)).Count);
    }

    // ---- The scan ----

    private static readonly Regex Calls = new(@"\.\s*ReadToDecide\s*\(", RegexOptions.Compiled);

    private static readonly Regex Use = new(@"\.\s*ReadToDecide\b", RegexOptions.Compiled);

    /// <summary>A named type built: <c>new T(</c>, <c>new T {</c>, <c>new T&lt;U&gt;(</c> or target-typed <c>new(</c>.</summary>
    private static readonly Regex NamedNew = new(@"\bnew\s*(?<type>[A-Z][\w.]*)?\s*(<[^;{}()]*?>)?\s*(?<open>[({])", RegexOptions.Compiled);

    private static readonly HashSet<string> Collections = new(StringComparer.Ordinal)
    {
        "Dictionary", "HashSet", "List", "SortedSet", "SortedDictionary", "Queue", "Stack",
    };

    private static readonly HashSet<string> Reducers = new(StringComparer.Ordinal)
    {
        "Select", "Any", "All", "Count", "LongCount", "Sum", "Min", "Max", "Average", "Contains",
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
            if (!Collections.Contains(name) && !name.EndsWith("Exception", StringComparison.Ordinal))
                return $"named: new {type.Value}";
        }

        var chain = Chain(read.Statement, read.At).ToList();
        if (chain.Any(c => Reducers.Contains(c.Method) || c.Method == "select" || (c.Method == "ToDictionary" && c.Lambdas >= 2)))
            return null;
        return chain.FirstOrDefault(c => Materializers.Contains(c.Method)) is { Method: not null } whole
            ? $"whole rows: {whole.Method}"
            : "open: the query leaves the statement unreduced";
    }

    /// <summary>
    /// The calls chained on the read, from <paramref name="at"/> on, at its own level (not inside a lambda's arguments),
    /// with <c>Async</c> taken off; query syntax's <c>select</c> as "select". For each, how many lambdas its arguments hold.
    /// </summary>
    private static IEnumerable<(string Method, int Lambdas)> Chain(string statement, int at)
    {
        var depth = 0;
        for (var i = at; i < statement.Length; i++)
        {
            var c = statement[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') depth--;
            else if (depth <= 0 && c == '.' && Identifier(statement, i + 1) is { Length: > 0 } method)
            {
                var open = i + 1 + method.Length;
                while (open < statement.Length && char.IsWhiteSpace(statement[open])) open++;
                if (open < statement.Length && statement[open] is '(' or '<')
                    yield return (method.EndsWith("Async", StringComparison.Ordinal) ? method[..^5] : method, LambdasAt(statement, open));
            }
            else if (depth <= 0 && c == 's' && (i == 0 || !IsIdentifierChar(statement[i - 1]))
                     && Identifier(statement, i) == "select")
            {
                yield return ("select", 0);
            }
        }
    }

    /// <summary>The lambdas at the top level of the argument list that opens at or after <paramref name="open"/>.</summary>
    private static int LambdasAt(string statement, int open)
    {
        var paren = statement.IndexOf('(', open);
        if (paren < 0)
            return 0;
        var lambdas = 0;
        for (int i = paren + 1, depth = 0; i < statement.Length - 1; i++)
        {
            var c = statement[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']' && --depth < 0) break;
            else if (depth == 0 && c == '=' && statement[i + 1] == '>') lambdas++;
        }

        return lambdas;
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
    /// <c>=&gt;</c> or opening bracket, on to the next <c>;</c>, <c>,</c> or closing bracket, at its depth), carried past a
    /// parenthesised expression, and where in it the read is.
    /// </summary>
    private static IEnumerable<(string Statement, int At)> Reads(string code)
    {
        foreach (Match match in Use.Matches(code))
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

    /// <summary>The Application layer's source files, with comments and literals blanked; the extension class that defines the reads is left out.</summary>
    private static IEnumerable<(string Path, string Code)> Sources()
    {
        var root = ApplicationRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal)
                || relative == "Common/Extensions/AgencyScopeExtensions.cs")
                continue;
            yield return (relative, Code(File.ReadAllText(file)));
        }
    }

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

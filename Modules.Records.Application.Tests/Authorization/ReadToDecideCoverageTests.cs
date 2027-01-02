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
/// <c>ToDictionary</c> with a value selector). A flag, count or total (<c>Any</c>, <c>Count</c>, <c>Sum</c>, ...) passes
/// whatever is built around it. Otherwise the read is flagged when its statement, or a <c>new T(...)</c>,
/// <c>new T { ... }</c> or <c>with { ... }</c> around it out to its block, builds a named type (collections, exceptions
/// and date, time and id values aside); when a selector hands on the row itself rather than values of it (<c>n =&gt; n</c>,
/// a method group, the row named bare as in <c>Row.From(n)</c> or <c>new { Row = n }</c>, or a call on it that hands rows
/// on, as in <c>g =&gt; g.First()</c> or <c>n =&gt; n.ToDto()</c>; in query syntax also through <c>into</c>,
/// <c>from ... in</c> and <c>let</c>); when it materializes whole rows without a projection; or when it hands the query
/// on unreduced (stores it or returns it), since the rows could then be selected into anything elsewhere. A query's
/// clauses (<c>where ids.Contains(...)</c>) reduce nothing: only its <c>select</c> does. An anonymous type cannot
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
/// statement around a <c>ReadToDecide</c> (dotted, bare after <c>using static</c>, or a method group), and it goes on past
/// a parenthesised <c>(await ...)</c>. Comments, string and char literals are blanked first, so a read written inside a
/// string (an interpolation hole) would vanish with it: none may be. What a member of a row holds (<c>n.Snapshot</c>) and
/// what a factory builds from values (<c>NameDto.Create(n.Id)</c>) are not typed here, which is where the scan's reach
/// ends; the census is the backstop.
/// </para>
/// </remarks>
public sealed class ReadToDecideCoverageTests
{
    // ---- 1. A page cannot call it ----

    [Fact]
    public void Only_the_Application_layer_can_call_ReadToDecide()
    {
        // Every ReadToDecide in the layer, wherever it is declared, not only the extension class's.
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var reads = typeof(AgencyScopeExtensions).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(all))
            .Where(m => m.Name == "ReadToDecide")
            .ToList();
        Assert.Contains(reads, m => m.DeclaringType == typeof(AgencyScopeExtensions));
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
            ["CourtOrderRegister/CourtOrderVictimNames.cs"] = (["whole rows: ToList"],
                "Whole field contacts, with their lines and what is typed on them, to tell whether one would name a victim: a yes or no on each, never shown."),
            ["Release/Copies/IncidentReleaseBuilder.cs"] = (["named: new SnapshotFacts", "named: new SnapshotFacts"],
                "ReleaseDecideReads.SnapshotFacts: an arrest's or citation's name snapshot, held internally as the terms a release "
                + "copy redacts and the age it protects; never a field of the copy. Its callers are listed in Uses (Helpers)."),
            ["Warrants/WarrantPresenter.cs"] = (["named: new NameFacts"],
                "NameFacts holds decisions only: whether the subject is deceased, and the names of the NCIC fields missing (shown to "
                + "name readers only), never a value of the name record."),
            ["Reports/Public/MediaBlotter.cs"] = (["whole rows: ToList"],
                "Whole incidents, for IncidentPublicFacts: the flags that drop or reduce a row, and the number printed only on rows "
                + "of incidents the preparer already sees through WhereVisibleTo on the fact tables (D37)."),
            ["Names/Profile/ClosedNameDetails.cs"] = ([Open],
                "The jurisdiction's names as a query, reduced in the same method to the ids of the detail rows learned from a report closed to "
                + "the reader, which the search and the matcher then leave out (roadmap 1.20; 3.3 D18); nothing of them is shown."),
            ["CourtOrderRegister/CourtOrderCandidateSearch.cs"] = ([Open, Open, Open, "whole rows: ToList", "whole rows: ToList"],
                "Deleted names and the arrest and citation name snapshots, kept as queries and reduced in the next statement to ids "
                + "and a match profile (Snapshot) for the order's subject; nothing of them is shown. And the reports whose crime data names the "
                + "person, reduced in the join's own result (SelectMany) to the report's id and the name's."),
            ["Release/Pseudonyms/EarlierDetails.cs"] = (["whole rows: ToList", "whole rows: ToList", "whole rows: ToList"],
                "The detail rows of a protected person's records, reduced in the join's own result (SelectMany) to the row's id, the record's and the one value that is "
                + "looked for in texts (roadmap 1.29, D17); nothing of them is shown."),
            ["Release/Pseudonyms/ScreenPseudonyms.NameSearch.cs"] = ([Open, Open, Open],
                "The agency's pseudonyms in force and incident involvements, kept as queries (the pseudonyms narrowed to the incidents a "
                + "holder's grant does not cover) and reduced in VictimNamesAsync's statement to name ids, and in "
                + "PseudonymsProtectingAsync's to pseudonym, incident and name ids (roadmap 1.8, D12 b); nothing of them is shown."),
            ["Release/Pseudonyms/ScreenPseudonyms.cs"] = (["whole rows: ToList", "whole rows: ToList"],
                "The field contacts linked to an incident whose pseudonyms changed, or to an arrest or a citation on it, and the warrants that go with either or with its case, "
                + "tracked so that their versions move with it (roadmap 1.17 PR 4b and 1.16): a form loaded before is then out of date. Only the version is written, and nothing "
                + "of them is shown."),
            ["Warrants/WarrantPseudonyms.cs"] = (["whole rows: ToList"],
                "The warrants that go with an arrest or a citation that leaves an incident with pseudonyms (roadmap 1.16 and 1.27): whether one keeps something from the caller "
                + "refuses the save, which says at most that there is one, and otherwise only their versions are written."),
            ["ProtectionOrders/ProtectionOrderPseudonyms.cs"] = (["whole rows: ToList"],
                "As the warrants above, the protection orders that go with an arrest that leaves such an incident (roadmap 1.18 and 1.27)."),
            ["Common/Locks/GetLockTakeoverNotice/GetLockTakeoverNoticeHandler.cs"] = (["whole rows: FirstOrDefault", "whole rows: FirstOrDefault"],
                "The warrant or the protection order whose lock was taken from the caller: whom it names and which records it goes with decide what is replaced in the reason "
                + "they are told (roadmap 1.27); nothing of it is shown."),
            ["FieldContacts/FieldContactPseudonyms.cs"] = (["whole rows: ToList"],
                "The field contacts linked to an arrest or a citation that leaves an incident with pseudonyms (the owner's rulings of 23 and 24 December 2026, 1.17): "
                + "whether one keeps something from the caller refuses the save, which says at most that there is one, and otherwise only their versions are written."),
            ["Printing/VictimVehicles.cs"] = (["whole rows: ToList", Open],
                "Reduced in the join's own result to a name's id and a vehicle's; and the pseudonyms in "
                + "force, kept as a query that VictimOnAsync reduces to Any and to a report's id and a name's: which vehicles lead back "
                + "to a victim with a pseudonym (the owner's ruling of 23 December 2026, 1.17); nothing of them is shown."),
            ["Common/Scopes/RecordScopeCheck.cs"] = ([Open],
                "Non-deleted incidents as a subquery of the lookup of a case by its incident's number, which yields the case's id only."),
            ["FieldContacts/StopRecords.cs"] = (["whole rows: FirstOrDefault", "whole rows: FirstOrDefault", Open],
                "The citation or arrest a stop is tied to, tracked so that two users at once cannot record two stops for it: only its "
                + "concurrency token is written. And the agency's stops as a query, reduced by its callers to the ids of the citations and "
                + "arrests with stop data, or to Any (roadmap 1.17 PR 5); nothing of them is shown."),
            ["Evidence/Holds/EvidenceHoldFacts.cs"] = ([Open, Open, Open, Open, Open, Open, Open, Open, Open],
                "The records that hold evidence (roadmap 1.11, D11), kept as queries and reduced in Derived's union to property item and "
                + "record ids with a hold's code, or to Any; which of those ids a reader is told is EvidenceHoldViews' (D24)."),
            ["Evidence/Holds/EvidenceEligibility.cs"] = ([Open, Open, Open, Open],
                "The reports, conclusions and arrests that end an item's days (roadmap 1.11, D12), kept as queries and reduced to property item "
                + "ids with a report's id and its end, or to Any; the day goes out only where the reports the reader sees give the same one (D24)."),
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
            ["Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = (9,
                "A typed record number to its ids, a case's incident and assigned unit (a case's own or a case file's, roadmap 1.8 D34): "
                + "which audit rows the reader sees or has withheld. And the cases of sealed records, whose rows a filter by record leaves out for "
                + "whoever is no custodian (roadmap 1.20; 3.3 D25)."),
            ["Names/Profile/ClosedNameDetails.cs"] = (1,
                "The names whose details were learned from a report closed to the reader: which of those details no search or duplicate check "
                + "uses for them (roadmap 1.20; 3.3 D18)."),
            ["Arrests/Affidavits/AffidavitDocument.cs"] = (2,
                "Whether the arrest's incident was deleted, so that an affidavit counts it as none for every printer (the missing line then says what it says of an arrest with none), and which of its incidents were, whose victims' names are withheld from everybody."),
            ["Arrests/Affidavits/ArrestAffidavitHandlers.cs"] = (1,
                "Whether the arrest's incident was deleted: it then closes no kept print that was made for another. Only yes or no leaves it, in whether a print is offered."),
            ["Arrests/Custody/JuvenileCustody.cs"] = (1,
                "The date of birth in an arrest's copy of the person: whether a restricted arrest is a juvenile's custody, so which answers and clocks it "
                + "has and whether the list's filter names it (post-MVP item 6, D2)."),
            ["Attachments/AttachmentOwnerRules.cs"] = (1,
                "Whether a case's incident is deleted: an attachment of a deleted case's file is refused (roadmap 1.8, A9)."),
            ["Attachments/Commands/UnclearAttachmentOfProtectedNames/UnclearAttachmentOfProtectedNamesHandler.cs"] = (1,
                "A case's incident id: whether the caller's records.pseudonym covers the report whose file's clearance they withdraw "
                + "(roadmap 1.8, D13)."),
            ["Attachments/AttachmentWithholding.cs"] = (2,
                "Ids and times only (pseudonyms in force, a case's incident): whether a file is withheld as one that may name a "
                + "protected victim (roadmap 1.8, D12)."),
            ["Common/Audit/RestrictedRecordAccessLog.cs"] = (9,
                "The restrictable record a request named (a name record's and a case's own mark, held for a court order, included), with its number, its case's unit or a copy's record, written into that "
                + "request's access row: the audit trail, never the requester, and only for subjects the request itself named."),
            ["Common/Extensions/RestrictedScopeExtensions.cs"] = (4, "Restricted records' owning units, for qualification at unit scope."),
            ["Common/Scopes/RecordScopeCheck.cs"] = (1, "A case found by its incident's number: the case's id only."),

            // Evidence.
            ["Evidence/Holds/EvidenceHoldFacts.cs"] = (9,
                "Which reports, cases, prosecutions and court orders hold an item (roadmap 1.11, D11): whether a disposition is refused, the "
                + "list's on-hold filter and a hold's code. A record's id goes out only when the reader sees that record, and an order's only "
                + "with court-order.read (EvidenceHoldViews, D24)."),
            ["Retention/RetentionFacts.cs"] = (5,
                "Every record of one report family, with its cases (roadmap 1.20R, D1 and D4): statuses, end times, offense codes and ids, by which "
                + "the schedule says whether the family is kept. A date goes out only where the records the reader sees give the same answer by "
                + "themselves; otherwise the family reads as kept, with no reason (RetentionFacts.ToldToReader)."),
            ["Evidence/Holds/EvidenceEligibility.cs"] = (4,
                "From when an item's days count (roadmap 1.11, D12): which items the queue and the list's filter hold, and the day an item shows, "
                + "withheld from a reader who does not see a report that decides it (D24)."),
            ["Evidence/Dispositions/EvidenceDispositionChecks.cs"] = (9,
                "Who the case officer of an item is (roadmap 1.11, D15), by the case, the officer of record or the author of the report it was taken "
                + "in from: whether the caller may sign off, and which open requests they may read to do so. No answer names the officer or the report. "
                + "And what was answered of evidence on each court order that holds an item (D28): whether its hold lets the item go as another order directs. Its hold reads as before, whatever was answered."),
            ["Evidence/Prints/EvidencePrintRequests.cs"] = (1,
                "The date of birth of whom an item went back to (roadmap 1.11, D17): whether they are a victim with a pseudonym on the item's "
                + "report, so that the receipt prints the pseudonym. The receipt prints no date of birth."),
            ["Evidence/Prints/EvidencePrintRecipients.cs"] = (1,
                "The date of birth of whom the chain of custody or a disposition record says an item went back to, or was to (roadmap 1.11, D21): the "
                + "pseudonym, as on the receipt, and whether the print is marked as naming a juvenile. Neither prints a date of birth."),
            ["Evidence/Items/EvidenceReportGuard.cs"] = (3,
                "Whether the report an item written off was taken in from is still there: the item is refused as found, in words that name no report "
                + "(roadmap 1.11, D16)."),

            // Cases.
            ["Cases/CaseVisibility.cs"] = (3, "Whether a case's incident is deleted or hidden from the reader: the case is hidden or the work refused, and the audit log leaves out the words of an entry about it."),
            ["Cases/Filing/CaseFilingPseudonyms.cs"] = (4,
                "The names and births the incident's arrests copied: whether a person on the filings is a victim with a pseudonym, and so shown by it; "
                + "and the pseudonyms withdrawn on the incident: a text that brings one back is refused, by what the caller sent."),
            ["Cases/Filing/CaseFilingSupport.cs"] = (2,
                "Whether the filing's arrest still exists, and the incident's date for the charge in force: refusals, which name neither."),
            ["Cases/Filing/FilingPacketFiles.cs"] = (1, "Who was arrested, on an arrest the reader may open: a booking photo of a victim with a pseudonym is withheld from their copy."),
            ["Cases/Filing/FilingPacketRecords.cs"] = (1,
                "Who was arrested, on an arrest the reader may open: whoever the packet names keeps their name beside a victim with a pseudonym who shares a word of it."),
            ["Cases/Filing/FilingRecords.cs"] = (7,
                "Whether an arrest or a citation of the report that the officer may not see has narratives, files or photos: their statement excepts \"narratives and files on a "
                + "record that I cannot read\", with nothing of the record. Whether a date of birth is recorded of whoever is on one: without it the record stays behind. And "
                + "which records an item is on: a closed one keeps the item's files back, and the reports of the others say whom the files can name. "
                + "And whether an earlier packet of the filing named the person who is on the record now, by their record number: what it said is said again."),
            ["Cases/Filing/FilingPacketBuilder.cs"] = (1, "Whether the filing's arrest still exists: the packet is refused."),
            ["Cases/Queries/GetCaseFilings/GetCaseFilingsQuery.cs"] = (1, "Which named arrests exist but are hidden from the reader: their id and custody flag are blanked."),

            // Court orders (roadmap 1.20).
            ["CourtOrderRegister/CourtOrderCandidateSearch.cs"] = (38,
                "Every record an order may reach, past the clerk's reach (D8): numbers and dates go out only for records the clerk "
                + "may open, and only with name.read (CourtOrderQueries); the rest are counted. Two say whether a warrant or a protection order names "
                + "somebody whose other records are all sealed, who is then matched to the order's subject. Two find the reports whose crime data names "
                + "the person as an offender or a victim, reduced to the report's and the person's ids."),
            ["CourtOrderRegister/CourtOrderQueries.cs"] = (6, "Which shown candidates are deleted: their dates are withheld (D30)."),
            ["CourtOrderRegister/CourtOrderCommands.cs"] = (1,
                "Whether a case on an order that restricts is of a report the order does not name: the order is refused, and nothing of either goes out."),
            ["CourtOrderRegister/CourtOrderSealing.cs"] = (7,
                "Whether a line of an order to seal reaches somebody else's matter, or is a case whose report is no line: a yes or no "
                + "on the line, or a refusal that names nothing."),
            ["CourtOrderRegister/CourtOrderClosesWith.cs"] = (7,
                "What closes with a report on an order to seal, for the custodian of records alone: people, cases and warrants are "
                + "shown only where the custodian may open them, and counted otherwise. Which arrests and citations are deleted, to leave them out. (Whose "
                + "arrests and citations an order to destroy removes, to leave the filings that go with them out, is read in CourtOrderRepeat.)"),
            ["CourtOrderRegister/CourtOrderRetainedLine.cs"] = (1,
                "Whether a case that the order still keeps closed is of the report whose line a custodian of records ends (1.20 PR 7b-3): the end is refused "
                + "until the case's line has ended, and nothing of the case goes out but that there is one."),
            ["CourtOrderRegister/CourtOrderVerification.cs"] = (3,
                "Of an order that is reduced, how many arrests and citations of the person whose record it keeps closed were entered since: a count, for a "
                + "custodian of records, who is told of the match and opens it by their own access (1.20, D16 and D28). And which cases that were set aside are "
                + "of a report the order took a person out of: their internal ids stay on the reduced order for the check after a restore, and are told to nobody."),
            ["CourtOrderRegister/CourtOrderCopiesThatLeft.cs"] = (7,
                "Which records' copies count for a line the clerk can open: its case, its person's merged records, its reports "
                + "and their rows on them, ended ones too. "
                + "A copy goes out as to whom, when and its own number, never what a record it reached through says (D30)."),
            ["CourtOrderRegister/CourtOrderRepeat.cs"] = (2,
                "The person of each arrest and citation the order takes away, now or again after a restore: whose filings and waiting proposals go with it. "
                + "Nothing of it goes out: a refusal names the line and never the record (D25)."),
            ["CourtOrderRegister/CourtOrderEvidence.cs"] = (2,
                "Which incident a case on the order is about, whether the case goes or a person is taken out of it: whether evidence is held refuses the order, and "
                + "nothing of it goes out."),
            ["CourtOrderRegister/CourtOrderInvolvements.cs"] = (5,
                "The person's entries on a report the clerk can open, and which name records are the person: "
                + "which entries a line takes off it, or that it is refused. Only the ids of the person's own entries are kept, on the line. And which "
                + "report a case is of: whether a victim on it is kept from the clerk, so that they decide nothing about it, and whether they can open the report a copy "
                + "that left is of. And the cases of a report that an order took a person out of: what was decided on them is hidden from the clerk with it. "
                + "And who an arrest lists: whether one of them is somebody its own page shows the clerk by a pseudonym, so that the order says nothing of the arrest to them."),
            ["CourtOrderRegister/CourtOrderPeopleOut.cs"] = (2,
                "The names and the date of birth of whoever is on a record an order takes somebody out of: whether that is certainly the person an earlier order on it is about, so that the register forgets them (1.20 PR 10c). It is compared with the one typed on that order, and never shown. "
                + "Also with the name that the caller types for an order whose details a restored backup lost, and then only of names that they can open (PR 10e-2). "
                + "And which reports the arrests are on that it removes, or puts somebody else on: whether whoever was there by one of them alone is off the report too. Only the reports' ids."),
            ["CourtOrderRegister/CourtOrderDriversAndOwners.cs"] = (2,
                "Whom the vehicles and the items on a record name as driver or owner, reduced to the record's and the person's ids. Whoever may not read vehicles or property is "
                + "told by the search only that the record is to be decided, by the list of what a seal closes how many there are, and on a line that the person is not on it."),
            ["CourtOrderRegister/CourtOrderIdentities.cs"] = (6,
                "Whether the person a line names is on its arrest or citation, still when the scope is declared or confirmed, and whether the name record to take "
                + "their place still stands and is a person: the line is refused, or a line where either changed since is counted. No value of a name goes out."),
            ["CourtOrderRegister/CourtOrderPastDetails.cs"] = (3,
                "Where a detail stands now, whose past value a line's arrest or citation gave: on which name record, from which report, and which employer or contact it "
                + "names. By it the value is counted and decided as that record's, and kept from whoever may not open all of them. What the "
                + "value says goes out only by HiddenAsync and CourtOrderSourcedRows.ShownAsync."),
            ["CourtOrderRegister/CourtOrderPastValues.cs"] = (1,
                "Whom each contact row names now, so that a past value typed of a person while their record was merged into another's goes with them. The executor deletes "
                + "what it finds; no value of a name goes out."),
            ["CourtOrderRegister/CourtOrderSourcedRows.cs"] = (8,
                "Every detail of a name record learned from a line's arrest or citation, whoever's it stands on: how many wait for a decision, "
                + "and their digests. A detail's words go out only for a name record, an address and a contact the reader can open "
                + "(ShownAsync), and only with name.read; the rest are counted. One on a deleted name record goes out as well, since the order reaches it, "
                + "without that record's number and name for a reader who may not see deleted names."),
            ["CourtOrderRegister/CourtOrderPersonTerms.cs"] = (1,
                "The person's names, dates and numbers (ReleaseDecideReads), and what a report they are taken out of copied of them: which places "
                + "are marked in a text the clerk can already open, for a reader of name records only, and whether they made a records request. "
                + "No value of them goes out."),
            ["CourtOrderRegister/CourtOrderVictimNames.cs"] = (1,
                "The field contacts that stay beside what an order removes: whether one would name a victim once it is gone (roadmap 1.20 PR 10d). Only a "
                + "refusal leaves it, which names no contact and no person, and says only that something stands in its way to who cannot open one."),
            ["CourtOrderRegister/CourtOrderTextReviews.cs"] = (1,
                "Which incident a case is about: a text of the case is left out for a reader its victims' names are kept from."),
            // The copy of a sealed record for somebody who is not a criminal justice agency (1.20 PR 7c-2, B12): what is read here is told to a custodian of records alone,
            // who finds the order and can open every record on it, and goes out of the agency only as said below.
            ["CourtOrderRegister/CourtOrderPrivateCopyRecords.cs"] = (12,
                "Which records are linked to those on the order, their protection orders and warrants among them, whoever may open them: how old everybody on them was, what the offenses were and whose they are, which "
                + "decide who is left out of the paper or is there as a victim without a name; and the numbers of those records, withheld wherever a text says one. No value of a linked record goes out."),
            ["CourtOrderRegister/CourtOrderPrivateCopyPeople.cs"] = (6,
                "Who is, or was, on those records, and whom another order hides: who is left out, and the names, births, telephone numbers and addresses withheld in the texts. The names of "
                + "whoever is left, adults on a record that the order lists, are what the paper gives, with the pseudonym of somebody who has one. And who is on a listed record now, for the "
                + "custodian to say whose it is."),
            ["Release/Copies/ReleaseProtections.ForPerson.cs"] = (0, "The street lines of whoever is left out of that copy: withheld in its texts, and which places are given as their city."),
            ["CourtOrderRegister/CourtOrderReturnPackage.cs"] = (8,
                "An incident's case, printed only when the clerk can open it, and how many of the records are deleted: the package "
                + "is refused, with the count alone. And an arrest's primary incident: refused when the clerk cannot open it."),

            // Field contacts (roadmap 1.17 PR 4a).
            ["FieldContacts/FieldContactRules.cs"] = (2,
                "Which linked citations and arrests were deleted: such a citation states no legal basis for a stop, and neither has to agree "
                + "with its result (roadmap 1.17 PR 5, A8)."),
            ["FieldContacts/FieldContactDisposalRules.cs"] = (2,
                "Which contacts an open court order names on a line or has set aside, whoever may see the order (roadmap 1.17 PR 6b): their disposal is refused, "
                + "in words that name a contact the caller sees in their own queue and never the order."),
            ["FieldContacts/StopRecords.cs"] = (3,
                "Whether a citation or an arrest has a motor vehicle stop recorded, a restricted one included (roadmap 1.17 PR 5, A4, A5): "
                + "whether its stop data is missing, and the refusal of a second stop, which say that there is one and never which. And the "
                + "citation or arrest a stop is tied to, whose concurrency token alone is written."),
            ["FieldContacts/FieldContactPseudonyms.cs"] = (2,
                "The arrests on an incident whose pseudonym hides someone, to find the contacts that show it through them; and the contacts "
                + "linked to an arrest or a citation that leaves such an incident, whose versions move with it or which refuse it without being named."),
            ["Arrests/ArrestPseudonyms.cs"] = (3,
                "Whether a field contact, a warrant or a protection order goes with an arrest that leaves an incident with pseudonyms: whether there is anything to check."),
            ["Citations/CitationPseudonyms.cs"] = (2,
                "Whether a field contact or a warrant goes with a citation that leaves an incident with pseudonyms: whether there is anything to check."),

            // Prints and exports.
            ["History/NameHistoryReader.cs"] = (2,
                "Ids only: which records were merged into the name, of which the ones the reader may open are then read through the filters, and the record an employer or a "
                + "contact was merged into, whose id the row itself has held since that merge moved it, so that a past value of it is not read as another one. Nothing else of those "
                + "records is read, and no merge is told of (roadmap 1.29, D13 and D15)."),
            ["Interfaces/Suggestions/SuggestionScope.cs"] = (1,
                "Whether a suggestion still waits (roadmap 1G.0 PR 5b): a report started from its call, or the report it is for, stands. The queue's count of those withheld is of the ones that wait."),
            ["Interfaces/Suggestions/RejectOrUndoSuggestion.cs"] = (8,
                "Whether anything was added to a draft since an accept made it (roadmap 1G.0 PR 5b, D16): the undo is refused, without saying what."),
            ["Printing/Export/ExportListCommands.cs"] = (3,
                "A linked arrest's incident, a name's birth date, an incident's date: JUVENILE marks and withheld cells."),
            ["Printing/NondisclosureMarking.cs"] = (3,
                "A case's report and the orders of nondisclosure on records the reader was already shown: whether the print says so, "
                + "and which law; nothing for a reader who may not see such records."),
            ["CourtOrderRegister/CourtOrderInspection.cs"] = (6,
                "The cases of the reports a lifted sealing order unsealed, and the report of a listed case (1.20 PR 7c, B12): whether an inspection order that lists a case has "
                + "anything sealed left and stays open, or closes with the lift. Nothing of a case is shown. And which sealed records beside a listed one are "
                + "deleted (three reads): they are not in the number a custodian is told of. And a listed arrest's primary incident, one of those beside it."),
            ["Printing/SealedMarking.cs"] = (2,
                "A case's report and the orders that sealed records the reader, a custodian of records, was already shown (1.20 PR 7b-1b, B9): whether "
                + "the print says so, and which law; whether a paper read outside is refused, or a row left off a list. Nothing for anybody else."),
            ["Printing/PrintPseudonyms.cs"] = (12,
                "Pseudonyms in force and the victims' names, births, phones and streets, as the index, the incident and its linked "
                + "records and field contacts have them, and the incidents a field contact's own links, arrests, citations and cases lead to: the terms a "
                + "print or screen replaces, with the pseudonym shown only on incidents the reader sees; the copies a linked arrest or citation made of "
                + "somebody a row names by the record alone, to tell whether they are one of the victims; and which places are named or "
                + "described in typed text, where the victims' names are replaced."),
            ["Printing/VictimVehicles.cs"] = (12,
                "The vehicles any record ties to a victim with a pseudonym, the role Victim Vehicle on a report they are a victim on among them, and "
                + "their plates, VINs and owner-applied numbers: which rows show a "
                + "vehicle without its numbers and the terms replaced in text (the owner's ruling of 23 December 2026, 1.17); and the plates and VINs of any "
                + "vehicle on a report, which its release copies withhold (the ruling of 24 December 2026, 1.19); none is shown."),
            ["Printing/Reports/PrintCaseReportCommand.cs"] = (1, "A case found by its incident's number; the printed number comes from the case's own query."),
            ["Reports/Outputs/DailyActivityPseudonyms.cs"] = (6,
                "An arrestee's name and birth date, to tell a protected victim from a namesake: the pseudonym replaces the name. An "
                + "incident's location id, to tell a victim's home, which is withheld."),
            ["Reports/Outputs/ExportJuveniles.cs"] = (6, "NIBRS ages, birth dates and victims' ages: the juvenile and child ids whose rows are withheld or marked."),

            // Protection orders and warrants.
            ["ProtectionOrders/ProtectionOrderPresenter.cs"] = (2,
                "Merge chains, for the one-person advisory, and the restrained person's birth date, for the juvenile mask."),
            ["ProtectionOrders/ProtectionOrderRules.cs"] = (1, "The restrained person's birth date: the juvenile flag and mask."),
            ["Warrants/Queries/WarrantQueries.cs"] = (2, "Deceased subjects leave the worklist; merged names widen a search that WhereVisibleTo then filters."),
            ["Warrants/WarrantPresenter.cs"] = (3, "Deceased, the names of missing NCIC fields (to name readers) and whether a service needs review."),
            ["Warrants/WarrantRules.cs"] = (2, "The subject's birth date (juvenile) and death date (an advisory)."),
            ["Warrants/WarrantPseudonyms.cs"] = (1,
                "The warrants that go with an arrest or a citation that leaves an incident with pseudonyms (roadmap 1.27), whose versions move with it or which refuse it "
                + "without being named."),
            ["ProtectionOrders/ProtectionOrderPseudonyms.cs"] = (1, "The same of the protection orders that go with such an arrest."),
            ["Common/Locks/GetLockTakeoverNotice/GetLockTakeoverNoticeHandler.cs"] = (2,
                "Whom the warrant or the protection order names whose lock was taken over, and what it goes with: what is replaced in the reason its last holder is told (roadmap 1.27)."),

            // Release (roadmap 1.19) and victim pseudonyms (1.27).
            ["Release/Copies/IncidentReleaseBuilder.cs"] = (17,
                "Ages, roles, pseudonyms, identifiers and court orders of everyone on the incident and its linked records, and the plates and VINs of the "
                + "vehicles on it, on them and on its field contacts (the owner's ruling of 24 December 2026, 1.19): the "
                + "refusals, the protections and the redaction terms; only pseudonyms and withheld marks go into the copy."),
            ["Release/Letters/ReleaseLetterQueries.cs"] = (1, "Ids only (which of a request's reports have a pseudonym in force), and through "
                + "PrintPseudonyms what those victims are called, against what the clerk typed in a draft letter: which part of the letter gets a "
                + "warning, never the word, and only for a reader whose permission to see protected names covers the report (3.4)."),
            ["Release/Pseudonyms/CorrectedCopies.cs"] = (5,
                "Whom an arrest or a citation that names a victim with a pseudonym was made of before, and what the agency's records say of the two (names, dates of "
                + "birth, numbers): whether its copy of the person is somebody else's or the victim's. No value goes out."),
            ["Release/Pseudonyms/EarlierDetails.cs"] = (6,
                "What a protected person's records said of them before (1.29, D17): merge links, the names, phones, dates of birth and addresses of the records merged into "
                + "theirs, and their detail rows, removed ones too. Looked for in texts and withheld there; no value goes out."),
            ["Release/Pseudonyms/IncidentEntryVersions.cs"] = (1, "The incident's content version, against the form's: a conflict."),
            ["Release/Pseudonyms/ScreenPseudonyms.cs"] = (10, "Ids only (pseudonyms in force, merges, a merged record's survivor, a name's incidents, linked arrests): where a pseudonym replaces a name; and the field contacts and the warrants linked to an incident, to its arrests or citations or to its case, whose versions move with its pseudonyms."),
            ["Release/Pseudonyms/ScreenPseudonyms.Naming.cs"] = (1, "The number of a report that a warrant or a protection order does not say it goes with: withheld where somebody typed it on either (1.27)."),
            ["Release/Pseudonyms/ScreenPseudonyms.NameSearch.cs"] = (5, "Ids only (pseudonyms in force, their involvements' names, merge links): which name records a name search leaves out (1.14, D12), and which pseudonyms withhold a protected name's files (1.8, D12 b)."),
            ["Release/Pseudonyms/ScreenPseudonyms.PlaceNames.cs"] = (18, "Merge links, where the protected people's addresses and records are (ids of locations), and their names: which of a place's names are left out of a screen, a list and a search, and what of its other words is replaced (1.12), and whether the audit row keeps what a holder typed. And where a person on a report, a field contact, an arrest or a citation lives, or which places a copy of their address says, with those places' names: the same for that copy, which the caller is shown."),
            ["Release/Pseudonyms/VictimPseudonymRequests.cs"] = (1, "The victim's true names and aliases: a pseudonym that would reveal them is refused; and whether the name is an organization, which holds none."),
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
            .Where(s => LiteralsIn(s.Text).Any(Calls.IsMatch))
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
    [InlineData("var rows = await ReadToDecide(db.Names, access).ToListAsync(ct);", "whole")]
    // A query's clauses do not reduce the read: only its select does.
    [InlineData("var rows = from n in db.Names.ReadToDecide(access) where ids.Contains(n.Id) select n;", "rows")]
    [InlineData("var rows = from c in db.Cases join i in db.Incidents.ReadToDecide(access) on c.IncidentId equals i.Id where ids.Contains(c.Id) select new { c.Id, Incident = i };", "rows")]
    [InlineData("var rows = from n in db.Names.ReadToDecide(access) where n.Aliases.Any() orderby n.LastOrBusinessName select n;", "rows")]
    // A read built into a named type around it.
    [InlineData("var rows = await db.Cases.Select(c => new CaseDto(c.Id, db.Names.ReadToDecide(access).Where(n => n.Id == c.NameId).Select(n => n.LastOrBusinessName).FirstOrDefault())).ToListAsync(ct);", "named")]
    [InlineData("return new NameDto(id, await db.Names.ReadToDecide(access).Where(n => n.Id == id).Select(n => n.LastOrBusinessName).FirstAsync(ct));", "named")]
    [InlineData("return new NameDto { Id = id, Name = await db.Names.ReadToDecide(access).Where(n => n.Id == id).Select(n => n.LastOrBusinessName).FirstAsync(ct) };", "named")]
    [InlineData("return new() { Id = id, Name = await db.Names.ReadToDecide(access).Where(n => n.Id == id).Select(n => n.LastOrBusinessName).FirstAsync(ct) };", "named")]
    [InlineData("var row = kind switch { \"a\" => new NameRow(await db.Names.ReadToDecide(access).Select(n => n.LastOrBusinessName).FirstAsync(ct)), _ => null };", "named")]
    [InlineData("return new NameRow(await db.Names.ReadToDecide(access).MaxAsync(n => n.LastOrBusinessName, ct));", "named")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => template with { Name = n.LastOrBusinessName }).ToListAsync(ct);", "named")]
    // Rows handed on through a group, an into or a call on the row.
    [InlineData("var byUnit = (await db.Arrests.ReadToDecide(access).Where(a => ids.Contains(a.Id)).ToListAsync(ct)).GroupBy(a => a.OwningUnitId).ToDictionary(g => g.Key, g => g.ToList());", "rows")]
    [InlineData("var latest = await db.Names.ReadToDecide(access).GroupBy(n => n.MergedIntoNameId).Select(g => g.OrderByDescending(n => n.ModifiedAt).First()).ToListAsync(ct);", "rows")]
    [InlineData("var units = from i in db.Incidents.ReadToDecide(access) group i by i.OwningUnitId into g select new { g.Key, Latest = g.First() };", "rows")]
    [InlineData("var rows = from c in db.Cases join n in db.Names.ReadToDecide(access) on c.NameId equals n.Id into ns select new { c.Id, Names = ns.ToList() };", "rows")]
    [InlineData("var rows = from a in db.Arrests join s in db.ArrestNameSnapshots.ReadToDecide(access) on a.Id equals s.ArrestId into snapshots from s in snapshots.DefaultIfEmpty() select new { a.Id, Snapshot = s };", "rows")]
    [InlineData("var rows = await db.Names.ReadToDecide(access).Select(n => n.ToDto()).ToListAsync(ct);", "rows")]
    [InlineData("var rows = new ReadOnlyCollection<Name>(await db.Names.ReadToDecide(access).ToListAsync(ct));", "whole")]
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
    [InlineData("return await db.Incidents.ReadToDecide(access).AnyAsync(i => i.Id == id, ct) ? Decision.Hidden : new Decision(true);")]
    [InlineData("var cases = from c in db.Cases where db.Incidents.ReadToDecide(access).Any(i => i.Id == c.IncidentId && i.IsDeleted) select new CaseDto(c.Id);")]
    [InlineData("var byUnit = (await db.Arrests.ReadToDecide(access).Select(a => new { a.Id, a.OwningUnitId }).ToListAsync(ct)).ToLookup(a => a.OwningUnitId, a => a.Id);")]
    [InlineData("var latest = await db.Names.ReadToDecide(access).GroupBy(n => n.MergedIntoNameId).Select(g => new { g.Key, Newest = g.Max(n => n.ModifiedAt), Ids = g.Select(n => n.Id).ToList() }).ToListAsync(ct);")]
    [InlineData("var rows = from a in db.Arrests join s in db.ArrestNameSnapshots.ReadToDecide(access) on a.Id equals s.ArrestId into snapshots from s in snapshots.DefaultIfEmpty() select new { a.Id, Born = s == null ? null : s.DateOfBirth };")]
    [InlineData("var names = await db.Names.ReadToDecide(access).Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => new KeyValuePair<string, DateTime?>(n.NameType, n.DateOfBirth), ct);")]
    [InlineData("var ids = new ReadOnlyCollection<Guid>(await db.Names.ReadToDecide(access).Select(n => n.Id).ToListAsync(ct));")]
    public void The_scan_passes_a_read_reduced_to_decision_values(string code) =>
        Assert.Empty(Reads(Code(code)).Select(Flag).OfType<string>());

    [Fact]
    public void A_read_counts_once_and_a_definition_or_comment_not_at_all()
    {
        Assert.Equal(4, Calls.Matches(Code("""
            public static IQueryable<Name> ReadToDecide(this IQueryable<Name> query, RecordAccess access) => query;
            /// Use <see cref="ReadToDecide(IQueryable{Name}, RecordAccess)"/> for a check.
            var a = await db.Names.ReadToDecide(access).AnyAsync(ct); // and not db.Names.ReadToDecide(x) here
            var b = await db.Incidents
                .ReadToDecide(access).CountAsync(ct);
            Func<IQueryable<Name>, RecordAccess, IQueryable<Name>> c = AgencyScopeExtensions.ReadToDecide;
            var d = await ReadToDecide(db.Names, access).CountAsync(ct); // after using static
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
        Assert.All(hidden, source => Assert.Contains(LiteralsIn(source), Calls.IsMatch));
        Assert.DoesNotContain(LiteralsIn("""var n = await db.Names.ReadToDecide(access).CountAsync(ct); var s = $"{n} names";"""), Calls.IsMatch);
        // A quote in a comment opens no string.
        Assert.DoesNotContain(LiteralsIn("""
            /// Read it with <see cref="AgencyScopeExtensions.ReadToDecide(IQueryable{Name}, RecordAccess)"/>.
            // "db.Names.ReadToDecide(access)" is not a string here either.
            """), Calls.IsMatch);
    }

    // ---- The scan ----

    /// <summary>
    /// A read: a call of <c>ReadToDecide</c>, dotted or bare (after <c>using static</c>), or a reference to it as a method
    /// group. Its definitions (<c>ReadToDecide(this ...</c>) are not reads.
    /// </summary>
    private static readonly Regex Calls = new(@"(?<![\w@])ReadToDecide\b(?!\s*\(\s*this\b)", RegexOptions.Compiled);

    /// <summary>A named type built: <c>new T(</c>, <c>new T {</c>, <c>new T&lt;U&gt;(</c>, <c>new global::N.T(</c> or target-typed <c>new(</c>.</summary>
    private static readonly Regex NamedNew = new(@"\bnew\s*(?<type>(?:global::)?[A-Z][\w.]*)?\s*(<[^;{}()]*?>)?\s*(?<open>[({])", RegexOptions.Compiled);

    /// <summary>A copy of a record or struct with changes (<c>x with { ... }</c>): a named type built.</summary>
    private static readonly Regex With = new(@"\bwith\s*\{", RegexOptions.Compiled);

    /// <summary>Named types a read's statement may build (exceptions too, by their suffix): collections, and values that hold no row.</summary>
    private static readonly HashSet<string> Unnamed = new(StringComparer.Ordinal)
    {
        "Dictionary", "HashSet", "List", "SortedSet", "SortedDictionary", "SortedList", "Queue", "Stack", "KeyValuePair",
        "ConcurrentDictionary", "ReadOnlyCollection", "ReadOnlyDictionary", "ObservableCollection", "Collection", "ValueTuple",
        "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "Guid",
    };

    /// <summary>Calls that reduce rows to a decision (a flag, a count or a total) whatever their selector: no row and no value of one is left.</summary>
    private static readonly HashSet<string> Decisions = new(StringComparer.Ordinal)
    {
        "Any", "All", "Count", "LongCount", "Sum", "Average", "Contains",
    };

    /// <summary>Calls that reduce rows to one value of one of them: a decision value, but one that may be built into a named type.</summary>
    private static readonly HashSet<string> Extremes = new(StringComparer.Ordinal) { "Min", "Max" };

    private static readonly HashSet<string> Materializers = new(StringComparer.Ordinal)
    {
        "ToList", "ToArray", "ToHashSet", "ToDictionary", "ToLookup", "First", "FirstOrDefault", "Single", "SingleOrDefault",
        "Last", "LastOrDefault", "ElementAt", "ElementAtOrDefault", "AsEnumerable", "AsAsyncEnumerable", "Load",
    };

    /// <summary>Calls on rows that leave rows: a selector that ends in one hands the rows on (<c>g =&gt; g.OrderBy(...).First()</c>).</summary>
    private static readonly HashSet<string> RowOperators = new(StringComparer.Ordinal)
    {
        "First", "FirstOrDefault", "Single", "SingleOrDefault", "Last", "LastOrDefault", "ElementAt", "ElementAtOrDefault",
        "ToList", "ToArray", "ToHashSet", "AsEnumerable", "AsQueryable", "AsNoTracking", "Include", "ThenInclude",
        "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Where", "Take", "Skip", "TakeLast", "SkipLast",
        "TakeWhile", "SkipWhile", "Distinct", "DistinctBy", "DefaultIfEmpty", "MaxBy", "MinBy", "Reverse", "Concat", "Union",
        "UnionBy", "Intersect", "IntersectBy", "Except", "ExceptBy", "Append", "Prepend", "Chunk", "Cast", "OfType",
    };

    /// <summary>Query syntax's clause keywords: once one starts, the calls in its clauses are not the read's own chain.</summary>
    private static readonly HashSet<string> QueryKeywords = new(StringComparer.Ordinal)
    {
        "from", "where", "orderby", "join", "let", "group", "by", "on", "equals", "into", "select", "ascending", "descending",
    };

    /// <summary>Why the read leaves its statement as more than decision values; null when it does not.</summary>
    private static string? Flag((string Statement, int At, IReadOnlyList<string> Around) read)
    {
        var chain = Chain(read.Statement, read.At).ToList();
        // A flag, count or total carries no row and no value of one, whatever it is built into.
        if (chain.Any(c => Decisions.Contains(c.Method)))
            return null;

        var named = NamedTypes(read.Statement).Concat(read.Around).Distinct(StringComparer.Ordinal).ToList();
        if (named.Count > 0)
            return "named: " + string.Join(", ", named);
        if (chain.Any(c => Extremes.Contains(c.Method)))
            return null;

        // The first selection decides: it hands on the row itself, or it reduces the rows to values (then what follows
        // works on values).
        var range = RangeVariable(read.Statement, read.At);
        foreach (var (method, open) in chain)
        {
            // Select's selector, or the value selector (second lambda) of ToDictionary or ToLookup; with one lambda these
            // keep whole rows.
            var selector = method switch
            {
                "Select" => Arguments(read.Statement, open).FirstOrDefault(),
                "ToDictionary" or "ToLookup" => Arguments(read.Statement, open).Where(a => TopLevelArrow(a) >= 0).ElementAtOrDefault(1),
                _ => null,
            };
            if (selector is not null)
                return KeepsRows(method, selector);
            if (method == "select" && range is not null)
                return SelectKeepsRows(read.Statement, read.At, open, range.Value);
        }

        return chain.FirstOrDefault(c => Materializers.Contains(c.Method)) is { Method: not null } whole
            ? $"whole rows: {whole.Method}"
            : Open;
    }

    /// <summary>The named types a statement builds, each once, in order.</summary>
    private static IEnumerable<string> NamedTypes(string statement)
    {
        foreach (Match m in NamedNew.Matches(statement))
        {
            var type = m.Groups["type"];
            if (!type.Success)
            {
                if (m.Groups["open"].Value == "(")
                    yield return "a target-typed new(...)";
            }
            else if (IsNamed(type.Value))
            {
                yield return $"new {type.Value}";
            }
        }

        if (With.IsMatch(statement))
            yield return "with { }";
    }

    private static bool IsNamed(string type)
    {
        var name = type.Split('.', ':')[^1];
        return name.Length > 0 && char.IsUpper(name[0]) && !Unnamed.Contains(name) && !name.EndsWith("Exception", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a selector hands on the row itself rather than values of it: a method group or selector variable
    /// (<c>Select(ToRow)</c>), or a lambda whose body names its row bare (<c>n =&gt; n</c>, <c>Row.From(n)</c>,
    /// <c>new { Row = n }</c>, <c>(n, n.Id)</c>) or calls on it what hands rows on (<c>g =&gt; g.First()</c>,
    /// <c>n =&gt; n.ToDto()</c>). A member of the row (<c>n.Id</c>) is a value: what a member holds is not typed here,
    /// which is where the scan's reach ends.
    /// </summary>
    private static string? KeepsRows(string method, string selector)
    {
        var arrow = TopLevelArrow(selector);
        if (arrow < 0)
            return $"rows kept: {method}({selector.Trim()})";
        var parameter = selector[..arrow].Trim().Trim('(', ')').Split(',')[0]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries) is [.., var last] ? last : string.Empty;
        return parameter.Length > 0 && parameter != "_" && HandsOnRow(selector[(arrow + 2)..], [parameter]) is not null
            ? $"rows kept: {method} hands on {parameter}"
            : null;
    }

    /// <summary>
    /// Query syntax: whether the <c>select</c> that ends the read's query hands on a row. The rows are those of the read's
    /// range variable and of every variable bound to them later: <c>into</c> after a <c>join</c> of the read or a
    /// <c>group</c> of its rows, <c>from s in rows.DefaultIfEmpty()</c>, <c>let r = n</c>.
    /// </summary>
    private static string? SelectKeepsRows(string statement, int at, int open, (string Variable, string Keyword) range)
    {
        var rows = new List<string> { range.Variable };
        string? joined = range.Keyword == "join" ? range.Variable : null;
        string? grouped = null;
        foreach (var (keyword, text) in Clauses(statement[at..open]))
        {
            switch (keyword)
            {
                case "join":
                    joined = Regex.Match(text, @"(?<v>[A-Za-z_]\w*)\s+in\b").Groups["v"].Value;
                    grouped = null;
                    break;
                case "group":
                    grouped = text;
                    joined = null;
                    break;
                case "into":
                    if ((grouped is not null && HandsOnRow(grouped, rows) is not null) || (joined is not null && rows.Contains(joined)))
                        rows.Add(Identifier(text.Trim(), 0));
                    break;
                case "from" when Regex.Match(text, @"(?<v>[A-Za-z_]\w*)\s+in\b(?<source>[\s\S]*)") is { Success: true } from
                                 && HandsOnRow(from.Groups["source"].Value, rows) is not null:
                    rows.Add(from.Groups["v"].Value);
                    break;
                case "let" when Regex.Match(text, @"(?<v>[A-Za-z_]\w*)\s*=(?<value>[\s\S]*)") is { Success: true } let
                                && HandsOnRow(let.Groups["value"].Value, rows) is not null:
                    rows.Add(let.Groups["v"].Value);
                    break;
            }
        }

        var end = statement.IndexOf(" into ", open, StringComparison.Ordinal);
        return HandsOnRow(end < 0 ? statement[open..] : statement[open..end], rows) is { } kept
            ? $"rows kept: select hands on {kept}"
            : null;
    }

    /// <summary>The query clauses in <paramref name="text"/>, each keyword with its text up to the next, at the text's own level.</summary>
    private static IEnumerable<(string Keyword, string Text)> Clauses(string text)
    {
        string? keyword = null;
        var from = 0;
        for (int i = 0, depth = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') depth--;
            else if (depth == 0 && IsIdentifierChar(c) && (i == 0 || (!IsIdentifierChar(text[i - 1]) && text[i - 1] != '.'))
                     && Identifier(text, i) is var word && QueryKeywords.Contains(word))
            {
                if (keyword is not null)
                    yield return (keyword, text[from..i]);
                keyword = word;
                from = i + word.Length;
                i = from - 1;
            }
        }

        if (keyword is not null)
            yield return (keyword, text[from..]);
    }

    /// <summary>The first of <paramref name="rows"/> that <paramref name="code"/> hands on: named bare, or with a call that hands its rows on.</summary>
    private static string? HandsOnRow(string code, IEnumerable<string> rows) =>
        rows.FirstOrDefault(row => NamesBare(code, row) || CallKeepsRows(code, row));

    /// <summary>
    /// Whether <paramref name="variable"/> appears in <paramref name="code"/> other than as <c>variable.Member</c> or in a
    /// null test (<c>s == null</c>, <c>s is not null</c>: a left join's missing row).
    /// </summary>
    private static bool NamesBare(string code, string variable) =>
        Regex.IsMatch(code, $@"(?<![\w.@]){Regex.Escape(variable)}\b(?!\s*[?!]?\s*\.|\s*[!=]=\s*null\b|\s+is\s+(?:not\s+)?null\b)");

    /// <summary>
    /// Whether <paramref name="code"/> calls on <paramref name="variable"/> what hands its rows on: a chain of row
    /// operators ending in one (<c>g.First()</c>, <c>g.OrderBy(...).ToList()</c>, <c>ns.DefaultIfEmpty()</c>), or a method
    /// that takes the row itself (<c>n.ToDto()</c>). A member read (<c>n.Id</c>, <c>g.Key</c>, <c>g.First().Id</c>), a
    /// decision or extreme (<c>g.Count()</c>, <c>g.Max(x =&gt; x.Age)</c>) or a selection of values
    /// (<c>g.Select(x =&gt; x.Id)</c>) is a value.
    /// </summary>
    private static bool CallKeepsRows(string code, string variable)
    {
        foreach (Match m in Regex.Matches(code, $@"(?<![\w.@]){Regex.Escape(variable)}\s*[?!]?\s*(?=\.)"))
        {
            var i = m.Index + m.Length; // a dot
            var called = false;
            var rows = true;
            while (rows && i < code.Length && code[i] == '.')
            {
                var name = Identifier(code, i + 1);
                var open = i + 1 + name.Length;
                while (open < code.Length && char.IsWhiteSpace(code[open])) open++;
                if (name.Length == 0 || open >= code.Length || code[open] is not ('(' or '<'))
                {
                    rows = false; // a member: a value
                    break;
                }

                var method = name.EndsWith("Async", StringComparison.Ordinal) ? name[..^5] : name;
                if (Decisions.Contains(method) || Extremes.Contains(method))
                    rows = false;
                else if (method is "Select")
                    rows = Arguments(code, open) is [var selector, ..] && KeepsRows(method, selector) is not null;
                else if (!RowOperators.Contains(method))
                    return true; // a method given the row itself
                called = true;

                i = Close(code, open) + 1;
                while (i < code.Length && (char.IsWhiteSpace(code[i]) || code[i] is '?' or '!')) i++;
            }

            if (rows && called)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The range variable a query takes from the read (<c>from n in db.Names.ReadToDecide(a)</c>, <c>join i in ...</c>),
    /// with its keyword, or null when the read is not a query's source (a subquery in a clause, a <c>let</c>).
    /// </summary>
    private static (string Variable, string Keyword)? RangeVariable(string statement, int at)
    {
        var sources = Regex.Matches(statement[..at], @"\b(?<k>from|join)\s+(?:[\w.<>?\[\]]+\s+)?(?<v>[A-Za-z_]\w*)\s+in\b");
        if (sources.Count == 0)
            return null;
        var source = sources[^1];
        var between = statement[(source.Index + source.Length)..at];
        return Regex.IsMatch(between, @"\b(?:from|join|where|select|let|on|equals|orderby|group|into)\b")
            ? null
            : (source.Groups["v"].Value, source.Groups["k"].Value);
    }

    /// <summary>
    /// The calls chained on the read, from <paramref name="at"/> on, at its own level: not inside a lambda's arguments,
    /// not in a query's clauses (only its <c>select</c>, as "select"), and once a parenthesis around the read closes, at
    /// the level outside it. <c>Async</c> is taken off. For each, where its arguments (or the select's expression) begin.
    /// </summary>
    private static IEnumerable<(string Method, int Open)> Chain(string statement, int at)
    {
        var depth = 0;
        var level = 0;
        var clauses = false;
        for (var i = at; i < statement.Length; i++)
        {
            var c = statement[i];
            if (c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (c is ')' or '}' or ']')
            {
                if (--depth < level)
                    (level, clauses) = (depth, false);
            }
            else if (depth != level)
            {
                continue;
            }
            else if (c == '.' && !clauses && Identifier(statement, i + 1) is { Length: > 0 } method)
            {
                var open = i + 1 + method.Length;
                while (open < statement.Length && char.IsWhiteSpace(statement[open])) open++;
                if (open < statement.Length && statement[open] is '(' or '<')
                    yield return (method.EndsWith("Async", StringComparison.Ordinal) ? method[..^5] : method, open);
            }
            else if (IsIdentifierChar(c) && (i == 0 || (!IsIdentifierChar(statement[i - 1]) && statement[i - 1] != '.')))
            {
                var word = Identifier(statement, i);
                if (QueryKeywords.Contains(word))
                {
                    clauses = true;
                    if (word == "select")
                        yield return ("select", i + word.Length);
                }

                i += word.Length - 1;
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
        var close = Close(statement, paren);
        for (int i = paren + 1, from = paren + 1, depth = 0; i <= close && i < statement.Length; i++)
        {
            var c = statement[i];
            if (i == close)
                arguments.Add(statement[from..i]);
            else if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') depth--;
            else if (c == ',' && depth == 0)
            {
                arguments.Add(statement[from..i]);
                from = i + 1;
            }
        }

        return arguments;
    }

    /// <summary>Where the argument list that opens at or after <paramref name="open"/> closes (the text's end if it does not).</summary>
    private static int Close(string text, int open)
    {
        var paren = text.IndexOf('(', open);
        if (paren < 0)
            return text.Length;
        for (int i = paren + 1, depth = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']' && --depth < 0) return i;
        }

        return text.Length;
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
    /// Each read: the statement or argument around a <c>ReadToDecide</c> (back to the previous <c>;</c>, <c>,</c>,
    /// <c>=&gt;</c>, opening bracket or closed block, on to the next <c>;</c>, <c>,</c> or closing bracket, at its depth),
    /// carried past a parenthesised expression; where in it the read is; and the named types built around it outside it.
    /// </summary>
    private static IEnumerable<(string Statement, int At, IReadOnlyList<string> Around)> Reads(string code)
    {
        foreach (Match match in Calls.Matches(code))
        {
            var (start, end) = Around(code, match.Index, match.Index + match.Length);
            // "(await db.X.ReadToDecide(a)...ToListAsync()).ToDictionary(...)" goes on after the parentheses.
            while (start >= 0 && code[start] == '(' && end < code.Length && code[end] == ')' && IsGrouping(code, start))
                (start, end) = Around(code, start, end + 1);
            yield return (code[(start + 1)..end], match.Index - start - 1, Enclosing(code, start + 1));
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

    /// <summary>
    /// The named types built around a read's statement from outside it: each enclosing <c>new T(</c>, <c>new T {</c>,
    /// <c>new(</c> or <c>with {</c>, out to the block that holds the statement. A read passed into a constructor or
    /// initializer is built into that type.
    /// </summary>
    private static List<string> Enclosing(string code, int statementStart)
    {
        var named = new List<string>();
        for (int i = statementStart - 1, depth = 0; i >= 0; i--)
        {
            var c = code[i];
            if (c is ')' or '}' or ']')
            {
                depth++;
            }
            else if (c is '(' or '{' or '[' && --depth < 0)
            {
                depth = 0;
                if (c == '[')
                    continue;
                var built = Builds(code, i);
                if (built is null && c == '{')
                    break; // a block
                if (built == "new()")
                    named.Add("a target-typed new(...)");
                else if (built == "with { }")
                    named.Add(built);
                else if (built is { Length: > 0 } && IsNamed(built))
                    named.Add($"new {built}");
            }
        }

        return named;
    }

    /// <summary>
    /// What the bracket at <paramref name="open"/> builds: the type of <c>new T(</c>, <c>new T {</c>, <c>new T(x) {</c> or
    /// <c>new T[] {</c>; "new()" for a target-typed <c>new(</c> or <c>new() {</c>; "" for <c>new {</c>, <c>new[] {</c> or
    /// a switch expression's <c>{</c>; "with { }" for <c>with {</c>; null when it opens anything else (a call, a grouping,
    /// a block).
    /// </summary>
    private static string? Builds(string code, int open)
    {
        var i = open - 1;
        while (i >= 0 && char.IsWhiteSpace(code[i])) i--;
        if (i > 0 && code[i] == '>' && code[i - 1] == '=')
            return null; // a lambda's block
        var skipped = i >= 0 && code[i] is '>' or ']' or ')' ? code[i] : ' ';
        if (skipped != ' ')
        {
            var opener = skipped switch { '>' => '<', ']' => '[', _ => '(' };
            for (var depth = 0; i >= 0; i--)
            {
                if (code[i] == skipped) depth++;
                else if (code[i] == opener && --depth == 0) break;
            }

            if (i < 0)
                return null;
            i--;
            while (i >= 0 && char.IsWhiteSpace(code[i])) i--;
        }

        var end = i + 1;
        while (i >= 0 && (IsIdentifierChar(code[i]) || code[i] is '.' or ':')) i--;
        var word = code[(i + 1)..end];
        if (word == "new")
            return code[open] == '(' || skipped == ')' ? "new()" : string.Empty;
        if (word == "switch" && code[open] == '{' && skipped == ' ')
            return string.Empty;
        if (word == "with")
            return code[open] == '{' && skipped == ' ' ? "with { }" : null;
        while (i >= 0 && char.IsWhiteSpace(code[i])) i--;
        var keywordEnd = i + 1;
        while (i >= 0 && IsIdentifierChar(code[i])) i--;
        return word.Length > 0 && code[(i + 1)..keywordEnd] == "new" ? word : null;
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

    /// <summary>The Application layer's source files as written, the extension class that defines the reads among them.</summary>
    private static IEnumerable<(string Path, string Text)> RawSources()
    {
        var root = ApplicationRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;
            yield return (relative, File.ReadAllText(file));
        }
    }

    /// <summary>The same files with comments and literals blanked.</summary>
    private static IEnumerable<(string Path, string Code)> Sources() => RawSources().Select(s => (s.Path, Code(s.Text)));

    /// <summary>
    /// Comments and literals, in one pass so that whichever starts first wins: a <c>//</c> in a URL is not a comment, and a
    /// quote in a comment opens no string. A literal's brackets and semicolons would otherwise move a statement's edges.
    /// </summary>
    private static readonly Regex Tokens = new(
        @"//[^\n]*|/\*[\s\S]*?\*/" // comments
        + @"|""""""[\s\S]*?""""""" // raw
        + @"|@""(?:""""|[^""])*""|\$@""(?:""""|[^""])*""|@\$""(?:""""|[^""])*""" // verbatim
        + @"|""(?:\\.|[^""\\\n])*""" // regular and interpolated
        + @"|'(?:\\.|[^'\\\n])'", // char
        RegexOptions.Compiled);

    /// <summary>The string and char literals of <paramref name="source"/>, comments left out.</summary>
    private static IEnumerable<string> LiteralsIn(string source) =>
        Tokens.Matches(source).Select(m => m.Value).Where(token => token[0] != '/');

    private static string Code(string source) =>
        Tokens.Replace(source, m => m.Value[0] switch { '/' => string.Empty, '\'' => "' '", _ => "\"\"" });
}

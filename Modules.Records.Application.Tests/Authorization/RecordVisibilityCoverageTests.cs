using System.Text.RegularExpressions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, D18 and D36 (PR 4b): the coverage tests of "Where it is enforced". Record restrictions are enforced in
/// the queries: the Visibility filter on the aggregates, and <c>WhereVisibleTo</c> on their read models, which have no
/// global filter. Three ways round them would go unseen in a review of one handler: a bare <c>IgnoreQueryFilters()</c>,
/// which lifts the Jurisdiction, Agency, SoftDelete and Visibility filters at once; a read of a restrictable read model
/// (or a case's tasks, activity or filings) that never applies <c>WhereVisibleTo</c>; and a query that lifts the Visibility
/// filter by name. Each test scans the Application
/// layer's source, where every handler lives, and fails on a use that is not on its allow-list with the count it holds,
/// so a new use, or one more in a file already listed, is looked at and listed with its reason.
/// </summary>
/// <remarks>
/// A source scan, not a compiler analysis: a use is "covered" when its statement applies the rule. A read whose rows are
/// reached through a record the caller can already see (a case's tasks read by the id of a case the Visibility filter
/// returned) is correct but is a separate statement, so it is listed. Projections (<c>DomainEventHandlers</c>) run in
/// system mode (D19) and are left out by rule. A fourth test holds the name index to D15 (a name that is only a juvenile
/// subject), PR 4c's fourth part.
/// </remarks>
public sealed class RecordVisibilityCoverageTests
{
    private static string ApplicationRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Repository root not found."), "Modules.Records.Application");
    }

    private static readonly Regex Comments = new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static IEnumerable<(string Path, string Code)> Sources(Func<string, bool>? skip = null)
    {
        var root = ApplicationRoot();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;
            if (skip?.Invoke(relative) == true)
                continue;
            yield return (relative, Comments.Replace(File.ReadAllText(file), string.Empty));
        }
    }

    // ---- 1. A bare IgnoreQueryFilters() ----

    /// <summary>
    /// Every file in the Application layer with a bare <c>IgnoreQueryFilters()</c>, how many it holds, and why none of them
    /// shows a user a restricted record. A query that must reach past one filter names it
    /// (<c>IgnoreQueryFilters([QueryFilterNames.SoftDelete])</c>); a protective check uses <c>ReadToDecide</c>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> BareIgnoreQueryFiltersAllowed = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // The read-model rebuild: system mode (D19), every agency's rows by design.
        ["Admin/Commands/RebuildReadModels/RebuildReadModelsHandler.cs"] = 1,
        // The demo quota counts the user's own creates, deleted ones included; nothing is shown.
        ["Common/Behaviors/DemoRateLimitBehavior.cs"] = 2,
        // The lock columns of rows the caller's page already holds (property, vehicles, records by id): nothing else is read.
        ["Common/Locks/RecordLockStateResolver.cs"] = 3,
        // An output-log row the request itself prepared, confirmed by its id with the access row that records it.
        ["Common/Audit/AuditWriters.cs"] = 1,
        // The agency's roles, modules, units and assignments, read for the permission checks and scopes themselves.
        ["Roles/AgencyRolePermissions.cs"] = 1,
        ["ModuleAccess/AgencyModules.cs"] = 1,
        ["Organization/UserOrganizationResolver.cs"] = 2,
        // Charge catalog labels for charges on records the caller already read (the catalog is not a restrictable record).
        ["Reports/Standard/StandardReportEvaluators.cs"] = 1,
        ["Reports/Queries/GetDailyActivityQuery.cs"] = 1,
        ["Reports/Builder/BuilderEvaluation.cs"] = 1,
        // A projection's existence check on a link it is projecting (system mode).
        ["ReadModels/RecordReadModelSync.cs"] = 1,
        // An administrator's one-time conversion of the name index's descriptor codes (no restrictable record).
        ["Picklists/Commands/ConvertLegacyDescriptorCodes/ConvertLegacyDescriptorCodesHandler.cs"] = 2,
    };

    private static readonly Regex BareIgnoreQueryFilters = new(@"\.IgnoreQueryFilters\(\s*\)", RegexOptions.Compiled);

    [Fact]
    public void No_handler_lifts_every_query_filter_with_a_bare_IgnoreQueryFilters_unless_listed()
    {
        var found = Sources(path => path.Contains("/DomainEventHandlers/", StringComparison.Ordinal))
            .Select(s => (s.Path, Count: BareIgnoreQueryFilters.Matches(s.Code).Count))
            .Where(s => s.Count > 0)
            .ToDictionary(s => s.Path, s => s.Count, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !BareIgnoreQueryFiltersAllowed.TryGetValue(f.Key, out var allowed) || f.Value > allowed)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A bare IgnoreQueryFilters() lifts the Visibility filter (roadmap 1.3, D18) along with the jurisdiction, agency and "
            + "deleted-record filters. Name the filter the query must reach past, use ReadToDecide for a protective check, or "
            + "add the file to the allow-list with its reason: " + string.Join(", ", unexpected));

        // A listed file that no longer needs its entry is taken off, so the list stays short and true.
        var stale = BareIgnoreQueryFiltersAllowed
            .Where(a => !found.TryGetValue(a.Key, out var count) || count < a.Value)
            .Select(a => $"{a.Key} (listed {a.Value}, found {(found.TryGetValue(a.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these allow-list entries: " + string.Join(", ", stale));
    }

    // ---- 2. Read models read without WhereVisibleTo ----

    /// <summary>
    /// The sets that carry or hang off a restrictable record and have no global Visibility filter: the read models of
    /// incidents, arrests, citations and cases, involvements, the incident-arrest and incident-citation links, and a case's
    /// tasks, activity and filings (whose case is filtered, but which are read by case id).
    /// </summary>
    private static readonly string[] RestrictableSets =
    [
        "IncidentReadModels", "ArrestReadModels", "CitationReadModels", "CaseReadModels", "InvolvementReadModels",
        "IncidentArrestLinkReadModels", "IncidentCitationLinkReadModels", "CaseTasks", "CaseActivities", "CaseFilings",
        // Roadmap 1.17 PR 3: the contacts' read model, which has no filter and keeps the deleted ones; FieldContacts itself
        // carries the Visibility filter, as Incidents does.
        "FieldContactReadModels",
        // Roadmap 1.11 PR 3c (D24): the evidence items carry only the Agency filter; a reader's scope and a restricted report
        // are applied by WhereVisibleTo, so a read that does not apply it decides (a rule's check, answering with a code) or
        // is listed below.
        "EvidenceItems",
        // Roadmap 1.12 PR 6a (D20): the areas a report is in, and what they were before a re-derive, carry only the Agency filter. They say
        // where the report happened, so they are read by the id of a report the caller was found to see, or counted among those. So does the
        // statistics' copy of them (PR 6b).
        "ReportAreaStamps", "ReportAreaStampHistory", "ReportFactAreas",
    ];

    /// <summary>
    /// A use of one of the sets; not the constants class of the same name (<c>Domain.Common.CaseFilings.Draft</c>), nor the entity
    /// (<c>Domain.Entities.Areas.ReportAreaStampHistory</c>).
    /// </summary>
    private static readonly Regex SetUse = new(@"(?<!\b(?:Common|Entities\.Areas))\.(" + string.Join('|', RestrictableSets) + @")\b", RegexOptions.Compiled);

    private static readonly Regex Applies = new(@"\b(WhereVisibleTo|WhereRestrictionsAllow|WhereReadableDeletedOrNot|ReadExpired|ReadHeld)\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// Every file that reads one of <see cref="RestrictableSets"/> in a statement that does not apply the visibility rule,
    /// how many such statements it holds, and why each is safe.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> UnfilteredReadsAllowed = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // System mode (D19): the rebuild repopulates every projection.
        ["Admin/Commands/RebuildReadModels/RebuildReadModelsHandler.cs"] = 8,
        // The rule itself: WhereVisibleTo, WhereReadableDeletedOrNot, ReadExpired and ReadHeld are defined here.
        ["Common/Extensions/AgencyScopeExtensions.cs"] = 3,
        // The audit viewer resolves a record number to its rows' ids and names deleted incidents and field contacts; audit readers see that an
        // access row exists, whatever the record (D17), and its links to records go through WhereRestrictionsAllow. It also
        // reads a filing's incident to decide whether to withhold the row's text (PR 4c), never to show it, and a case task's
        // or activity's case, whose assigned unit may let the reader see the row (owner, 6 December 2026), never to show it. And
        // the report an item of evidence was taken in from, to withhold the rows about evidence of a sealed one (roadmap 1.20), and a sealed
        // report's filings, to keep their rows from being found.
        ["Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = 14,
        // The retention queue tells who manages the field contacts' retention how many expired ones are restricted from them, and nothing else of
        // them (roadmap 1.17, D17); a sealed one never expires, so it is not in the count.
        ["FieldContacts/Queries/FieldContactRetentionQueries.cs"] = 1,
        // Links read only after AgencyRecordAccess.CanAccessOwnerAsync found the incident visible; the linked arrests or
        // citations are then read through WhereVisibleTo.
        ["Arrests/Queries/GetArrestsByIncident/GetArrestsByIncidentHandler.cs"] = 1,
        ["Citations/Queries/GetCitationsByIncident/GetCitationsByIncidentHandler.cs"] = 1,
        // The ids alone of the reports with an entry naming a person (roadmap 4.13); each report is then read through WhereVisibleTo.
        ["Involvements/LastReports.cs"] = 1,
        // Telling users what happened to their work (roadmap 4.4): the event handler reads the task an event is about and writes ids and codes
        // only; the list reads when a task told of is due, for a notice shown only where its case passes OwnRecordLabels.
        ["WorkNotices/WorkNoticeHandler.cs"] = 1,
        ["WorkNotices/WorkNoticeRequests.cs"] = 1,
        // A case's tasks, activity and filings, read by the id of a case the handler or its caller read through the
        // Visibility filter (Cases is filtered by its incident's restrictions), or of a filing reached through one.
        ["Cases/CaseActivityClock.cs"] = 4,
        ["Cases/CaseCommandSupport.cs"] = 1,
        ["Cases/CaseDetailReader.cs"] = 2,
        ["Cases/CaseTaskQueries.cs"] = 1,
        ["Cases/Commands/AssignCase/AssignCaseCommand.cs"] = 1,
        ["Cases/Commands/AssignCaseTask/AssignCaseTaskCommand.cs"] = 1,
        ["Cases/Commands/CancelCaseTask/CancelCaseTaskCommand.cs"] = 1,
        ["Cases/Commands/ChangeCaseTask/ChangeCaseTaskCommand.cs"] = 1,
        ["Cases/Commands/CompleteCaseTask/CompleteCaseTaskCommand.cs"] = 2,
        ["Cases/Commands/LogCaseActivity/LogCaseActivityCommand.cs"] = 1,
        ["Cases/Commands/RecordFilingDecision/RecordFilingDecisionCommand.cs"] = 1,
        ["Cases/Commands/ScreenOutCase/ScreenOutCaseCommand.cs"] = 1,
        ["Cases/Commands/StartCaseFiling/StartCaseFilingCommand.cs"] = 3,
        ["Cases/Commands/StrikeCaseActivity/StrikeCaseActivityCommand.cs"] = 1,
        ["Cases/Filing/CaseDisclosableItems.cs"] = 1,
        ["Cases/Filing/CaseFilingClock.cs"] = 2,
        // When a filing that is closed to the reader was sent and answered, to leave what the product wrote then off a case they were shown (1.20).
        // And the same of filings on arrests that a paper for an inspection leaves out (1.20 PR 7c), whose case the custodian was shown.
        ["Cases/Filing/CaseFilingSeals.cs"] = 2,
        // Which arrests and defendants the filings of an incident name, read to decide whether they are a victim with a pseudonym (roadmap 1.27).
        ["Cases/Filing/CaseFilingPseudonyms.cs"] = 2,
        ["Cases/Filing/CaseFilingSupport.cs"] = 4,
        ["Cases/Filing/FilingPacketBuilder.cs"] = 1,
        ["Cases/Queries/GetCaseFilings/GetCaseFilingsQuery.cs"] = 1,
        ["Printing/Reports/PrintCaseReportCommand.cs"] = 1,
        // The report facts are built in system mode from a case, or a report and its areas (1.12, D24), already read (roadmap
        // 1.21); what a report shows is filtered when it runs (ReportFactVisibility).
        ["Reports/Facts/ReportFactBuilder.cs"] = 3,
        // The areas in the statistics (1.12 PR 6b). AreasIn, for a reader of locations, gives them to be joined by the ids of the records that a
        // report counts, which were read through the reader's visibility; the refresh, in system mode, asks which records are gone; an output for the
        // public, prepared by somebody who reads everything it covers (D37), asks for those of the records it has read, and whether any
        // report of the agency's stands in an area its place has left since, which it answers with yes or no and nothing of the report.
        ["Reports/Facts/ReportFactVisibility.cs"] = 2,
        ["Reports/Facts/ReportFactsWork.cs"] = 1,
        ["Reports/Public/PublicAreas.cs"] = 2,
        // Name merges move every link on every record, as D44 requires, and count what the reviewer is shown through
        // NameMergeLinkView; a name's filings are shown only for incidents read through WhereVisibleTo.
        ["Names/Merging/Commands/MergeNames/MergeNamesHandler.cs"] = 1,
        ["Names/Merging/Commands/UnmergeName/UnmergeNameHandler.cs"] = 1,
        ["Names/Merging/NameMergeLinkView.cs"] = 1,
        // The second read there (roadmap 1.11 PR 5b-2, D17) is of the items on the evidence requests the reader sees an item of: the reports they
        // were taken in from, read only to decide whether the link is withheld for a victim's pseudonym on one of them (1.27).
        ["Names/Merging/Queries/GetNameLinks/GetNameLinksHandler.cs"] = 2,
        // The merge preview counts links per agency the way NameMergeLinkView does (D35): through WhereRestrictionsAllow
        // in a helper, and the record ids it reads come from rows filtered by it.
        ["Names/Merging/Queries/GetNameMergePreview/GetNameMergePreviewHandler.cs"] = 5,
        // The reports a sealed arrest or citation is linked to, and their cases, whoever may see them (roadmap 1.20; 3.3 D25): their rows are
        // written again in the save that seals, as the projections write them, each row twice: once to hold it, once with what was counted. Ids,
        // counts and arrest times go from row to row; nothing is shown. The filings that name the record lead to a case whose arrest was unlinked since.
        ["Incidents/SealedBesideReports.cs"] = 5,
        // D22's access log resolves a filing an export asked for to its incident, to record the open or the refusal; what it
        // reads goes to the audit trail only.
        ["Common/Audit/RestrictedRecordAccessLog.cs"] = 1,
        // A command's scope check (roadmap 1.3, PR 5) reads the case id of a task, activity or filing it names, then reads the
        // case through the Visibility filter: a case the user cannot see is "not found", whatever the part.
        ["Common/Scopes/RecordScopeCheck.cs"] = 3,
        // Evidence (roadmap 1.11 PR 3c, D24: "hold checks, eligibility and the separation rules read past visibility, and answer
        // only with a rule's code"). Intake's one active item per property item (before the save and after a race), and the new
        // item's Add; a tag naming one item for ever (D3); D26's report guard; whether a location holds an item (D10).
        ["Evidence/Items/EvidenceIntakeRequests.cs"] = 3,
        ["Evidence/Items/EvidenceTagNumbers.cs"] = 1,
        // The items of a sealed report, by rules of their own beside WhereVisibleTo (roadmap 1.20): WhereTagOnlyTo and
        // WhereVisibleOrTagOnlyTo, for who may be told the tag, the shelf and "legal hold" (whoever reads one answers with no more), and
        // WhereReportSealedTo, which only says that an item is one. Two statements each: with no agency there is none. And OfSealedReports, asked for a
        // paper alone: whether a request has an item of a sealed report, whoever prints, so that what was typed for both stays off it (3.3 B9).
        ["Evidence/Items/EvidenceItemRules.cs"] = 7,
        ["Evidence/Items/EvidenceReportGuard.cs"] = 1,
        ["Evidence/Locations/EvidenceLocationRequests.cs"] = 1,
        // A count of a storage location (1.11 PR 6, D19) compares every item the system places there, whoever may see it: one left
        // out would go missing with nobody told. Its lines keep the tag; the read shows the rest of an item only through
        // WhereVisibleTo (D24). An audit's independence check answers with a rule's code.
        ["Evidence/Inventories/EvidenceInventoryRequests.cs"] = 2,
        ["Evidence/Inventories/EvidenceInventoryRules.cs"] = 2,
        // A filing sent to the prosecutor holds the evidence (1.11 PR 4a, D11), whoever may see its case: ids and dates only, and a reader is
        // told of the incident it is on only when they see that incident (EvidenceHoldViews, D24). And whether a link between two reports holds
        // an active item, whoever may see the item: yes or no, for D26's guard. And which holds would end with the filings that a court order takes (1.20):
        // the filings' incidents and arrests, and the reports of the items held, by which the order is refused in words the caller may have.
        ["Evidence/Holds/EvidenceHoldFacts.cs"] = 3,
        // The active items whose days count from a record that a court order is to take away, whoever may see them (1.20 PR 4d-1): what goes out is which of
        // the order's own records it is, never the item or the day, and the order is refused.
        ["Evidence/Holds/EvidenceEligibility.cs"] = 1,
        // Whether the property room took in anything of a report family, whoever may see it (roadmap 1.20R, D31): yes or no. Yes keeps the family,
        // which reads as kept with no reason.
        ["Retention/RetentionFacts.cs"] = 1,
        // The items on a disposition request (1.11 PR 5a, D14), whoever may see them: which of them the caller sees decides what they are told
        // and may do (EvidenceDispositionAccess), and an item they do not see is counted, never named. And the open requests a case officer
        // may sign, by the ids of the request and the item.
        ["Evidence/Dispositions/EvidenceDispositionAccess.cs"] = 1,
        ["Evidence/Dispositions/EvidenceDispositionChecks.cs"] = 1,
        // Whether a court order's own page keeps a line from the caller on a report of the items a request asks for (roadmap 1.20 PR 4d-2). It
        // reads every item of the request to find those reports, seen or not: one the caller may not see is what hides the order from them.
        // It answers with order ids alone, the ones to leave out.
        ["Evidence/Dispositions/EvidenceDispositionOrders.cs"] = 1,
        // The caller's own cases' items on open requests, whether or not they see them otherwise: only which requests wait for their sign-off.
        ["Evidence/Dispositions/EvidenceDispositionQueries.cs"] = 1,
        // Whether the agency holds any active item, whoever may see it (1.11 PR 4b, D18): changing its state then needs evidence.manage as
        // well. Yes or no, of no item in particular.
        ["Evidence/EvidenceStateChange.cs"] = 1,
        // Which reports the items of a request came from, to decide whether one hides the person it gives them back to (1.27): the answer
        // withholds more, and names no report.
        ["Evidence/Dispositions/EvidenceRecipients.cs"] = 1,
        // The incident, arrest, citation and field contact read models handed to another user's access as the sources its restriction test looks
        // a record's unit up in, as AppDbContext.Access hands its own: that test decides whether a person an act names may see the
        // item (D24), and nothing of those rows is shown.
        ["Evidence/Items/EvidencePeople.cs"] = 4,
        // The receipt of a hand-off (1.11 PR 7a) reads past the caller's scope the items whose hand-off they recorded themselves:
        // whoever gave an item to a court clerk no longer holds it. The report's restrictions are applied (WhereEvidenceReportAllows).
        ["Evidence/Prints/EvidencePrintRequests.cs"] = 1,
        // The reports of the items one reason was typed for together with the item printed (1.11 PR 7b-1, D21), whoever may see them: a victim of
        // one of them who has a pseudonym is named by it in that reason. Nothing of those items or reports is shown.
        ["Evidence/Prints/PrintEvidenceChain.cs"] = 1,
        // The same for what was typed on a disposition request (1.11 PR 7b-2): the reports of every item it was ever for.
        ["Evidence/Prints/PrintEvidenceDisposition.cs"] = 2,
        // The same for a reporting or arresting officer a save names (post-MVP item 1, D21): the read models are the sources
        // another user's restriction test looks the report's unit up in; it decides whether naming them is refused, and nothing
        // of those rows is shown.
        ["Officers/OfficersOfRecordWriter.cs"] = 4,
        // Whether evidence was taken in on a draft an accepted suggestion made (roadmap 1G.0 PR 5b, D16): the undo is refused, without saying why.
        ["Interfaces/Suggestions/RejectOrUndoSuggestion.cs"] = 1,
        // The demo quota counts the user's own creates of evidence items; nothing is shown.
        ["Common/Behaviors/DemoRateLimitBehavior.cs"] = 2,
        // The copies that left the agency (1.20 PR 4, D30): the filings of an arrest's report, and those that disclosed a narrative or a file of the
        // arrest, for the clerk who can open the arrest. What goes out is the office, the day and the filing's own number: nothing of the case or the report.
        // One read is of the evidence taken in on a record of the order, for the prints of its chain of custody (PR 4d-1): a print is listed under the
        // record's line, to who can open that record, with whom it was for, the day and the print's own number, and nothing of the item.
        ["CourtOrderRegister/CourtOrderCopiesThatLeft.cs"] = 3,
        // Whether a record an order would remove holds evidence in custody, whoever may see the item (1.20 PR 4b, 1.11 D26): yes or no, and the
        // order is refused. The refusal names the line, and says why only to who can open the record. The other read is of
        // the filings that go and are all that holds an item, for the case and the arrest that the refusal's reader has to be able to open.
        ["CourtOrderRegister/CourtOrderEvidence.cs"] = 2,
        // Whether a person has a filing in a case that was found within the caller's reach first, whose page lists its filings to them
        // (1.20 PR 5b): a line on it that names somebody else is refused.
        ["CourtOrderRegister/CourtOrderInvolvements.cs"] = 1,
        // Whether a report or a case on an order to seal carries a filing against somebody else (1.20 PR 7b-1a): the line needs the adviser's
        // instruction, and nothing of the filing is said.
        ["CourtOrderRegister/CourtOrderSealing.cs"] = 1,
        // What closes with a report an order seals, for the custodian of records alone (1.20 PR 7b-1a): the filings are shown under a case
        // found within the caller's reach and counted otherwise, and the items the caller may not see are counted.
        ["CourtOrderRegister/CourtOrderClosesWith.cs"] = 2,
        // Whether a case that an order leaves with the agency has a filing against whoever it takes out of the case's report, and, for the check after a restore, whether one
        // of the case has a filing against them still (1.20 PR 10c). Read in system mode, reduced to the case's and the defendant's ids, and shown to nobody.
        // And whom the filings on a report are against, for the details of an order typed in again (1.20 PR 10e-2): of a report that the caller can open, where they read cases
        // and can open the arrest (WhereArrestOpenTo), reduced to the defendant's id and compared with the name they typed.
        ["CourtOrderRegister/CourtOrderPeopleOut.cs"] = 3,
        // Whose name a filing on a report gives, to find the names on a record an order seals (1.20 PR 7b-1b, B7): the fields of those names are
        // shown to the custodian of records alone, under a line they can open, and are otherwise only compared and cleared.
        ["CourtOrderRegister/CourtOrderNameFields.cs"] = 1,
        // The arrests that the filings of a listed case name (1.20 PR 7c, D19), to find the sealed ones the inspection order does not list: they are left
        // out of the paper, and a custodian of records, who alone finds such an order, is told how many.
        ["CourtOrderRegister/CourtOrderInspection.cs"] = 1,
        // Which arrests the filings on a listed record name and whose they are, and the tag numbers of the evidence on it and beside it (1.20 PR 7c-2, B12): who is left
        // out of the copy for somebody who is not a criminal justice agency, and which numbers its texts withhold. Nothing of a filing or an item goes out.
        ["CourtOrderRegister/CourtOrderPrivateCopyRecords.cs"] = 2,
        // The filings of one case on an inspection order, by the case's own id, after that case and its report were read as the custodian sees them. Every one is read:
        // the paper leaves out one that names an arrest which is not on the order by the arrest it holds.
        ["CourtOrderRegister/CourtOrderPrivateCopyPaper.cs"] = 1,
        // The areas of reports (roadmap 1.12 PR 6a, D20). Written in system mode by the save of a report and by the background job; nothing is shown.
        ["Geofile/ReportAreaStamper.cs"] = 3,
        ["Geofile/ReportStampWork.cs"] = 4,
        // By the id of a report its own handler read through its visibility filter; the counts apply WhereVisibleTo.
        ["Geofile/ReportAreaReader.cs"] = 1,
        // How many reports other boundaries would move, and how many a re-derive goes over: counted by ReportAreaReader.CountVisibleAsync.
        ["Geofile/AreaVersionRequests.cs"] = 1,
        ["Geofile/AreaStampRequests.cs"] = 1,
    };

    /// <summary>The statement around each use of a restrictable set: back to the previous <c>;</c> and on to the next, at its depth.</summary>
    private static IEnumerable<string> UnfilteredStatements(string code)
    {
        foreach (Match match in SetUse.Matches(code))
        {
            var end = match.Index + match.Length;
            for (var depth = 0; end < code.Length; end++)
            {
                var c = code[end];
                if (c is '(' or '{' or '[') depth++;
                else if (c is ')' or '}' or ']' && --depth < 0) break;
                else if (c == ';' && depth == 0) break;
            }

            var start = match.Index;
            for (var depth = 0; start > 0; start--)
            {
                var c = code[start];
                if (c is ')' or '}' or ']') depth++;
                else if (c is '(' or '{' or '[' && --depth < 0) break;
                else if (c == ';' && depth == 0) break;
            }

            var statement = code[start..end];
            if (!Applies.IsMatch(statement))
                yield return statement;
        }
    }

    [Fact]
    public void Every_read_of_a_restrictable_read_model_applies_WhereVisibleTo_unless_listed()
    {
        var found = Sources(path => path.Contains("/DomainEventHandlers/", StringComparison.Ordinal))
            .Select(s => (s.Path, Count: UnfilteredStatements(s.Code).Count()))
            .Where(s => s.Count > 0)
            .ToDictionary(s => s.Path, s => s.Count, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !UnfilteredReadsAllowed.TryGetValue(f.Key, out var allowed) || f.Value > allowed)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A read model has no global query filter, so a read of a restrictable one (incidents, arrests, citations, cases, "
            + "involvements, their links, a case's tasks, activity or filings) must apply WhereVisibleTo(access) (roadmap 1.3, "
            + "D18) or reach its rows through a record the caller can see. Apply it, or add the file to the allow-list with "
            + "the reason it is safe: " + string.Join(", ", unexpected));

        var stale = UnfilteredReadsAllowed
            .Where(a => !found.TryGetValue(a.Key, out var count) || count < a.Value)
            .Select(a => $"{a.Key} (listed {a.Value}, found {(found.TryGetValue(a.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these allow-list entries: " + string.Join(", ", stale));
    }

    // ---- 3. A named lift of the Visibility filter ----

    /// <summary>
    /// Every file that names <c>QueryFilterNames.Visibility</c> in code, how many times, and why: a query that lifts it reads
    /// restricted records whatever the caller qualifies for, so it may only decide, never show (D36), or do a duty that
    /// must reach every record (D44).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> VisibilityLiftsAllowed = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // ReadToDecide itself: incidents, arrests, citations, field contacts, cases and names, read to decide only. And ReadExpired and
        // ReadHeld (roadmap 1.17, D17), which lift it past the reader's own read scope and apply the restrictions themselves.
        ["Common/Extensions/AgencyScopeExtensions.cs"] = 8,
        // A business merged, or its merge undone: the employer rows of every name naming it move, hidden names' included
        // (D15, as D44 for records), and so do the contact rows of every organization naming a merged name (roadmap 1.13,
        // D14); nothing of those names is shown.
        ["Names/Merging/Commands/MergeNames/MergeNamesHandler.cs"] = 2,
        ["Names/Merging/Commands/UnmergeName/UnmergeNameHandler.cs"] = 2,
        // A name a record already holds and keeps unchanged (a protection order's party, a warrant's subject) is found past
        // D15 when the record is saved again, restored or reactivated: keeping it shows the caller nothing of the name.
        ["Names/Merging/ActiveNames.cs"] = 1,
        // How many of the agency's incidents, arrests and citations of the last 12 months name each charge, for the order of
        // its charge pickers (post-MVP item 11): counted past the reader's scopes so the order is the same for everybody, and
        // without any restricted record, for anybody, so it cannot tell a reader what is kept from them. Only a step of ten records or more leaves the class, as a
        // charge's place in the list: no count, date or record.
        ["Charges/Queries/SearchCharges/ChargeUse.cs"] = 3,
        // The numbers of the records sealed to whoever reads the audit log, to know which rows say one of them (roadmap 1.20), and the names whose
        // numbers its rows give: those rows are shown as a sealed record's or as restricted, and nothing read here is shown.
        ["Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = 1,
        // Closing an incident counts linked arrests and citations hidden from the closer, and names neither (WithheldLinkedRecords).
        ["Incidents/Commands/CloseIncident/CloseIncidentHandler.cs"] = 2,
        // The incident print's clearance says "Not shown" rather than "Not cleared" when an arrest hidden from the printer is
        // linked as the arrestee, as CloseIncidentHandler words its refusal, and names nothing of it (post-MVP item 1).
        ["Printing/Reports/PrintIncidentReportCommand.cs"] = 1,
        // A name merge moves the person's links on every record (D44); what the reviewer is told is counted as they see it.
        ["Names/Merging/NameMergeLinkView.cs"] = 1,
        // Whom evidence goes back to (roadmap 1.11 PR 5b-2, D17): the record a name was merged into, and the records merged into it, are followed
        // past the caller's sight by id only. Whoever is found that way is then looked for as the caller sees names, and nothing of the others is shown.
        // And who of the hidden is told to evidence staff all the same (owner, 22 December 2026): somebody on sensitive or internal records alone.
        ["Evidence/Dispositions/EvidenceRecipients.cs"] = 3,
        // A court order's record is found to apply the order to it, whatever the clerk may see (roadmap 1.20).
        ["CourtOrderRegister/CourtOrderCommands.cs"] = 1,
        // A vehicle on any agency's field contact is not deleted and keeps an identifier (roadmap 1.17 PR 4a); the refusal is
        // the one a report gives, and only whether there is one is read.
        ["Vehicles/VehicleRules.cs"] = 1,
        // The "reported stolen by" notice names only the reporting agency (D36).
        ["PropertyItems/PropertyStolenNotices.cs"] = 1,
        // A restriction's change releases the lock of a holder who may no longer see the record, even when the user making
        // it lost sight of the record by it (PR 4c); the record is read for its lock only, and nothing of it is shown.
        ["Restrictions/RecordRestrictionRequests.cs"] = 4,
        // The audit viewers find the incidents an arrest or a field contact is linked to, whatever the reader may see, only to
        // decide whether a row about a part of the arrest, or about the contact, is withheld for a victim pseudonym (roadmap
        // 1.27 PR 3; 1.17 PR 4b); only ids are read.
        ["Admin/Queries/GetAuditLogs/AuditLogPseudonyms.cs"] = 2,
        // The NIBRS check's count of property on an incident's linked arrests and citations (RMS-019, roadmap 1.10N D12): the
        // same for every reader, so past their scope and restrictions; it counts official-role entries, and nothing of those
        // records is read or shown (D15: counts are not reduced).
        ["Incidents/Nibrs/IncidentNibrsProperty.cs"] = 1,
        // A name's change of kind is refused while a NIBRS segment of any agency's incident, a restricted one too, links it
        // or a name merged into it (roadmap 1.13, D2, D17); only ids are read, and the refusal names an incident only when
        // the caller may open it and see the person there.
        ["Incidents/Nibrs/NibrsNameLinkKinds.cs"] = 1,
        // A request that starts a whole report and is sent again finds the report its key made, though the person who saved it can no longer
        // open it, so nothing is saved twice (roadmap 4.13, entry by type, E22): its id and number alone are told, and to that person alone.
        // And the report the request itself just made is found for the parts that follow it, whatever its date or its people made of it.
        ["Incidents/Commands/StartReport/StartReportHandler.cs"] = 2,
        // The numbers the report gave the offenders this request just put on it, for its victims' relationships (roadmap 4.13 PR 9b): the
        // report is the one the request made, in the transaction that made it, and only the numbers of its own offenders are read.
        ["Incidents/Commands/StartReport/StartReportHandler.Parts.cs"] = 1,
        // Whether another user already qualifies for the restrictions of a report they are to be the reporting officer of (post-MVP item 1, D21). The
        // question is theirs, not the saving user's, and only its answer is used.
        ["Officers/OfficersOfRecordWriter.cs"] = 1,
        // The names on a record an order seals, by every way the record names one, and the four fields of those names that a seal can clear
        // (roadmap 1.20 PR 7b-1b, B7): one answer for everybody, since it decides what the seal empties. Shown to the custodian of records
        // alone, under a line of the order that they can open; otherwise compared with what was decided, and cleared.
        ["CourtOrderRegister/CourtOrderNameFields.cs"] = 1,
        // The older descriptions of every name become facts at a start, and an order finds each name its record described by them (roadmap 1.29 PR 2b-1), also a
        // name closed to everybody: one left out would lose what reports said of it, or go on showing what a sealed one gave. It answers with ids and with facts
        // to store, never to a reader: who may see a fact is asked where the facts are read (NameDescriptorFacts.ReadListAsync, NameHistoryReader).
        ["History/NameDescriptorReplay.cs"] = 1,
    };

    private static readonly Regex VisibilityLift = new(@"QueryFilterNames\.Visibility\b", RegexOptions.Compiled);

    [Fact]
    public void Every_named_lift_of_the_Visibility_filter_is_listed_with_its_reason()
    {
        var found = Sources()
            .Select(s => (s.Path, Count: VisibilityLift.Matches(s.Code).Count))
            .Where(s => s.Count > 0 && s.Path != "Abstractions/QueryFilterNames.cs")
            .ToDictionary(s => s.Path, s => s.Count, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !VisibilityLiftsAllowed.TryGetValue(f.Key, out var allowed) || f.Value > allowed)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A query that lifts the Visibility filter reads restricted records whatever the caller qualifies for (roadmap 1.3). "
            + "Use ReadToDecide for a protective check, or add the file to the allow-list with why nothing it reads is shown: "
            + string.Join(", ", unexpected));

        var stale = VisibilityLiftsAllowed
            .Where(a => !found.TryGetValue(a.Key, out var count) || count < a.Value)
            .Select(a => $"{a.Key} (listed {a.Value}, found {(found.TryGetValue(a.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these allow-list entries: " + string.Join(", ", stale));
    }

    // ---- 4. The name index read without the D15 test ----

    /// <summary>
    /// The sets that show entries of the shared name index and have no global Visibility filter (roadmap 1.3, D15, PR 4c
    /// fourth part): the name read model and the duplicate queue's pairs. The <c>Name</c> aggregate carries the Visibility
    /// filter itself, so its reads need nothing.
    /// </summary>
    private static readonly string[] NameIndexSets = ["NameReadModels", "NameDuplicateCandidates"];

    private static readonly Regex NameSetUse = new(@"\.(" + string.Join('|', NameIndexSets) + @")\b", RegexOptions.Compiled);

    private static readonly Regex AppliesNameRule = new(@"\b(WhereVisibleTo|WhereNameAllows)\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// Every file that reads one of <see cref="NameIndexSets"/> in a statement that does not apply the D15 test, how many
    /// such statements it holds, and why each is safe.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> UnfilteredNameReadsAllowed = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // System mode (D19): the rebuild repopulates the name read model.
        ["Admin/Commands/RebuildReadModels/RebuildReadModelsHandler.cs"] = 1,
        // The audit viewer resolves a name's record number to its rows' ids: audit readers see that a row exists (D17), and a
        // row about a name hidden from them is withheld by the same test (RestrictedRowsAsync).
        ["Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = 1,
        // An administrator's one-time conversion of the name index's descriptor codes: every name's codes, nothing shown.
        ["Picklists/Commands/ConvertLegacyDescriptorCodes/ConvertLegacyDescriptorCodesHandler.cs"] = 1,
        // The duplicate scan keeps the jurisdiction's queue in system mode, over the whole index; each reviewer's queue is
        // read through WhereNameAllows.
        ["Names/Duplicates/Commands/ScanNameDuplicates/ScanNameDuplicatesHandler.cs"] = 2,
        // A court order took a detail off a name, in system mode: that name's pairs are matched again on what is left, as the scan
        // matches them, and each reviewer's queue is still read through WhereNameAllows (roadmap 1.20).
        ["Names/Duplicates/MatchesOfRemovedDetails.cs"] = 2,
        // The pairs between two names the merge, its undoing or its preview loaded through the Visibility filter on names,
        // and, on a merge, every open pair of the retired name, which closes whoever may see the other name.
        ["Names/Merging/Commands/MergeNames/MergeNamesHandler.cs"] = 2,
        ["Names/Merging/Commands/UnmergeName/UnmergeNameHandler.cs"] = 1,
        ["Names/Merging/Queries/GetNameMergePreview/GetNameMergePreviewHandler.cs"] = 1,
        // The name matcher's word sets (roadmap 1.14, A2) are candidate ids only, never a row: each caller's own query
        // (the search box's name groups, the Names search and list) filters them through WhereVisibleTo before ranking,
        // counting or reading a row.
        ["Names/Matching/NameSearchMatcher.cs"] = 1,
        // An order names its parties, and a warrant its subject, to every reader of orders or warrants who reads names, a
        // party whose name record is hidden from them as any other (ReadAsNamedOnOrder, Family Code 86.001), so they do not
        // tell whose record is hidden; the name record itself stays not found.
        ["ProtectionOrders/ProtectionOrderPresenter.cs"] = 1,
        ["Warrants/WarrantPresenter.cs"] = 1,
    };

    private static IEnumerable<string> UnfilteredNameStatements(string code) =>
        Statements(code, NameSetUse).Where(statement => !AppliesNameRule.IsMatch(statement));

    /// <summary>The statement around each match of <paramref name="use"/>: back to the previous <c>;</c> and on to the next, at its depth.</summary>
    private static IEnumerable<string> Statements(string code, Regex use)
    {
        foreach (Match match in use.Matches(code))
        {
            var end = match.Index + match.Length;
            for (var depth = 0; end < code.Length; end++)
            {
                var c = code[end];
                if (c is '(' or '{' or '[') depth++;
                else if (c is ')' or '}' or ']' && --depth < 0) break;
                else if (c == ';' && depth == 0) break;
            }

            var start = match.Index;
            for (var depth = 0; start > 0; start--)
            {
                var c = code[start];
                if (c is ')' or '}' or ']') depth++;
                else if (c is '(' or '{' or '[' && --depth < 0) break;
                else if (c == ';' && depth == 0) break;
            }

            yield return code[start..end];
        }
    }

    [Fact]
    public void Every_read_of_the_name_index_applies_the_juvenile_only_rule_unless_listed()
    {
        var found = Sources(path => path.Contains("/DomainEventHandlers/", StringComparison.Ordinal))
            .Select(s => (s.Path, Count: UnfilteredNameStatements(s.Code).Count()))
            .Where(s => s.Count > 0)
            .ToDictionary(s => s.Path, s => s.Count, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !UnfilteredNameReadsAllowed.TryGetValue(f.Key, out var allowed) || f.Value > allowed)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "The name read model and the duplicate queue have no global query filter, so a read of them must apply "
            + "WhereVisibleTo(access) or WhereNameAllows (roadmap 1.3, D15: a name that is only a juvenile subject is hidden "
            + "from a user who may not see it). Apply it, or add the file to the allow-list with the reason it is safe: "
            + string.Join(", ", unexpected));

        var stale = UnfilteredNameReadsAllowed
            .Where(a => !found.TryGetValue(a.Key, out var count) || count < a.Value)
            .Select(a => $"{a.Key} (listed {a.Value}, found {(found.TryGetValue(a.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these allow-list entries: " + string.Join(", ", stale));
    }

    // ---- 5. A name lookup without the pseudonym rule (roadmap 1.14, A1) ----

    /// <summary>The sets a lookup of the name index reads: the name read model and its match keys.</summary>
    private static readonly Regex NameLookupUse = new(@"\.(NameReadModels|NameMatchKeyReadModels)\b", RegexOptions.Compiled);

    /// <summary>The pseudonym rule of every name lookup, applied in the statement (<c>NameSearchScreen.Findable</c>).</summary>
    private static readonly Regex AppliesPseudonymRule = new(@"\.Findable\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// Every file that reads the name index or its keys in a statement that does not apply the pseudonym rule, how many such
    /// statements it holds, and why none of them finds a name by what the caller typed: a victim with a pseudonym in force
    /// is left out of every name search for a caller who may not see the true name (roadmap 1.14, D12, A1), so a lookup by
    /// typed criteria that skipped it would answer differently and tell who is protected.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> NameLookupsWithoutPseudonymRule = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // System mode (D19): the rebuild repopulates the name read model and the keys.
        ["Admin/Commands/RebuildReadModels/RebuildReadModelsHandler.cs"] = 5,
        // The audit viewer resolves a name's record number to its rows' ids, and tests the rows' names for the juvenile-only
        // rule: it finds audit rows, never a name, and its own rules withhold rows (AuditLogPseudonyms).
        ["Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = 2,
        // A record's own people, by the ids the arrest or citation holds: the arrest's and citation's screens keep the true
        // name (the owner's rulings of 6 and 7 December 2026), and the list's suspect filter finds arrests, not names.
        ["Arrests/Queries/ArrestDtoMapper.cs"] = 1,
        ["Arrests/Queries/GetArrestsPage/GetArrestsPageHandler.cs"] = 1,
        ["Arrests/Queries/GetDeletedArrestsPage/GetDeletedArrestsPageQuery.cs"] = 1,
        ["Citations/Queries/CitationDtoMapper.cs"] = 1,
        // The caller's own locks, recent work, pins and recently opened records (with the record each merged name went to, which its
        // own page tells): names by the ids the caller holds, each opened from the record before.
        ["Common/Queries/GetMyLocks/GetMyLocksHandler.cs"] = 1,
        ["Common/Queries/GetMyRecentWork/GetMyRecentWorkHandler.cs"] = 1,
        ["OwnRecords/OwnRecordLabels.cs"] = 2,
        // A protected victim's own duplicate records, by the victim's stored name and never by typed text: their vehicles are
        // hidden with the victim's, and nobody is shown a name (the owner's ruling of 23 December 2026, 1.17).
        ["Printing/VictimVehicles.cs"] = 1,
        // The court order register finds every record of the subject a court named, for the clerk who carries out the order
        // (expunction, nondisclosure): leaving a protected victim out would leave records the court ordered sealed.
        ["CourtOrderRegister/CourtOrderCandidateSearch.cs"] = 1,
        ["CourtOrderRegister/CourtOrderQueries.cs"] = 1,
        // By the ids of the people on a report the order seals, never by typed text; a report with a victim whose name is kept from
        // the caller names nobody (CourtOrderInvolvements.WithheldAsync).
        ["CourtOrderRegister/CourtOrderClosesWith.cs"] = 1,
        // By the ids of the people on the lines the caller may read, and of whoever is taken out by one: a record with a victim whose name is kept from the caller
        // has no such line (CourtOrderRules.ReadableLinesAsync leaves out the withheld ones).
        ["CourtOrderRegister/CourtOrderNamesLeft.cs"] = 1,
        // The possible-matches check on New name (FindNameMatchesQuery, and the create's own check, which the save of a whole new
        // report asks too) shows a protected victim as any other: leaving them out makes every officer who meets them enter a
        // second record, which is not protected
        // (Documents/rulings/1.14.md, 15 December 2026; the 1.14 spec's Risks).
        ["Names/Commands/CreateName/NameCreateGate.cs"] = 1,
        ["Names/Matching/NameMatchFinder.cs"] = 4,
        // The duplicate queue's pairs, by the names each pair holds, for the reviewer who merges them.
        ["Names/Duplicates/Queries/GetNameDuplicateCandidates/GetNameDuplicateCandidatesHandler.cs"] = 1,
        // The name matcher's word sets are candidate ids only: each caller's own query applies the rule before ranking,
        // counting or reading a row (the box's name groups, the Names search and list).
        ["Names/Matching/NameSearchMatcher.cs"] = 3,
        // The name's own page, by id or record number, keeps the true name (the owner's ruling, 1.19 decision 1), and so does
        // its profile's employer list and its organizations (names by the ids the profile holds).
        ["Names/Queries/GetNameById/GetNameByIdHandler.cs"] = 2,
        ["Names/Queries/GetNameByRecordNumber/GetNameByRecordNumberHandler.cs"] = 2,
        ["Names/Queries/GetNameProfile/GetNameProfileHandler.cs"] = 2,
        // An organization's people and a location's organizations (roadmap 1.13, D15, D16): the organization by its id or the
        // location's, and its contacts and employees by the ids its rows hold, each shown as the name's own page shows it,
        // with the row's source screened by the row's own person; the person's profile lists the organizations naming it by
        // the ids those rows hold.
        ["Names/Organizations/People/GetLocationOrganizationsQuery.cs"] = 1,
        ["Names/Organizations/People/GetOrganizationPeopleQuery.cs"] = 1,
        ["Names/Organizations/People/OrganizationPeopleRules.cs"] = 1,
        // A merge's, its undoing's and its preview's counts of organization contact rows (roadmap 1.13, D14): whether the
        // reviewer may see each row's contact, or each organization holding a row, by the ids the rows hold. A count, never a
        // name shown.
        ["Names/Merging/NameMergeLinkView.cs"] = 1,
        // An administrator's one-time conversion of the name index's descriptor codes: every name's codes, nothing shown.
        ["Picklists/Commands/ConvertLegacyDescriptorCodes/ConvertLegacyDescriptorCodesHandler.cs"] = 1,
        // An order's or a warrant's parties, and a record's related people and a vehicle's owners, by the ids the record
        // holds: the record's own screen, under its own rules.
        ["ProtectionOrders/ProtectionOrderPresenter.cs"] = 1,
        ["Relationships/Queries/GetRecordRelationships/GetRecordRelationshipsHandler.cs"] = 4,
        ["Vehicles/Queries/VehicleQueries.cs"] = 2,
        ["Warrants/WarrantPresenter.cs"] = 1,
    };

    /// <summary>
    /// Each read of the name sets whose statement does not apply the rule. The statement runs back to the previous
    /// <c>;</c>, <c>{</c> or <c>}</c> whatever the depth, so a read passed to the rule (<c>screen.Findable(db.NameReadModels…)</c>)
    /// is inside it, and on to the next <c>;</c>.
    /// </summary>
    private static IEnumerable<string> NameLookupsWithoutPseudonymRuleIn(string code)
    {
        foreach (Match match in NameLookupUse.Matches(code))
        {
            var start = code.LastIndexOfAny([';', '{', '}'], match.Index) + 1;
            var end = code.IndexOf(';', match.Index);
            var statement = code[start..(end < 0 ? code.Length : end)];
            if (!AppliesPseudonymRule.IsMatch(statement))
                yield return statement;
        }
    }

    /// <summary>
    /// The Names search by an organization's identifier (roadmap 1.13 PR 3a) finds candidate ids through the name aggregate,
    /// which the scan below does not watch. Like the name matcher's word sets, they only narrow a query that applies the
    /// pseudonym rule, so they are read only through <c>NameSearchCriteria</c>, and only by handlers that apply it.
    /// </summary>
    [Fact]
    public void The_organization_identifier_search_is_read_only_by_handlers_that_apply_the_pseudonym_rule()
    {
        var sources = Sources().ToList();
        Assert.Equal(["Names/Queries/SearchNames/NameSearchCriteria.cs"],
            sources.Where(s => s.Code.Contains("OrganizationIdentifierSearch.NameIdsAsync(", StringComparison.Ordinal)).Select(s => s.Path));
        var callers = sources.Where(s => s.Code.Contains(".IdentifierNameIdsAsync(", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Names/Queries/GetNamesPage/GetNamesPageHandler.cs", "Names/Queries/SearchNames/SearchNamesHandler.cs"],
            callers.Select(s => s.Path).Order(StringComparer.Ordinal));
        Assert.All(callers, s => Assert.Matches(AppliesPseudonymRule, s.Code));
    }

    [Fact]
    public void Every_lookup_of_the_name_index_by_what_the_caller_typed_applies_the_pseudonym_rule_unless_listed()
    {
        var found = Sources(path => path.Contains("/DomainEventHandlers/", StringComparison.Ordinal))
            .Select(s => (s.Path, Count: NameLookupsWithoutPseudonymRuleIn(s.Code).Count()))
            .Where(s => s.Count > 0)
            .ToDictionary(s => s.Path, s => s.Count, StringComparer.Ordinal);

        var unexpected = found
            .Where(f => !NameLookupsWithoutPseudonymRule.TryGetValue(f.Key, out var allowed) || f.Value > allowed)
            .Select(f => $"{f.Key} ({f.Value})")
            .ToList();
        Assert.True(unexpected.Count == 0,
            "A victim with a pseudonym in force is left out of every name search for a caller who may not see the true name "
            + "(roadmap 1.14, D12, A1), so a request that reads NameReadModels or NameMatchKeyReadModels by what the caller "
            + "typed takes ScreenPseudonyms.ForNameSearchAsync and applies its Findable to the query. Apply it, or add the file "
            + "to the list with the reason it finds no name by typed criteria: " + string.Join(", ", unexpected));

        var stale = NameLookupsWithoutPseudonymRule
            .Where(a => !found.TryGetValue(a.Key, out var count) || count < a.Value)
            .Select(a => $"{a.Key} (listed {a.Value}, found {(found.TryGetValue(a.Key, out var c) ? c : 0)})")
            .ToList();
        Assert.True(stale.Count == 0, "Lower or remove these entries: " + string.Join(", ", stale));
    }

    /// <summary>
    /// What a place's names hold compared with a text: the first name's column, the keys of all of them, or the text of one in a statement
    /// that reads <c>LocationPlaceNames</c>.
    /// </summary>
    private static readonly Regex PlaceNameTest = new(
        @"(?:\bCommonPlaceName|\.\s*NameKey|\bLocationPlaceNames\b[^;]*?\.\s*Name)\s*!?\s*(?:\.\s*(?:ToLower|ToUpper|Contains|StartsWith|EndsWith|Equals)\w*\s*\(|==\s*(?!null\b))"
        + @"|\b(?:Like|Contains|Equals)\s*\(\s*\w+\s*\.\s*(?:CommonPlaceName|NameKey)\b(?!\s*\()", RegexOptions.Compiled);

    /// <summary>
    /// Roadmap 1.12 PR 4: a protected person's home that is named for them would answer who lives there to a caller who typed their name,
    /// so a search by a place's name passes its test through <c>PlaceNameScreen</c>. The three files below are the only ones that make such
    /// a test, and hand none on without the screen; every search of locations, and every match of one by a name, takes its tests from them.
    /// The screen itself finds the places that a copied address says, to decide what is left out of it.
    /// </summary>
    [Fact]
    public void A_places_names_are_searched_only_through_the_screen_for_protected_people()
    {
        var found = Sources().Where(s => s.Path != "Release/Pseudonyms/ScreenPseudonyms.PlaceNames.cs" && PlaceNameTest.IsMatch(s.Code)).ToList();
        const string finder = "Locations/LocationMatchFinder.cs";
        Assert.Equal([finder, "Locations/Queries/LocationFilters.cs", "Search/Sources/LocationSearchSource.cs"], found.Select(s => s.Path).Order(StringComparer.Ordinal));
        // The match finder compares whole names by their keys, which every name has a row of.
        Assert.All(found.Where(s => s.Path != finder), s => Assert.Matches(@"\.ByFirstName\s*\(", s.Code));
        // The rows of the names are read through the screen too, never from their table.
        Assert.All(found, s => Assert.Matches(@"\.Names\(db\)", s.Code));
        Assert.All(found, s => Assert.DoesNotContain("LocationPlaceNames", s.Code));

        Assert.Matches(PlaceNameTest, "l => l.CommonPlaceName != null && l.CommonPlaceName.ToLower().Contains(text)");
        Assert.Matches(PlaceNameTest, "l => l.CommonPlaceName == typed");
        Assert.Matches(PlaceNameTest, "n => EF.Functions.Like(n.NameKey, pattern, SearchText.Escape)");
        Assert.Matches(PlaceNameTest, "n => n.NameKey != null && n.NameKey.Contains(key)");
        Assert.Matches(PlaceNameTest, "n => n.NameKey == key");
        Assert.Matches(PlaceNameTest, "n => keys.Contains(n.NameKey)");
        Assert.Matches(PlaceNameTest, "db.LocationPlaceNames.Where(n => n.Name.ToLower().Contains(text));");
        Assert.DoesNotMatch(PlaceNameTest, "l => l.CommonPlaceName != null");
        Assert.DoesNotMatch(PlaceNameTest, "db.LocationPlaceNames.Where(n => ids.Contains(n.LocationId)).Select(n => new { n.LocationId, n.Name, n.NameKey });");
    }

    // ---- An agency's hazard notes on places ----

    private static readonly Regex HazardNoteRead = new(@"\.PremiseNotes\b(?!;)", RegexOptions.Compiled);

    /// <summary>
    /// A hazard note is its agency's own: it can hold a gate code, or say what one agency thinks of a household (roadmap 1.12, D17). It is on its
    /// own page and never on a print, an export, a search's row or a public output (the review queue says only that one is due); and other agencies read it in one place, which asks what its
    /// agency shares. A new reader is listed here with its reason.
    /// </summary>
    [Fact]
    public void An_agencys_hazard_notes_are_read_where_they_are_listed_and_past_the_agency_filter_in_one_place()
    {
        var readers = Sources().Where(s => HazardNoteRead.IsMatch(s.Code)).ToList();
        Assert.Equal(
        [
            // Written, reviewed and removed, by the agency that owns it.
            "Locations/PremiseNotes/PremiseNoteCommands.cs",
            // The place's own list of them.
            "Locations/PremiseNotes/PremiseNoteQueries.cs",
            // Other agencies': the kind, the remarks, the review day and the agency's name, where the agency shares them.
            "Locations/PremiseNotes/SharedPremiseNotes.cs",
            // Whether one of the agency's own at a place is past its review day, and nothing it says.
            "Locations/Queries/GetLocationReviewQueue/GetLocationReviewQueueHandler.cs",
        ], readers.Select(s => s.Path).Order(StringComparer.Ordinal));

        Assert.Equal("Locations/PremiseNotes/SharedPremiseNotes.cs",
            Assert.Single(readers, s => s.Code.Contains("IgnoreQueryFilters", StringComparison.Ordinal)).Path);
    }

    [Fact]
    public void The_scan_finds_an_unfiltered_read_and_passes_a_filtered_one()
    {
        Assert.Single(NameLookupsWithoutPseudonymRuleIn("var rows = await db.NameReadModels.AsNoTracking().WhereVisibleTo(access).ToListAsync();"));
        Assert.Single(NameLookupsWithoutPseudonymRuleIn("var keys = db.NameMatchKeyReadModels.Where(k => k.LastNameKey == key);"));
        Assert.Empty(NameLookupsWithoutPseudonymRuleIn("var rows = await screen.Findable(db.NameReadModels.WhereVisibleTo(access)).ToListAsync();"));
        Assert.Single(UnfilteredNameStatements("var rows = await db.NameReadModels.AsNoTracking().Where(x => x.Id == id).ToListAsync();"));
        Assert.Empty(UnfilteredNameStatements("var rows = await db.NameReadModels.AsNoTracking().WhereVisibleTo(access).ToListAsync();"));
        Assert.Empty(UnfilteredNameStatements("var pairs = db.NameDuplicateCandidates.WhereNameAllows(access, c => c.FirstNameId);"));
        // The test of the test: a rule that never fires proves nothing.
        Assert.Single(UnfilteredStatements("var rows = await db.IncidentReadModels.AsNoTracking().Where(x => x.Id == id).ToListAsync();"));
        Assert.Empty(UnfilteredStatements("var rows = await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access).ToListAsync();"));
        Assert.Empty(UnfilteredStatements("var draft = status == Domain.Common.CaseFilings.Draft;"));
        Assert.Single(BareIgnoreQueryFilters.Matches("db.Incidents.IgnoreQueryFilters().Where(x => true)"));
        Assert.Empty(BareIgnoreQueryFilters.Matches("db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete])"));
    }
}

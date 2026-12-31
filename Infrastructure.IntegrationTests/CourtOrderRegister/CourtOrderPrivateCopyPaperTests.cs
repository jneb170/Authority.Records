using System.Globalization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The paper of a sealed record for a person who is not a criminal justice agency (roadmap 1.20 PR 7c-2; decision D19 and amendment B12 (2) of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): what each kind of record prints, that nothing else that is kept of it or of anybody on it does, when it is
/// refused, and what is logged of it.
/// </summary>
public sealed class CourtOrderPrivateCopyPaperTests : CourtOrderPrivateCopyHarness
{
    /// <summary>One record of each kind, of the same person, with everything on it that the paper has a place for.</summary>
    private sealed record Whole(Record Of, Guid CitationId, Guid CaseId)
    {
        public (string Type, Guid Id)[] Records =>
        [
            (CourtOrders.ArrestRecord, Of.ArrestId), (CourtOrders.CitationRecord, CitationId), (CourtOrders.IncidentRecord, Of.IncidentId), (CourtOrders.CaseRecord, CaseId),
        ];
    }

    private async Task<Whole> WholeAsync()
    {
        var r = await SceneAsync("11A");
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Witness");
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        var victimId = await AdultAsync("Harbinger", "Odalys");
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("NameId", victimId), ("VictimType", "I"));
        await Send(new RecordVictimPseudonymCommand(await PutOnReportAsync(r.IncidentId, victimId, "Victim"), "Jordan Pine", VictimPseudonyms.SexOffense, null, Today.AddDays(-20)));
        await TellAsync(r.IncidentId, "First report", "Orson Vexley saw Wrenna Hollowbrook with Odalys Harbinger there.");
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var citationId = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        var place = await CreateLocationAsync("Larkspur Ln");
        var charge = await ChargeAsync();
        await using (var db = CreateDb())
        {
            db.AddRange(new ArrestChargeLink(JurisdictionId, r.ArrestId, charge, UserA), new CitationChargeLink(JurisdictionId, citationId, charge, UserA),
                new IncidentChargeLink(JurisdictionId, r.IncidentId, charge, UserA));
            await db.SaveChangesAsync();
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, place));
            await db.Citations.Where(c => c.Id == citationId).ExecuteUpdateAsync(s => s.SetProperty(c => c.LocationId, place));
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.LocationId, place));
        }
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("Answer", ArrestCustodyAnswers.JuvenileFacility), ("BookedAtUtc", DaysAgo(30, 17)), ("ReleasedAtUtc", DaysAgo(29, 17)));
        await PlantAsync("CitationOffenseDetails", ("CitationId", citationId), ("ViolationSection", "545.351"), ("SpeedMph", 61), ("ZoneMph", 45),
            ("OccurredAtText", "900 block of Larkspur"), ("NarrativeOtherViolations", "No insurance shown."));
        await PlantAsync("CitationOfficerProfiles", ("CitationId", citationId), ("OfficerName", "Tamsin Okonkwo"), ("Title", "Officer"), ("BadgeOrIdentifier", "4417"));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        await using (var db = CreateDb())
            await db.Cases.Where(c => c.Id == caseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.DispositionReason, "Handed to the prosecutor."));
        return new Whole(r, citationId, caseId);
    }

    private static DateTime DaysAgo(int days, int hour) => DateTime.UtcNow.Date.AddDays(-days).AddHours(hour);

    /// <summary>The papers of these records, in their order, each under its own number.</summary>
    private async Task<List<RecordReport>> PapersAsync(Guid orderId, IEnumerable<(string Type, Guid Id)> records)
    {
        var papers = new List<RecordReport>();
        foreach (var (_, id) in records)
            papers.Add(await PaperAsync(orderId, id));
        return papers;
    }

    private static string AllOf(IEnumerable<RecordReport> papers) => string.Join('\n', papers.SelectMany(Lines));

    // ---- What each kind of record prints ----

    [Fact]
    public async Task Each_kind_of_record_prints_what_it_says_of_its_person_and_nothing_else()
    {
        var w = await WholeAsync();
        var orderId = await ReadyAsync(w.Of.NameId, w.Records);

        var papers = await PapersAsync(orderId, w.Records);

        var order = await GetAsync(orderId);
        string Day(int daysAgo) => DateTime.UtcNow.Date.AddDays(-daysAgo).ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
        string AsShown(DateTime utc) => new AsAgencyTime(utc).ToString();
        string[] Cover(string record) =>
        [
            "# Inspection of a sealed record", $"Agency's order number: {order.Number}", "Order: Order allowing inspection of sealed juvenile records",
            "Authority: Family Code sec. 58.260", $"Court: {Court}", "Cause number: JV-2026-0091", $"Printed for: {Inspector}",
            "Named in the order as: A person named in the order, on the petition of the person the records are about (sec. 58.260(a)(1))",
            $"Last day of the inspection: {Today.AddDays(30).ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}", $"Record: {record}",
            "This record is sealed by court order. It was printed for the person named above to inspect under that order, and for no other use.",
            CourtOrderPrivateCopyPaper.NotShown,
        ];
        string[] person = ["Person: Quillfeather, Marlowe", $"Date of birth: {Born.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)}"];
        const string charge = "| CRIMINAL TRESPASS | PC 30.05(d)(1) | Class B misdemeanor";

        // The first page is the same for every one of them but for the record's own name.
        Assert.Equal(["Arrest AR-26-CO1", "Citation CT-26-7C2", "Incident 26-H00001", "Case on incident 26-H00001"], papers.Select(p => p.RecordLabel));
        Assert.All(papers, p => Assert.Equal(Cover(p.RecordLabel), LinesOf(p.Sections[0])));
        Assert.All(papers, p => Assert.Equal(
            ("Sealed record printed under an inspection order", $"Sealed by court order. Printed for inspection by {Inspector} under court order {order.Number}. Not for any other use. Contains juvenile information.",
                Inspector, 0),
            (p.Title, p.Header.Marking, p.Header.Recipient, p.NotIncluded.Count)));

        string[] Body(int at) => [.. papers[at].Sections.Skip(1).SelectMany(LinesOf)];
        Assert.Equal(
            [
                "# Arrest", "Arrest number: AR-26-CO1", "Record: 10000", "Status: Draft", $"Arrested: {Day(30)} 10:00 {Zone(30)}", "Location: 100 Larkspur Ln, Austin",
                "Arresting officer: Unnamed user", .. person, "Where the person went: Taken to juvenile detention or intake", $"Booked at: {AsShown(DaysAgo(30, 17))}",
                $"Handed over at: {AsShown(DaysAgo(29, 17))}",
                "# Charges", "|| Charge | Statute | Level | Counts", charge + " | 1",
                "# Narratives", "## Narrative: Custody", "Transported without incident.",
            ], Body(0));
        Assert.Equal(
            [
                "# Citation", "Citation number: CT-26-7C2", "Record: 10000", "Status: Pending", $"Issued: {Day(30)} 12:00 {Zone(30)}", "Location: 100 Larkspur Ln, Austin",
                "Occurred at: 900 block of Larkspur", "Officer: Tamsin Okonkwo, Officer, 4417", .. person, "Section: 545.351", "Speed: 61 mph", "Zone: 45 mph",
                "## Description", "Speeding on Larkspur", "## Other violations", "No insurance shown.",
                "# Charges", "|| Charge | Statute | Level", charge,
            ], Body(1));
        Assert.Equal(
            [
                "# Incident", "Incident number: 26-H00001", "Record: 10000", "Status: Open", $"Occurred: {AsShown(Occurred)}", "Location: 100 Larkspur Ln, Austin",
                "## Description", "Entry through the back window.",
                "# Persons", "|| Role | Name", "| Suspect | Quillfeather, Marlowe", "| Victim | Jordan Pine", "| Witness | Vexley, Orson",
                "# Offenses and charges", "|| Charge | Statute | Level", charge, "|| NIBRS offense | Code | Attempted or completed", "| Rape | 11A | ",
                "# Narratives", "## Narrative: First report", $"Orson Vexley saw {CourtOrderTexts.Mark} with [Jordan Pine] there.",
            ], Body(2));
        var opened = await FirstAsync(db => db.Cases.Where(c => c.Id == w.CaseId).Select(c => c.OpenedAtUtc));
        var filed = await FirstAsync(db => db.CaseFilings.Where(f => f.CaseId == w.CaseId).Select(f => f.FiledAtUtc!.Value));
        Assert.Equal(
            [
                "# Case", "Incident: 26-H00001", "Status: Pending: prosecution", $"Opened: {AsShown(opened)}", "## Summary", "Entry through the back window.",
                "## Disposition reason", "Handed to the prosecutor.",
                "# Prosecutor filings", "|| Office | Status | Filed | Decision", $"| District Attorney | Filed, awaiting decision | {AsShown(filed)} | ",
            ], Body(3));
        // A draft says that it is one, and an open report or a case has no such mark.
        Assert.Equal(["DRAFT", "DRAFT", null, null], papers.Select(p => p.Watermark));
    }

    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    private static string Zone(int daysAgo) => Central.IsDaylightSavingTime(DateTime.UtcNow.Date.AddDays(-daysAgo).AddHours(12)) ? "CDT" : "CST";

    private readonly record struct AsAgencyTime(DateTime Utc)
    {
        public override string ToString()
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(Utc, DateTimeKind.Utc), Central);
            return $"{local.ToString("MM/dd/yyyy HH:mm", CultureInfo.InvariantCulture)} {(Central.IsDaylightSavingTime(local) ? "CDT" : "CST")}";
        }
    }

    private async Task<T> FirstAsync<T>(Func<Shared.Infrastructure.Persistence.AppDbContext, IQueryable<T>> rows)
    {
        await using var db = CreateDb();
        return await rows(db).FirstAsync();
    }

    [Fact]
    public async Task A_part_with_nothing_in_it_is_not_there_whether_nothing_was_written_or_it_was_left_off()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "Transported without incident.", "Custody of the person");
        var bare = await ArrestAsync("AR-26-BARE", "Ambervale", "Linnet", Born);
        var orderId = await SaidAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        var review = await ReviewAsync(orderId);
        foreach (var text in review.Texts)
            await Send(Answer(orderId, review, text, text.Field == "Content" ? CourtOrderTexts.PrintNone : CourtOrderTexts.PrintWhole));
        await OpenAsync(orderId);

        var leftOff = await PaperAsync(orderId, r.ArrestId);
        var never = await PaperAsync(await ReadyAsync(bare.NameId, (CourtOrders.ArrestRecord, bare.ArrestId)), bare.ArrestId);

        // Not even the title of a narrative whose text was left off, which alone would say that there is one.
        Assert.Equal([PrintSections.Front, PrintSections.Front], leftOff.Sections.Select(s => s.Code));
        Assert.Equal(leftOff.Sections.Select(s => s.Code), never.Sections.Select(s => s.Code));
        Assert.DoesNotContain("Custody of the person", AllOf([leftOff]), StringComparison.Ordinal);
        Assert.Equal(LabelsOf(never), LabelsOf(leftOff));

        static IEnumerable<string> LabelsOf(RecordReport paper) => Lines(paper).Where(l => l.Contains(": ", StringComparison.Ordinal)).Select(l => l[..l.IndexOf(": ", StringComparison.Ordinal)]);
    }

    [Fact]
    public async Task A_supplement_nobody_approved_says_so_and_no_narrative_says_who_wrote_it_or_when()
    {
        var r = await SceneAsync();
        await TellAsync(r.IncidentId, "First report", "The window was open.");
        await TellAsync(r.IncidentId, "Follow-up", "The glass was swept up.");
        await using (var db = CreateDb())
        {
            var second = await db.Narratives.Where(n => n.Title == "Follow-up").Select(n => n.Id).SingleAsync();
            await db.NarrativeLinks.Where(l => l.NarrativeId == second)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.IsSupplement, true).SetProperty(l => l.ReviewStatus, ReviewStatuses.Pending));
        }

        var paper = await PaperAsync(await ReadyAsync(await SubjectOnAsync(r), (CourtOrders.IncidentRecord, r.IncidentId)), r.IncidentId);

        Assert.Equal(["# Narratives", "## Narrative: First report", "The window was open.", "## Supplement: Follow-up (Not approved)", "The glass was swept up."],
            LinesOf(paper.Sections.Single(s => s.Code == PrintSections.Narratives)));
    }

    [Fact]
    public async Task The_statement_of_an_affidavit_is_on_no_copy()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "I swear that it was so.", "Statement of probable cause");
        var statement = await FirstAsync(db => db.Narratives.Select(n => n.Id));
        await PlantAsync("ArrestAffidavits", ("ArrestId", r.ArrestId), ("NarrativeId", statement));

        var printed = await PrintedAsync(r.NameId, CourtOrders.ArrestRecord, r.ArrestId);

        Assert.DoesNotContain("I swear", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("Statement", printed, StringComparison.Ordinal);
    }

    /// <summary>Puts the person the arrest is of on the report, so that a report alone can be said to be theirs.</summary>
    private async Task<Guid> SubjectOnAsync(Record r)
    {
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        return r.NameId;
    }

    // ---- What no copy has ----

    /// <summary>What a paper prints of the columns that can hold words, and why each may be there.</summary>
    private static readonly string[] MayBePrinted =
    [
        // The record's own number, and where it was, from the copies that its page and the review read.
        "ArrestReadModels.ArrestNum", "CitationReadModels.CitationNum", "IncidentReadModels.IncidentNum",
        "LocationReadModels.City", "LocationReadModels.CrossStreetName", "LocationReadModels.StreetAddress", "LocationReadModels.StreetNumber",
        // The names of the person, of an adult who is no victim, and the pseudonym of somebody who is.
        "Names.FirstName", "Names.LastOrBusinessName", "Names.MiddleName", "Vexley.FirstName", "Vexley.LastOrBusinessName", "Vexley.MiddleName", "VictimPseudonyms.Pseudonym",
        // Read and answered by a custodian.
        "Citations.Description", "Incidents.Description", "Cases.DispositionReason", "Narratives.Title", "Narratives.Content",
        "CitationOffenseDetails.OccurredAtText", "CitationOffenseDetails.NarrativeOtherViolations",
        // Typed, short, and looked through by the system.
        "CitationOffenseDetails.ViolationSection", "CitationOfficerProfiles.OfficerName", "CitationOfficerProfiles.Title", "CitationOfficerProfiles.BadgeOrIdentifier",
        // A user of the agency.
        "OfficersOfRecord.Name", "OfficersOfRecord.BadgeNumber",
        // Codes, printed as their labels.
        "ArrestCustodies.Answer", "Cases.Disposition", "CaseFilings.DeclineReason",
    ];

    /// <summary>
    /// Every column that can hold words, of every table the catalog ties to one of the four records, holds a word of its own; so does every one of the name records of
    /// everybody on them. A field that a later change adds to a copy, or a table that a later change ties to a record, fails here until somebody decides that it may be printed.
    /// </summary>
    [Fact]
    public async Task Nothing_that_is_kept_with_the_records_or_of_anybody_on_them_is_printed_but_what_is_listed_here()
    {
        var w = await WholeAsync();
        await AddFileAsync(AttachmentOwnerTypes.Arrest, w.Of.ArrestId);
        var planted = await PlantWordsAsync(w);
        // The words reach far: a catalog that ties less to a record than this would make the rest of the test say little.
        var tables = planted.Select(p => p.Column.Split('.')[0]).Distinct().Count();
        Assert.True(tables >= 80, $"{tables} tables");
        Assert.True(planted.Count >= 500, $"{planted.Count} words");

        var printed = AllOf(await PapersAsync(await ReadyAsync(w.Of.NameId, w.Records), w.Records));

        // Joined, so that a difference names every column.
        Assert.Equal(string.Join('\n', MayBePrinted.Order(StringComparer.Ordinal)),
            string.Join('\n', planted.Where(p => printed.Contains(p.Word, StringComparison.OrdinalIgnoreCase)).Select(p => p.Column).Distinct().Order(StringComparer.Ordinal)));
    }

    private const int WordLength = 8;

    /// <summary>A word of letters alone: a paper leaves out what has figures in it where a name goes.</summary>
    private static string WordOf(int number) => $"Qz{string.Concat(number.ToString("D5", CultureInfo.InvariantCulture).Select(figure => (char)('a' + figure - '0')))}w";

    /// <summary>
    /// Not a column that somebody types words into: one that is too short for a word, one that says what a row is or what it belongs to, and the two code lists of the
    /// crime data that are read as such.
    /// </summary>
    private static bool HoldsNoWords(IProperty column) =>
        column.GetMaxLength() < WordLength || column.Name is "OffenseCode" or "Relationships"
        || new[] { "Type", "Status", "Role", "ZoneId" }.Any(end => column.Name.EndsWith(end, StringComparison.Ordinal));

    private async Task<List<(string Column, string Word)>> PlantWordsAsync(Whole w)
    {
        await using var db = CreateDb();
        var model = db.Model.GetEntityTypes().Where(t => t.GetTableName() is not null).ToLookup(t => t.GetTableName()!, StringComparer.Ordinal);
        var ids = new Dictionary<string, List<Guid>>(StringComparer.Ordinal)
        {
            ["Arrests"] = [w.Of.ArrestId], ["Citations"] = [w.CitationId], ["Incidents"] = [w.Of.IncidentId], ["Cases"] = [w.CaseId],
            ["Names"] = await db.Names.Select(n => n.Id).ToListAsync(),
        };
        async Task<List<Guid>> InAsync(string table, string column) =>
            await db.Database.SqlQueryRaw<Guid>($"SELECT \"{column}\" AS \"Value\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL").ToListAsync();

        // What is shared first (a narrative, a photo, a file), then whatever goes with a row that is there: one row for each of the records, where the scene made none.
        foreach (var shared in CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.Shared).Select(s => s.Table))
        {
            if ((await InAsync(shared, "Id")).Count == 0)
                await PlantAsync(shared);
            ids[shared] = await InAsync(shared, "Id");
        }
        var left = CourtOrderStoreCatalog.All.Where(s => !ids.ContainsKey(s.Table) && s.Keys.Any(k => k.Rule == CourtOrderKeyRule.GoesWith)
            && s.Table is not ("JuvenileOnlyNameRecords" or "RestrictedRecords") // a row there leaves the person out, and an adult has to be on the paper with their fields full of words
            && s.Class is CourtOrderStoreClass.PartOf or CourtOrderStoreClass.Link or CourtOrderStoreClass.SourcedDetail).ToList();
        for (var isMore = true; isMore;)
        {
            isMore = false;
            foreach (var store in left.ToList())
            {
                var keys = store.Keys.Where(k => k.Rule == CourtOrderKeyRule.GoesWith && k.Of.Any(ids.ContainsKey)).ToList();
                if (keys.Count == 0)
                    continue;
                (isMore, _) = (true, left.Remove(store));
                var key = keys[0];
                var there = await InAsync(store.Table, key.Column);
                foreach (var (table, id) in key.Of.Where(ids.ContainsKey).SelectMany(t => ids[t].Select(id => (t, id))).Where(x => !there.Contains(x.id)).ToList())
                    await PlantAsync(store.Table, [
                        (key.Column, id), .. keys.Skip(1).Select(k => (k.Column, (object?)ids[k.Of.First(ids.ContainsKey)][0])),
                        .. model[store.Table].SelectMany(t => t.GetProperties()).Where(p => p.Name is "OwnerType" or "RecordType").Select(p => (p.Name, (object?)table.TrimEnd('s'))),
                        // Nobody lives where another does, or was born as late as a child: whoever leads to a child is left out with them.
                        .. model[store.Table].SelectMany(t => t.GetProperties()).Where(p => p.Name == "LocationId").Select(p => (p.Name, (object?)Guid.NewGuid())),
                        .. model[store.Table].SelectMany(t => t.GetProperties()).Where(p => p.Name == "DateOfBirth").Select(p => (p.Name, (object?)new DateTime(1979, 9, 1))),
                    ]);
                ids[store.Table] = model[store.Table].Any(t => t.FindProperty("Id")?.ClrType == typeof(Guid)) ? await InAsync(store.Table, "Id") : [];
            }
        }

        var words = new List<(string, string)>();
        var people = await db.Names.ToDictionaryAsync(n => n.Id.ToString("D"), n => n.Id == w.Of.NameId ? "Names" : n.LastOrBusinessName, StringComparer.OrdinalIgnoreCase);
        foreach (var table in ids.Keys.Concat(CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.Copy).Select(s => s.Table)).Distinct())
        {
            var columns = model[table].SelectMany(t => t.GetProperties().Where(p => p.ClrType == typeof(string) && p.GetValueConverter() is null && !p.IsKey() && !p.IsForeignKey() && !HoldsNoWords(p))
                .Select(p => p.GetColumnName(StoreObjectIdentifier.Table(table, t.GetSchema()))!)).Distinct().ToList();
            if (columns.Count == 0)
                continue;
            foreach (var row in await db.Database.SqlQueryRaw<long>($"SELECT rowid AS \"Value\" FROM \"{table}\"").ToListAsync())
            {
                var of = table == "Names" ? people[(await db.Database.SqlQueryRaw<string>($"SELECT \"Id\" AS \"Value\" FROM \"Names\" WHERE rowid = {row}").ToListAsync())[0]] : table;
                var typed = columns.Select((column, at) => (Column: column, Word: WordOf(words.Count + at))).ToList();
                await db.Database.ExecuteSqlRawAsync($"UPDATE \"{table}\" SET {string.Join(", ", typed.Select(t => $"\"{t.Column}\" = '{t.Word}'"))} WHERE rowid = {row}");
                words.AddRange(typed.Select(t => ($"{of}.{t.Column}", t.Word)));
            }
        }
        return words;
    }

    // ---- Everybody else on the records ----

    [Theory]
    [InlineData("Suspect", true)]
    [InlineData("Victim", true)]
    [InlineData("Witness", true)]
    [InlineData("Witness", false)] // nobody recorded how old they were
    public async Task Another_juvenile_or_somebody_of_no_known_age_is_nowhere_on_any_of_the_papers(string role, bool isBirthKnown)
    {
        var w = await WholeAsync();
        var born = Born.AddDays(120);
        var child = await CreateNameAsync("Dunmorrow", "Isolde", isBirthKnown ? born : null, phone: "5125550147");
        await PutOnReportAsync(w.Of.IncidentId, child, role);
        await Send(new SaveNameAliasCommand(child, null, null, "Tamsworth", "Birdie", null));
        // A date of birth that no record has is for the custodian to mark.
        var text = $"Isolde Dunmorrow, called Birdie Tamsworth, {(isBirthKnown ? $"born {born:MM/dd/yyyy}, " : "")}at 512-555-0147.";
        await TellAsync(w.Of.IncidentId, "What Dunmorrow said", text);
        await TellArrestAsync(w.Of.ArrestId, text, "Isolde");
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == w.Of.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.Description, text));
            await db.Citations.Where(c => c.Id == w.CitationId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Description, text));
            await db.Cases.Where(c => c.Id == w.CaseId).ExecuteUpdateAsync(s => s.SetProperty(c => c.DispositionReason, text));
            await db.CitationOffenseDetails.ExecuteUpdateAsync(s => s.SetProperty(d => d.NarrativeOtherViolations, text).SetProperty(d => d.OccurredAtText, "Isolde Dunmorrow's house")
                .SetProperty(d => d.ViolationSection, "Dunmorrow"));
            await db.CitationOfficerProfiles.ExecuteUpdateAsync(s => s.SetProperty(o => o.OfficerName, "Isolde Dunmorrow"));
            // The arrest's own copy of its person is the child's, as after the arrest was moved from their record.
            await db.Database.ExecuteSqlAsync($"UPDATE \"ArrestNameSnapshots\" SET \"LastOrBusinessName\" = 'Dunmorrow', \"FirstName\" = 'Isolde'");
        }

        var printed = AllOf(await PapersAsync(await ReadyAsync(w.Of.NameId, w.Records), w.Records));

        Assert.All(new[] { "Isolde", "Dunmorrow", "Birdie", "Tamsworth", $"{born:MM/dd/yyyy}", "0147" }, word => Assert.DoesNotContain(word, printed, StringComparison.OrdinalIgnoreCase));
        // A short value that says who it was is gone with its line, as nobody read how the rest of it sounds.
        Assert.DoesNotContain("Officer: ", printed.Replace("Arresting officer: ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("Section: ", printed, StringComparison.Ordinal);
        Assert.Contains(CourtOrderTexts.Mark, printed, StringComparison.Ordinal);
        Assert.Equal(["| Suspect | Quillfeather, Marlowe", "| Victim | Jordan Pine", "| Witness | Vexley, Orson"], printed.Split('\n').Where(l => l.StartsWith("| ", StringComparison.Ordinal))
            .Where(l => l.StartsWith("| Suspect", StringComparison.Ordinal) || l.StartsWith("| Victim", StringComparison.Ordinal) || l.StartsWith("| Witness", StringComparison.Ordinal)));
        Assert.Contains("Person: Quillfeather, Marlowe", printed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("11A", "| Victim | ")]
    [InlineData("13B", "| Victim | ")] // nobody said that it is no family violence
    [InlineData("23H", "| Victim | Harbinger, Odalys")]
    public async Task A_victim_whom_the_law_protects_is_there_by_role_alone(string offense, string row)
    {
        var r = await SceneAsync(offense);
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys", "5125550162"), "Victim");
        await TellAsync(r.IncidentId, "First report", "Odalys Harbinger called from 512-555-0162.");

        var printed = await PrintedAsync(await SubjectOnAsync(r), CourtOrders.IncidentRecord, r.IncidentId);

        Assert.Equal(row, Assert.Single(printed.Split('\n'), l => l.StartsWith("| Victim", StringComparison.Ordinal)));
        Assert.Contains($"{(row.EndsWith("Odalys", StringComparison.Ordinal) ? "Odalys Harbinger" : "[Victim]")} called from {CourtOrderTexts.Mark}.", printed, StringComparison.Ordinal);
        Assert.DoesNotContain("0162", printed, StringComparison.Ordinal);
    }

    /// <summary>
    /// What was taken back says nothing any more of who was a suspect, a word is no number, and a relative called Parent has a family name: decided for the texts, and the
    /// rows and the officer of the paper go by the same.
    /// </summary>
    [Fact]
    public async Task The_paper_goes_by_what_stands_now_by_numbers_alone_and_by_every_family_name()
    {
        var r = await SceneAsync("11A");
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("VictimType", "I"));
        var cleared = await AdultAsync("Harbinger", "Odalys");
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, await PutOnReportAsync(r.IncidentId, cleared, "Suspect")));
        await PutOnReportAsync(r.IncidentId, cleared, "Deceased");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Suspect");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Parent", "Juniper"), "Suspect");
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("ParentName", "Marie Parent"));
        var citation = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        await PlantAsync("CitationTexasDetails", ("CitationId", citation), ("DocketNumber", "Pending"));
        await TellAsync(r.IncidentId, "Pending", "Pending: Odalys Harbinger, Marie Parent, Orson Vexley.");
        await using (var db = CreateDb())
            await db.OfficersOfRecord.Where(o => o.OwnerId == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Name, "Juniper Parent"));
        var orderId = await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        var (arrest, report) = (Lines(await PaperAsync(orderId, r.ArrestId)), Lines(await PaperAsync(orderId, r.IncidentId)));

        Assert.Equal(["| Suspect | Quillfeather, Marlowe", "| Suspect | Vexley, Orson", "| Victim | "],
            report.SkipWhile(l => l != "# Persons").Skip(2).TakeWhile(l => l.StartsWith("| ", StringComparison.Ordinal)));
        Assert.Contains($"Pending: [Victim], {CourtOrderTexts.Mark}, Orson Vexley.", report);
        Assert.Contains("## Narrative: Pending", report);
        Assert.DoesNotContain(arrest.Concat(report), l => l.Contains("Parent", StringComparison.Ordinal) || l.Contains("Harbinger", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_protected_victim_with_two_such_roles_is_one_line_and_two_victims_are_two()
    {
        var r = await SceneAsync("11A");
        var one = await AdultAsync("Harbinger", "Odalys");
        await PutOnReportAsync(r.IncidentId, one, "Victim");
        await PutOnReportAsync(r.IncidentId, one, "MissingPerson");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Thistlewood", "Maren"), "Victim");

        var printed = await PrintedAsync(await SubjectOnAsync(r), CourtOrders.IncidentRecord, r.IncidentId);

        Assert.Equal(["| Victim | ", "| Victim | "], printed.Split('\n').Where(l => l.StartsWith("| Victim", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The row of the people on the report is not a text that anybody reads through first, so what is printed there has to be safe by itself: a last name of somebody who is
    /// left out can be in the name of somebody else, as a maiden name or as a note.
    /// </summary>
    [Theory]
    [InlineData("Ines", "Hollowbrook")]
    [InlineData("Ines", "Marie Hollowbrook-Vane")]
    [InlineData("Ines Hollowbrook", null)]
    [InlineData("Ines (mother of Wrenna Hollowbrook)", null)]
    [InlineData("Ines, Hollowbrook\u2019s aunt", null)]
    public async Task Somebody_whose_own_name_has_a_last_name_of_somebody_left_out_is_left_out_too(string first, string? middle)
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        await PutOnReportAsync(r.IncidentId, await NamedAsync("Ambervale", first, middle), "Witness");
        // Somebody with the child's last name for a first name is no relative for it.
        await PutOnReportAsync(r.IncidentId, await NamedAsync("Vexley", "Hollowbrook", "Orson"), "Owner");
        await TellAsync(r.IncidentId, "First report", $"{first} Ambervale came to the door, and Ines Ambervale left.");

        var paper = await PrintedAsync(r.NameId, CourtOrders.IncidentRecord, r.IncidentId);

        Assert.DoesNotContain("Ambervale", paper, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wrenna", paper, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("| Owner | Vexley, Hollowbrook Orson", paper, StringComparison.Ordinal);
        Assert.DoesNotContain("| Witness", paper, StringComparison.Ordinal);
    }

    /// <summary>Of a relative who was only typed every word can be a last name, but the Marie of "Anna Marie Reyes" is a middle name of many who are nothing to the child.</summary>
    [Theory]
    [InlineData("Marie", true)]
    [InlineData("Ravensmoor", false)]
    public async Task A_middle_name_leads_to_a_relative_who_was_only_typed_by_their_last_word_alone(string middle, bool isNamed)
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PlantAsync("ArrestCustodies", ("ArrestId", r.ArrestId), ("ParentName", "Anna Marie Ravensmoor (mother)"));
        await PutOnReportAsync(r.IncidentId, await NamedAsync("Ambervale", "Ines", middle), "Witness");

        Assert.Equal(isNamed, (await PrintedAsync(r.NameId, CourtOrders.IncidentRecord, r.IncidentId)).Contains($"| Witness | Ambervale, Ines {middle}", StringComparison.Ordinal));
    }

    /// <summary>What an officer typed beside a name is no name: it can say who a child is, or be a number that every text withholds.</summary>
    [Fact]
    public async Task A_note_or_a_number_typed_in_a_name_is_not_printed_with_it()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == r.NameId).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, "Ray [brother of Wrenna]"));
        foreach (var (last, first, middle) in new[]
                 {
                     ("Ambervale", "Ines (mother of Wrenna)", null), ("Vexley", "Orson 214-555-0147", "J."), ("Okafor (214) 555-0148", "Juniper", "orla@example.com"),
                     ("Larkin", "Rowan", "3rd"), ("(214) 555-0149", "Tobias", (string?)null), ("(unknown", "214-555-0150", null),
                 })
            await PutOnReportAsync(r.IncidentId, await NamedAsync(last, first, middle), "Witness");
        await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Diner 24 (Main St)", null, nameType: NameTypes.Business), "Owner");

        var orderId = await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        Assert.Equal(
            [
                "| Owner | Diner 24 (Main St)", "| Suspect | Quillfeather, Marlowe Ray", "| Witness | Ambervale, Ines", "| Witness | Larkin, Rowan 3rd",
                "| Witness | Okafor, Juniper", "| Witness | Tobias", "| Witness | Vexley, Orson J.",
            ],
            Lines(await PaperAsync(orderId, r.IncidentId)).SkipWhile(l => l != "# Persons").Skip(2).TakeWhile(l => l.StartsWith("| ", StringComparison.Ordinal)));
        Assert.Contains("Person: Quillfeather, Marlowe Ray", Lines(await PaperAsync(orderId, r.ArrestId)));
    }

    /// <summary>
    /// An agency's own word for a role can say whose relative somebody is, and so that a child is on the report: the word for a role that it added, and its word for one that
    /// every agency starts with and that it renamed. The built-in words say no such thing.
    /// </summary>
    [Fact]
    public async Task A_role_is_never_named_by_the_agencys_own_word()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        var foster = await AdultAsync("Vexley", "Orson");
        await PutOnReportAsync(r.IncidentId, foster, "Runaway");
        await PutOnReportAsync(r.IncidentId, foster, "Passenger");
        await PutOnReportAsync(r.IncidentId, foster, "Driver");
        var victimId = await AdultAsync("Harbinger", "Odalys");
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("NameId", victimId), ("VictimType", "I"));
        await Send(new RecordVictimPseudonymCommand(await PutOnReportAsync(r.IncidentId, victimId, "Victim"), "Jordan Pine", VictimPseudonyms.SexOffense, null, Today.AddDays(-20)));
        await PutOnReportAsync(r.IncidentId, victimId, "Passenger");
        await using (var db = CreateDb())
            foreach (var (role, added) in new[] { ("Runaway", "Foster parent"), ("Passenger", "Next of kin") })
                await db.PicklistItems.Where(p => p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == role)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Value, added.Replace(" ", "")).SetProperty(p => p.Label, added));
        await using (var db = CreateDb())
        {
            var driver = await db.PicklistItems.Where(p => p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Driver").Select(p => p.Id).SingleAsync();
            await Send(new UpdatePicklistItemCommand(driver, "Grandparent", SortOrder: 1));
        }

        var paper = Lines(await PaperAsync(await ReadyAsync(r.NameId, (CourtOrders.IncidentRecord, r.IncidentId)), r.IncidentId));

        Assert.Equal(
            ["| Driver | Vexley, Orson", "| Person | Jordan Pine", "| Person | Vexley, Orson", "| Suspect | Quillfeather, Marlowe", "| Victim | Jordan Pine"],
            paper.SkipWhile(l => l != "# Persons").Skip(2).TakeWhile(l => l.StartsWith("| ", StringComparison.Ordinal)));
        Assert.DoesNotContain(paper, l => l.Contains("Foster", StringComparison.OrdinalIgnoreCase) || l.Contains("Next of kin", StringComparison.OrdinalIgnoreCase)
            || l.Contains("Grandparent", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The officer of an arrest or a report is named by their account's name, which can be an e-mail address, and can be somebody whose name is withheld in the narrative
    /// below it. One who only shares a last name with somebody left out is named, as in a text.
    /// </summary>
    [Theory]
    [InlineData("tamsin.okonkwo@example.gov", false)]
    [InlineData("Odalys Harbinger", false)]
    [InlineData("Tamsin Hollowbrook", true)]
    [InlineData("Tamsin Okonkwo", true)]
    public async Task An_officer_is_named_as_a_text_would_name_them(string name, bool isNamed)
    {
        var r = await SceneAsync("11A");
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Harbinger", "Odalys"), "Victim");
        await TellAsync(r.IncidentId, "First report", $"{name} took the statement.");
        await using (var db = CreateDb())
        {
            db.Add(OfficerOfRecord.ForUser(await db.Incidents.SingleAsync(i => i.Id == r.IncidentId), OfficerOfRecordRoles.Reporting, UserA, name, "4417", 0, UserA, DateTime.UtcNow));
            await db.SaveChangesAsync();
            await db.OfficersOfRecord.Where(o => o.OwnerId == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Name, name).SetProperty(o => o.BadgeNumber, "4417"));
        }
        var orderId = await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        var (arrest, report) = (Lines(await PaperAsync(orderId, r.ArrestId)), Lines(await PaperAsync(orderId, r.IncidentId)));

        Assert.Equal(isNamed, arrest.Contains($"Arresting officer: {name} (#4417)"));
        Assert.Equal(isNamed, report.Contains($"Reporting officer: {name} (#4417)"));
        Assert.Equal(isNamed, arrest.Concat(report).Any(l => l.Contains(name, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(isNamed, arrest.Concat(report).Any(l => l.Contains(" officer: ", StringComparison.Ordinal)));
    }

    /// <summary>Somebody of age, with a name as an officer can have typed it.</summary>
    private async Task<Guid> NamedAsync(string last, string first, string? middle)
    {
        var id = await AdultAsync(last, first);
        await using var db = CreateDb();
        await db.Names.Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, middle));
        return id;
    }

    [Fact]
    public async Task Where_somebody_left_out_lives_is_its_city_alone_on_the_paper_too()
    {
        var r = await SceneAsync();
        var home = await CreateLocationAsync("Juniper", "Austin");
        var child = await ChildAsync("Hollowbrook", "Wrenna");
        await PutOnReportAsync(r.IncidentId, child, "Witness");
        await PlantAsync("NameAddresses", ("NameId", child), ("LocationId", home));
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, home));

        var printed = await PrintedAsync(r.NameId, CourtOrders.ArrestRecord, r.ArrestId);

        Assert.Contains("Location: Austin", printed.Split('\n'));
        Assert.DoesNotContain("Juniper", printed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_case_lists_what_was_filed_against_the_person_and_no_arrest_that_the_order_does_not_list()
    {
        var r = await SceneAsync();
        await TellAsync(r.IncidentId, "First report", "The window was open.");
        await SubjectOnAsync(r);
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        async Task<int> FilingsAsync(params (string Type, Guid Id)[] records)
        {
            var paper = await PaperAsync(await ReadyAsync(r.NameId, records), caseId);
            return paper.Sections.Where(s => s.Code == PrintSections.Filings).SelectMany(s => s.Blocks).OfType<ReportTable>().Sum(t => t.Rows.Count);
        }

        Assert.Equal(0, await FilingsAsync((CourtOrders.CaseRecord, caseId)));
        Assert.Equal(1, await FilingsAsync((CourtOrders.CaseRecord, caseId), (CourtOrders.ArrestRecord, r.ArrestId)));

        // One that names no arrest is the person's own; one of somebody else, one that was only prepared and one that was discarded are not on it.
        var office = await FirstAsync(db => db.CaseFilings.Select(f => f.ProsecutorOfficeId));
        var number = 1;
        async Task FiledAsync(Guid defendant, DateTime? filed, DateTime? discarded = null) => await PlantAsync("CaseFilings", ("CaseId", caseId), ("Number", ++number),
            ("DefendantNameId", defendant), ("ProsecutorOfficeId", office), ("Status", CaseFilings.Filed), ("FiledAtUtc", filed), ("DiscardedAtUtc", discarded));
        await FiledAsync(r.NameId, DaysAgo(3, 15));
        await FiledAsync(r.NameId, null);
        await FiledAsync(r.NameId, DaysAgo(3, 15), DaysAgo(2, 15));
        await FiledAsync(await AdultAsync("Vexley", "Orson"), DaysAgo(3, 15));

        Assert.Equal(1, await FilingsAsync((CourtOrders.CaseRecord, caseId)));
        Assert.Equal(2, await FilingsAsync((CourtOrders.CaseRecord, caseId), (CourtOrders.ArrestRecord, r.ArrestId)));
    }

    [Fact]
    public async Task A_paper_says_that_it_is_a_juveniles_for_its_own_person_and_not_for_anybody_else()
    {
        async Task<bool> SaysAsync(Record r)
        {
            await using (var db = CreateDb())
                await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, Occurred));
            var paper = await PaperAsync(await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)), r.ArrestId);
            Assert.Equal(paper.Header.ContainsJuvenile, paper.Header.Marking.EndsWith("Contains juvenile information.", StringComparison.Ordinal));
            return paper.Header.ContainsJuvenile;
        }

        var adult = await ArrestAsync("AR-26-ADULT");
        await PutOnReportAsync(adult.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        // That there is a child on the report is not told, by what the paper is marked with either.
        Assert.False(await SaysAsync(adult));

        Assert.True(await SaysAsync(await ArrestAsync("AR-26-CHILD", "Ambervale", "Linnet", Born)));

        var unknown = await ArrestAsync("AR-26-UNKNOWN", "Fenwhistle", "Tobias");
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"Names\" SET \"DateOfBirth\" = NULL WHERE \"Id\" = {unknown.NameId}");
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"ArrestNameSnapshots\" SET \"DateOfBirth\" = NULL WHERE \"ArrestId\" = {unknown.ArrestId}");
        Assert.True(await SaysAsync(unknown));

        // Of age by their name record, and a child by the age that was entered on the arrest for the crime report.
        var said = await ArrestAsync("AR-26-SAID", "Marlfield", "Corwin");
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == said.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NibrsAge, "15"));
        Assert.True(await SaysAsync(said));
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == said.ArrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NibrsAge, "34"));
        Assert.False(await SaysAsync(said));
    }

    [Fact]
    public async Task A_line_with_a_number_of_something_that_goes_with_the_record_is_not_printed()
    {
        var r = await ArrestAsync();
        var citationId = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        // The docket of another citation, which is not on the order: that of this one would stay.
        await PlantAsync("CitationTexasDetails", ("CitationId", await CitationAsync(r.NameId, "CT-26-7C9", r.IncidentNumber)), ("DocketNumber", "MC-55123-J"));
        await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("TagNumber", "E-26-551"));
        await PlantAsync("CitationOffenseDetails", ("CitationId", citationId), ("ViolationSection", "545.351 (MC-55123-J)"), ("SpeedMph", 61), ("ZoneMph", 45));
        await PlantAsync("CitationOfficerProfiles", ("CitationId", citationId), ("OfficerName", "Tamsin Okonkwo"), ("Title", "holds E-26-551"));

        var printed = await PrintedAsync(r.NameId, CourtOrders.CitationRecord, citationId);

        Assert.Contains("Zone: 45 mph", printed);
        Assert.All(new[] { "MC-55123-J", "E-26-551", "545.351", "Okonkwo" }, gone => Assert.DoesNotContain(gone, printed));
    }

    // ---- When it is made, and when it is not ----

    [Fact]
    public async Task Nothing_is_printed_until_it_is_said_whose_record_it_is_and_every_text_of_it_is_answered_as_it_is_now()
    {
        var r = await SceneAsync();
        await SubjectOnAsync(r);
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var orderId = await OrderAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Task<string> RefusedAsync(Guid recordId) => CodeAsync(() => PaperAsync(orderId, recordId));

        Assert.Equal("court-order.status", await RefusedAsync(r.ArrestId)); // not opened
        await OpenAsync(orderId);
        Assert.Equal(CourtOrders.InspectionPersonCode, await RefusedAsync(r.ArrestId));
        await SayAsync(orderId, r.NameId);
        Assert.Equal(CourtOrders.InspectionTextsCode, await RefusedAsync(r.ArrestId));

        var review = await ReviewAsync(orderId);
        await Send(Answer(orderId, review, review.Texts.Single(t => t.Field == "Title"), CourtOrderTexts.PrintWhole));
        Assert.Equal(CourtOrders.InspectionTextsCode, await RefusedAsync(r.ArrestId)); // one of two
        await AssertNothingWasPrintedAsync();

        await Send(Answer(orderId, review, review.Texts.Single(t => t.Field == "Content"), CourtOrderTexts.PrintWhole));
        // Its own texts are answered: those of another record of the order do not stop it, and it does not open that one.
        Assert.Contains("Transported without incident.", Lines(await PaperAsync(orderId, r.ArrestId)));
        Assert.Equal(CourtOrders.InspectionTextsCode, await RefusedAsync(r.IncidentId));
        await AllWholeAsync(orderId);
        await PaperAsync(orderId, r.IncidentId);

        // A text that changed, and one that was added.
        await using (var db = CreateDb())
            await db.Narratives.ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, "Transported with an incident."));
        Assert.Equal(CourtOrders.InspectionTextsCode, await RefusedAsync(r.ArrestId));
        await AllWholeAsync(orderId);
        Assert.Contains("Transported with an incident.", Lines(await PaperAsync(orderId, r.ArrestId)));
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook saw it.");
        Assert.Equal(CourtOrders.InspectionTextsCode, await RefusedAsync(r.ArrestId));
        await AllWholeAsync(orderId);
        Assert.Contains("Wrenna Hollowbrook saw it.", Lines(await PaperAsync(orderId, r.ArrestId)));

        // Somebody who turns out to be a child: asked again, and gone from the paper.
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        Assert.Equal(CourtOrders.InspectionTextsCode, await RefusedAsync(r.ArrestId));
        await AllWholeAsync(orderId);
        Assert.Contains($"{CourtOrderTexts.Mark} saw it.", Lines(await PaperAsync(orderId, r.ArrestId)));

        var prints = (await GetAsync(orderId)).Inspection!.Prints;
        Assert.Equal(5, prints.Count);
        Assert.All(prints, p => Assert.Equal(Inspector, p.InspectorName));
    }

    /// <summary>Another order took the person out of the report, which stays sealed for somebody else (PR 10c). No text of it waits for an answer any more, and it is not theirs.</summary>
    [Fact]
    public async Task Nothing_is_printed_of_a_record_that_another_order_took_the_person_out_of()
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PutOnReportAsync(r.IncidentId, await AdultAsync("Vexley", "Orson"), "Suspect");
        await TellAsync(r.IncidentId, "First report", "Orson Vexley was there.");
        var orderId = await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.Database.ExecuteSqlAsync(
                $"UPDATE \"CourtOrderScopeLines\" SET \"PersonGone\" = {CourtOrders.PersonIsOut}, \"PersonNameId\" = NULL WHERE \"RecordId\" = {r.IncidentId} AND \"OrderId\" = {orderId}"));

        Assert.Equal(CourtOrders.PersonCode, await CodeAsync(() => PaperAsync(orderId, r.IncidentId)));

        await AssertNothingWasPrintedAsync();
        Assert.Contains("Person: Quillfeather, Marlowe", Lines(await PaperAsync(orderId, r.ArrestId)));
    }

    [Fact]
    public async Task Nothing_is_printed_of_two_people_after_the_last_day_beside_a_record_that_cannot_be_opened_or_by_somebody_who_reads_less()
    {
        var r = await SceneAsync();
        await SubjectOnAsync(r);
        var other = await AdultAsync("Vexley", "Orson");
        await PutOnReportAsync(r.IncidentId, other, "Suspect");
        var orderId = await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        Task<string> RefusedAsync() => CodeAsync(() => PaperAsync(orderId, r.ArrestId));

        // Two lines of two people.
        var report = (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == r.IncidentId).Id;
        await Send(new NameInspectionLinePersonCommand(orderId, null, report, other));
        Assert.Equal(CourtOrders.InspectionPersonCode, await RefusedAsync());
        await Send(new NameInspectionLinePersonCommand(orderId, null, report, r.NameId));
        await AllWholeAsync(orderId);

        // Past its last day.
        CourtOrderInspectionInput Until(DateOnly day) => new(CourtOrderKinds.TexasNamedPerson, Inspector, "Personal review", day);
        await Send(new SetCourtOrderInspectionCommand(orderId, null, Until(Today.AddDays(-2))));
        Assert.Equal(CourtOrders.InspectionEndedCode, await RefusedAsync());
        await Send(new SetCourtOrderInspectionCommand(orderId, null, Until(Today.AddDays(30))));

        // A custodian whose own reading would be short.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.LocationRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintSealedRecordForInspectionCommand(orderId, report)));
        AsCustodian();

        // The other record is deleted: who is on it, and what of it a text repeats, can't be read.
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"Incidents\" SET \"IsDeleted\" = {true} WHERE \"Id\" = {r.IncidentId}");
        Assert.Equal("court-order.deleted", await RefusedAsync());

        await AssertNothingWasPrintedAsync();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlAsync($"UPDATE \"Incidents\" SET \"IsDeleted\" = {false} WHERE \"Id\" = {r.IncidentId}");
        await PaperAsync(orderId, r.ArrestId);
    }

    /// <summary>The paper is of the texts as they were read and answered when it was begun: an answer that changes before it is logged refuses it.</summary>
    [Fact]
    public async Task An_answer_that_changes_while_the_paper_is_made_refuses_it()
    {
        var r = await SceneAsync();
        await TellArrestAsync(r.ArrestId, "Transported without incident.");
        var orderId = await ReadyAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        var line = (await GetAsync(orderId)).ScopeLines.Single().Id;
        using var scope = Provider.CreateScope();
        var handler = ActivatorUtilities.CreateInstance<PrintSealedRecordForInspectionHandler>(
            scope.ServiceProvider, new SenderWithAnother(scope.ServiceProvider.GetRequiredService<ISender>(), async () =>
            {
                var review = await ReviewAsync(orderId);
                await Send(Answer(orderId, review, review.Texts.Single(t => t.Field == "Content"), CourtOrderTexts.PrintNone));
            }));

        await Assert.ThrowsAnyAsync<DbUpdateConcurrencyException>(() => handler.Handle(new PrintSealedRecordForInspectionCommand(orderId, line), CancellationToken.None));

        await AssertNothingWasPrintedAsync();
        Assert.DoesNotContain("Transported without incident.", Lines(await PaperAsync(orderId, r.ArrestId)));
    }

    /// <summary>Somebody else does something while a request is worked: before the first request that its handler sends in turn.</summary>
    private sealed class SenderWithAnother(ISender sender, Func<Task> does) : ISender
    {
        private Func<Task>? _does = does;

        private async Task FirstAsync()
        {
            var act = _does;
            _does = null;
            if (act is not null)
                await act();
        }

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            await FirstAsync();
            return await sender.Send(request, cancellationToken);
        }

        public async Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
        {
            await FirstAsync();
            await sender.Send(request, cancellationToken);
        }

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private async Task AssertNothingWasPrintedAsync()
    {
        await using var db = CreateDb();
        Assert.False(await db.RecordOutputs.IgnoreQueryFilters().AnyAsync(o => o.OutputType == RecordOutputs.InspectionCopy));
        Assert.All(await db.CourtOrders.IgnoreQueryFilters().ToListAsync(), o => Assert.Empty(o.InspectionPrints));
    }

    /// <summary>Texas releases to the petitioner (Family Code 58.260(b)), and outside Texas an order can name anybody: whoever is not an agency gets this copy.</summary>
    [Theory]
    [InlineData(CourtOrderKinds.TexasJuvenileInspection, CourtOrderKinds.TexasNamedPerson, null, "Family Code sec. 58.260")]
    [InlineData(CourtOrderKinds.TexasJuvenileInspection, CourtOrderKinds.TexasNamedPerson, Inspector, "Family Code sec. 58.260")]
    [InlineData(CourtOrderKinds.TexasJuvenileInspection, CourtOrderKinds.TexasProsecutor, "Marlowe Quillfeather, petitioner", "Family Code sec. 58.260")]
    [InlineData(CourtOrderKinds.GenericInspect, CourtOrderKinds.PrivateInspector, null, "Example Code sec. 1")]
    [InlineData(CourtOrderKinds.GenericInspect, CourtOrderKinds.PrivateInspector, null, null)] // what was typed names the child
    public async Task Whoever_is_no_criminal_justice_agency_gets_this_copy_and_its_first_page_says_whom_it_is_for(
        string kind, string inspector, string? releasedTo, string? authority)
    {
        var r = await SceneAsync();
        await PutOnReportAsync(r.IncidentId, await ChildAsync("Hollowbrook", "Wrenna"), "Witness");
        await TellArrestAsync(r.ArrestId, "Wrenna Hollowbrook saw it.");
        await SealAsync(CourtOrders.ArrestRecord, r.ArrestId);
        var orderId = (await Send(new LogCourtOrderCommand(
            kind, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Authority: kind != CourtOrderKinds.GenericInspect ? null : authority ?? "Order in the matter of Wrenna Hollowbrook",
            Inspection: new CourtOrderInspectionInput(inspector, Inspector, "To read what Hollowbrook said", Today.AddDays(30), releasedTo)))).Id;
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Inspect));
        await SayAsync(orderId, r.NameId);
        await AllWholeAsync(orderId);
        await OpenAsync(orderId);
        Assert.False((await GetAsync(orderId)).Inspection!.ForCriminalJustice);

        var paper = await PaperAsync(orderId, r.ArrestId);

        var lines = Lines(paper);
        Assert.Contains($"{CourtOrderTexts.Mark} saw it.", lines);
        Assert.Contains(CourtOrderPrivateCopyPaper.NotShown, lines);
        Assert.DoesNotContain(lines, l => l.Contains("Hollowbrook", StringComparison.Ordinal) || l.StartsWith("Purpose", StringComparison.Ordinal));
        Assert.Equal(authority is null ? [] : [$"Authority: {authority}"], lines.Where(l => l.StartsWith("Authority", StringComparison.Ordinal)));
        Assert.Equal(releasedTo is null ? [] : [$"Released by the court to: {releasedTo}"], lines.Where(l => l.StartsWith("Released by", StringComparison.Ordinal)));
        Assert.Equal(releasedTo ?? Inspector, paper.Header.Recipient);
        Assert.StartsWith(releasedTo is null ? "Sealed by court order. Printed for inspection by" : "Sealed by court order.", paper.Header.Marking, StringComparison.Ordinal);
        Assert.Contains(releasedTo ?? Inspector, paper.Header.Marking, StringComparison.Ordinal);
        Assert.Equal(releasedTo, Assert.Single((await GetAsync(orderId)).Inspection!.Prints).ReleasedTo);
    }

    // ---- What is logged of it ----

    [Fact]
    public async Task The_trail_names_the_order_on_its_rows_and_the_record_on_a_row_of_its_own_and_nobody_whose_name_was_kept_back()
    {
        var w = await WholeAsync();
        var orderId = await ReadyAsync(w.Of.NameId, w.Records);
        DateTime before;
        await using (var read = CreateDb())
            before = await read.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);

        var paper = await PaperAsync(orderId, w.Of.IncidentId);

        await using var db = CreateDb();
        var output = await db.RecordOutputs.IgnoreQueryFilters().SingleAsync(o => o.OutputType == RecordOutputs.InspectionCopy);
        Assert.Equal((AuditSubjects.CourtOrder, (Guid?)orderId, (string?)null, RecordOutputs.Completed, paper.Header.OutputNumber),
            (output.SubjectRecordType, output.SubjectId, output.Recipient, output.Outcome, output.DisplayNumber));
        var line = (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == w.Of.IncidentId).Id;
        var print = Assert.Single((await GetAsync(orderId)).Inspection!.Prints);
        Assert.Equal((line, paper.Header.OutputNumber, UserA, Inspector), (print.LineId, print.OutputNumber, print.PrintedByUserId, print.InspectorName));

        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Include(a => a.Subjects).Where(a => a.OccurredOnUtc > before).ToListAsync();
        const string printing = nameof(PrintSealedRecordForInspectionCommand);
        Assert.All(rows.Where(a => a.RequestName == printing), a => Assert.Equal([orderId], Named(a)));
        Assert.Contains(rows, a => a.RequestName == printing && a.Outcome == AuditOutcomes.Succeeded);
        Assert.Contains(rows, a => a.RequestName != printing && Named(a).Contains(w.Of.IncidentId));
        // The paper has the pseudonym and no true name, though the custodian who made it may read both: nobody is on a row as shown.
        var victim = await FirstAsync(names => names.Names.Where(n => n.LastOrBusinessName == "Harbinger").Select(n => n.Id));
        var child = await FirstAsync(names => names.Names.Where(n => n.LastOrBusinessName == "Hollowbrook").Select(n => n.Id));
        Assert.DoesNotContain(rows, a => Named(a).Contains(victim) || Named(a).Contains(child));
        string[] kept = ["Harbinger", "Hollowbrook", "Quillfeather", "Calloway", "Thistlewood", "Personal review", "JV-2026-0091", "Orson", victim.ToString(), child.ToString()];
        var outbox = await db.OutboxMessages.IgnoreQueryFilters().Where(o => o.OccurredOnUtc > before).Select(o => o.Content).ToListAsync();
        Assert.All(rows.Select(a => a.Message + a.Payload).Concat(outbox), said => Assert.All(kept, word => Assert.DoesNotContain(word, said, StringComparison.OrdinalIgnoreCase)));
        Assert.All(rows.Where(a => a.RequestName == printing || a.AggregateId == orderId).Select(a => a.Message + a.Payload), said => Assert.All(
            new[] { w.Of.IncidentId.ToString(), w.Of.NameId.ToString(), line.ToString() }, id => Assert.DoesNotContain(id, said, StringComparison.OrdinalIgnoreCase)));
    }
}

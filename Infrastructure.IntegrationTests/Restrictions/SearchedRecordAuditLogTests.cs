using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// What the audit log shows of a search that found a record its reader may not see (3.3 D25; roadmap 1.3, PR 4c): every record it found
/// counts, not only the first, which its row is filed under.
/// </summary>
public sealed class SearchedRecordAuditLogTests : MasterIndexHarness
{
    private static readonly Guid Reader = Guid.NewGuid();
    private static readonly Guid Custodian = Guid.NewGuid();

    private const string Number = "26-FND07";

    private void AsCustodian() { ActAs(Custodian, AgencyA); ActWith(Permissions.All.ToHashSet()); }

    private void AsReaderWithout(params string[] permissions) { ActAs(Reader, AgencyA); ActWith(Permissions.All.Except(permissions).ToHashSet()); }

    private static AuditLogSearchRequest Asked(AuditLogSearchRequest? asked = null) =>
        (asked ?? new()) with { PageSize = 200, FromUtc = DateTime.UtcNow.AddDays(-1), ToUtc = DateTime.UtcNow.AddDays(1) };

    private async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(AuditLogSearchRequest? asked = null) =>
        (await Send(new GetJurisdictionAuditLogsQuery(Asked(asked)))).Items;

    /// <summary>A report, an arrest and a citation of one number, which the search box finds in that order.</summary>
    private async Task<Dictionary<string, (Guid Id, long Number)>> OfOneNumberAsync(string number = Number)
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var incidentId = await CreateIncidentAsync(number: number);
        var arrest = new Arrest(JurisdictionId, AgencyA, await CreateNameAsync("MARLOW", "OTTO"), new DateTime(2026, 12, 1, 9, 0, 0), number, null);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 12, 2), number);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        var incident = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return new()
        {
            [AuditSubjects.Incident] = (incidentId, incident),
            [AuditSubjects.Arrest] = (arrest.Id, arrest.RecordNumber),
            [AuditSubjects.Citation] = (citation.Id, citation.RecordNumber),
        };
    }

    /// <summary>A victim's pseudonym in force on a report of its own: who does not hold <c>records.pseudonym</c> reads every search's row withheld.</summary>
    private async Task<(Guid Victim, Guid Report)> PseudonymInForceAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var (victim, report) = (await CreateNameAsync("HOLLAND", "VERA"), await CreateIncidentAsync());
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return (victim, report);
    }

    /// <summary>The custodian's search of the number, as they read it themselves: its row, and the records it found.</summary>
    private async Task<(AuditLogEntryDto Row, List<string> Found)> SearchedAsync(string term = Number, string? kind = null)
    {
        AsCustodian();
        var result = await Send(new SearchAllQuery(term, kind));
        var row = (await RowsAsync()).First(r => r.EventType == nameof(SearchAllQuery));
        return (row, [.. result.GetAuditSubjects().Select(s => s.RecordType)]);
    }

    /// <summary>The row of a search of the box that found <paramref name="found"/>, in this order.</summary>
    private AuditLogReadModel Searched(params AuditSubject[] found) => SearchedBy(nameof(SearchAllQuery), found);

    private AuditLogReadModel SearchedBy(string request, params AuditSubject[] found) => Logged(AuditKind.Search, nameof(AuditKind.Search), request, found);

    private AuditLogReadModel Logged(AuditKind kind, string act, string request, params AuditSubject[] found) =>
        AuditLogReadModel.CreateAccess(Entry(kind, act, request, found), "Custodian");

    private AuditAccessEntry Entry(AuditKind kind, string act, string request, params AuditSubject[] found) => new()
    {
        Category = AuditCategories.Of(kind), ActionType = act, EventType = request, RequestName = request,
        Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = DateTime.UtcNow, JurisdictionId = JurisdictionId,
        AgencyId = AgencyA, UserId = Custodian, Source = "Web", Message = "Searched.", Payload = "{\"Term\":\"typed\"}", Subjects = found,
    };

    private static void AssertSealed(AuditLogEntryDto full, AuditLogEntryDto shown)
    {
        Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedRecordType, full.Category),
            (shown.RecordType, shown.EventType, shown.ActionType));
        Assert.Equal((AuditLogQueryExecutor.SealedMessage, string.Empty), (shown.Message, shown.Payload));
        Assert.Equal((null, null, Guid.Empty, null), (shown.RecordNumber, shown.NavigationUrl, shown.AggregateId, shown.CorrelationId));
        Assert.True(shown.RecordRestricted);
        Assert.False(shown.NameDetailsWithheld);
        // Who, when and from where stay, so that somebody else can review the custodian.
        Assert.Equal((full.UserId, full.OccurredOnUtc, full.SessionId), (shown.UserId, shown.OccurredOnUtc, shown.SessionId));
    }

    /// <summary>Whichever of the records is sealed, first or not, and whether or not the names in the log are withheld from the reader as well.</summary>
    [Theory]
    [InlineData(AuditSubjects.Incident, true)]
    [InlineData(AuditSubjects.Incident, false)]
    [InlineData(AuditSubjects.Arrest, true)]
    [InlineData(AuditSubjects.Arrest, false)]
    [InlineData(AuditSubjects.Citation, true)]
    [InlineData(AuditSubjects.Citation, false)]
    public async Task A_search_that_found_a_sealed_record_says_that_and_no_more(string sealedType, bool seesNames)
    {
        await PseudonymInForceAsync();
        var records = await OfOneNumberAsync();
        await SealAsync(sealedType, records[sealedType].Id);
        var (full, found) = await SearchedAsync();
        Assert.Equal([AuditSubjects.Incident, AuditSubjects.Arrest, AuditSubjects.Citation], found);
        Assert.Equal((AuditSubjects.Incident, "Searched (SearchAll): 3 results."), (full.RecordType, full.Message));

        AsReaderWithout(seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym]);
        AssertSealed(full, (await RowsAsync()).Single(r => r.Id == full.Id));

        // Found by who and when, and by nothing the page leaves out of it.
        Assert.Contains(await RowsAsync(new(UserId: Custodian)), r => r.Id == full.Id);
        foreach (var asked in (AuditLogSearchRequest[])
                 [
                     new(RecordType: AuditSubjects.Incident), new(ActionType: full.ActionType), new(CorrelationId: full.CorrelationId),
                     new(SortField: AuditLogSortFields.RecordType), new(SortField: AuditLogSortFields.ActionType),
                     new(SortField: AuditLogSortFields.EventType), new(SearchText: "Searched"),
                     .. records.Values.Select(r => new AuditLogSearchRequest(RecordNumber: r.Number)),
                     .. records.Select(r => new AuditLogSearchRequest(RecordNumber: r.Value.Number, SubjectRecordType: r.Key)),
                 ])
            Assert.DoesNotContain(await RowsAsync(asked), r => r.Id == full.Id);
    }

    /// <summary>A search of one kind that found a sealed record alone; the lists the page filters by offer neither its type nor an act only it has.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_types_to_filter_by_do_not_say_what_a_search_found(bool seesNames)
    {
        await PseudonymInForceAsync();
        var records = await OfOneNumberAsync();
        var (open, _) = await SearchedAsync(kind: SearchKinds.Incident);
        await SealAsync(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Id);
        var (full, found) = await SearchedAsync(kind: SearchKinds.Arrest);
        Assert.Equal([AuditSubjects.Arrest], found);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.Add(Logged(AuditKind.Search, "OnlyOfTheSealed", nameof(SearchAllQuery), AuditSubject.ById(AuditSubjects.Arrest, records[AuditSubjects.Arrest].Id)));
            await db.SaveChangesAsync();
        }
        var searches = Asked(new(Category: AuditCategories.Of(AuditKind.Search)));
        var all = await Send(new GetJurisdictionAuditLogsQuery(searches));
        Assert.Contains(AuditSubjects.Arrest, all.AvailableRecordTypes);
        Assert.Contains("OnlyOfTheSealed", all.AvailableActionTypes);

        AsReaderWithout(seesNames ? [Permissions.RestrictedSealed] : [Permissions.RestrictedSealed, Permissions.RecordsPseudonym]);
        var shown = await Send(new GetJurisdictionAuditLogsQuery(searches));
        AssertSealed(full, shown.Items.Single(r => r.Id == full.Id));
        Assert.Contains(shown.Items, r => r.Id == open.Id && r.RecordType == AuditSubjects.Incident);
        Assert.Contains(AuditSubjects.Incident, shown.AvailableRecordTypes);
        Assert.DoesNotContain(AuditSubjects.Arrest, shown.AvailableRecordTypes);
        Assert.Equal([nameof(AuditKind.Search)], shown.AvailableActionTypes);
    }

    /// <summary>
    /// A record with an ordinary restriction: the row stays filed under what it found first, which the reader may see, and what was searched
    /// for and how many it found are withheld, as they are where the restricted one came first.
    /// </summary>
    [Fact]
    public async Task A_search_that_also_found_a_restricted_record_withholds_what_was_searched_for()
    {
        var records = await OfOneNumberAsync();
        var (before, _) = await SearchedAsync(kind: SearchKinds.Incident);
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(records[AuditSubjects.Citation].Id, JurisdictionId, AgencyA, AuditSubjects.Citation,
                RecordRestrictions.Sensitive, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        var (full, _) = await SearchedAsync();
        Assert.Contains(Number, full.Payload, StringComparison.Ordinal);

        AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedSensitive);
        var rows = await RowsAsync();
        var shown = rows.Single(r => r.Id == full.Id);
        Assert.Equal(full with { Message = AuditLogQueryExecutor.FoundWithheldMessage, Payload = string.Empty, RecordRestricted = true }, shown);
        Assert.Equal(records[AuditSubjects.Incident].Number, shown.RecordNumber);
        // A search that found none is read in full, and so is this one by who may see the record.
        Assert.Equal(before, rows.Single(r => r.Id == before.Id));

        // Its text finds it no more; what the page shows of it does, and not the restricted record's number.
        Assert.DoesNotContain(await RowsAsync(new(SearchText: "3 results")), r => r.Id == full.Id);
        Assert.Contains(await RowsAsync(new(SearchText: "1 result")), r => r.Id == before.Id);
        Assert.Contains(await RowsAsync(new(RecordNumber: shown.RecordNumber, SubjectRecordType: AuditSubjects.Incident)), r => r.Id == full.Id);
        Assert.DoesNotContain(await RowsAsync(new(RecordNumber: records[AuditSubjects.Citation].Number, SubjectRecordType: AuditSubjects.Citation)),
            r => r.Id == full.Id);
    }

    /// <summary>Every kind the box finds, listed behind an open report, and a case, which is its report's.</summary>
    [Fact]
    public async Task Every_kind_of_record_counts_wherever_the_search_lists_it()
    {
        var open = (await OfOneNumberAsync())[AuditSubjects.Incident];
        var ofOneNumber = await OfOneNumberAsync("26-FND08");
        var closed = ofOneNumber[AuditSubjects.Incident];
        Guid caseId;
        await using (var db = CreateDb())
        {
            var opened = CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == closed.Id), UserA, DateTime.UtcNow);
            db.Add(opened);
            await db.SaveChangesAsync();
            caseId = opened.Id;
        }
        foreach (var (type, record) in ofOneNumber)
            await SealAsync(type, record.Id);
        var numbers = ofOneNumber.ToDictionary(r => r.Key, r => r.Value.Number);
        numbers[AuditSubjects.FieldContact] = await SealedContactAsync();
        Assert.Equal(RestrictableRecordTypes.All.Order(), numbers.Keys.Order());
        var marked = new Dictionary<string, Guid>();
        foreach (var type in RestrictableRecordTypes.All)
            await SealAsync(type, marked[type] = Guid.NewGuid());
        marked[AuditSubjects.Case] = caseId;

        var first = new AuditSubject(AuditSubjects.Incident, open.Id, open.Number);
        var sealedRows = marked.ToDictionary(m => m.Key, m => Searched(first, AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid()), AuditSubject.ById(m.Key, m.Value)));
        // By number alone, as a search lists it and as a row from before rows were stamped names its own.
        AuditLogReadModel[] byNumber =
        [
            .. numbers.Select(n => Searched(first, AuditSubject.ByNumber(n.Key, n.Value))),
            .. numbers.Select(n => Logged(AuditKind.View, nameof(AuditKind.View), "Viewed" + n.Key, AuditSubject.ByNumber(n.Key, n.Value))),
        ];
        // The numbers are the agency's: a filter does not take the same ones on a row of no agency for its records. (Beside a row of the
        // agency's that names them, the page does: Documents/build-packets/1.20-pr7.md.)
        AuditLogReadModel OfNoAgency(AuditKind kind, string act, string request, params AuditSubject[] found) =>
            AuditLogReadModel.CreateAccess(Entry(kind, act, request, found) with { AgencyId = null }, "Custodian");
        var elsewhere = numbers.Select(n => OfNoAgency(AuditKind.Search, nameof(AuditKind.Search), nameof(SearchAllQuery), first, AuditSubject.ByNumber(n.Key, n.Value))).ToList();
        var viewedElsewhere = numbers.ToDictionary(n => n.Key, n => OfNoAgency(AuditKind.View, nameof(AuditKind.View), "Viewed" + n.Key, AuditSubject.ByNumber(n.Key, n.Value)));
        var plain = Searched(first, AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid()));
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange([.. sealedRows.Values, .. byNumber, .. elsewhere, .. viewedElsewhere.Values, plain]);
            await db.SaveChangesAsync();
            var viewed = byNumber.Where(r => r.Category != AuditCategories.Search).Select(r => r.Id).ToList();
            Assert.Equal(viewed.Count, await db.AuditLogReadModels.Where(r => viewed.Contains(r.Id) && r.RestrictedRecordId != null)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.RestrictedRecordId, (Guid?)null)));
        }

        AsReaderWithout(Permissions.RestrictedSealed);
        var shown = (await RowsAsync(new(UserId: Custodian))).ToDictionary(r => r.Id);
        Assert.All(sealedRows, r => Assert.Equal((r.Key, AuditLogQueryExecutor.SealedRecordType), (r.Key, shown[r.Value.Id].RecordType)));
        Assert.All(byNumber, r => Assert.Equal((r.EventType, AuditLogQueryExecutor.SealedRecordType), (r.EventType, shown[r.Id].RecordType)));
        Assert.Equal((AuditSubjects.Incident, "Searched.", false), (shown[plain.Id].RecordType, shown[plain.Id].Message, shown[plain.Id].RecordRestricted));
        var masked = sealedRows.Values.Concat(byNumber).Select(r => r.Id).ToHashSet();
        foreach (var type in RestrictableRecordTypes.All)
        {
            var ofType = (await RowsAsync(new(RecordType: type, UserId: Custodian))).ToDictionary(r => r.Id);
            Assert.DoesNotContain(ofType.Keys, masked.Contains);
            if (viewedElsewhere.TryGetValue(type, out var viewedThere))
                Assert.Equal((type, false), (ofType[viewedThere.Id].RecordType, ofType[viewedThere.Id].RecordRestricted));
            if (type == AuditSubjects.Incident)
                Assert.All(elsewhere.Append(plain), r => Assert.Equal(("Searched.", false), (ofType[r.Id].Message, ofType[r.Id].RecordRestricted)));
        }
    }

    /// <summary>A sealed field contact, by its number.</summary>
    private async Task<long> SealedContactAsync()
    {
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync(), UserA, TestFieldContacts.Unidentified(30, 40));
        await using (var db = CreateDb())
        {
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
        }
        await SealAsync(AuditSubjects.FieldContact, contact.Id);
        return contact.RecordNumber;
    }

    /// <summary>
    /// In the super-user's viewer, which has no agency: a sealed record a search found is that there too. A case is not read past its agency, so a
    /// search that found one is withheld whichever report the case is on, as a row about a case is there, and does not say that one is sealed.
    /// </summary>
    [Fact]
    public async Task The_super_users_viewer_withholds_a_search_that_found_a_sealed_record_or_any_case()
    {
        var open = (await OfOneNumberAsync())[AuditSubjects.Incident];
        var closed = (await OfOneNumberAsync("26-FND08"))[AuditSubjects.Incident];
        var cases = new List<Guid>();
        await using (var db = CreateDb())
        {
            foreach (var report in new[] { open.Id, closed.Id })
            {
                var opened = CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == report), UserA, DateTime.UtcNow);
                db.Add(opened);
                cases.Add(opened.Id);
            }
            await db.SaveChangesAsync();
        }
        await SealAsync(AuditSubjects.Incident, closed.Id);

        var first = new AuditSubject(AuditSubjects.Incident, open.Id, open.Number);
        var ofSealed = Searched(first, AuditSubject.ById(AuditSubjects.Incident, closed.Id));
        var ofCases = cases.Select(id => Searched(first, AuditSubject.ById(AuditSubjects.Case, id))).ToList();
        var plain = Searched(first, AuditSubject.ById(AuditSubjects.Vehicle, Guid.NewGuid()));
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange([ofSealed, .. ofCases, plain]);
            await db.SaveChangesAsync();
        }

        ActAs(Reader, Guid.Empty);
        ActInRole(RoleNames.Super);
        async Task<Dictionary<Guid, AuditLogEntryDto>> ReadAsync(string? type = null) =>
            (await Send(new GetSuperAuditLogsQuery(Asked(new(RecordType: type, UserId: Custodian))))).Items.ToDictionary(r => r.Id);
        var shown = await ReadAsync();
        Assert.Equal((AuditLogQueryExecutor.SealedRecordType, AuditLogQueryExecutor.SealedMessage), (shown[ofSealed.Id].RecordType, shown[ofSealed.Id].Message));
        Assert.All(ofCases, r => Assert.Equal((AuditSubjects.Incident, AuditLogQueryExecutor.FoundWithheldMessage, string.Empty, true),
            (shown[r.Id].RecordType, shown[r.Id].Message, shown[r.Id].Payload, shown[r.Id].RecordRestricted)));
        Assert.Equal(("Searched.", false), (shown[plain.Id].Message, shown[plain.Id].RecordRestricted));
        var ofReports = await ReadAsync(AuditSubjects.Incident);
        Assert.DoesNotContain(ofSealed.Id, ofReports.Keys);
        Assert.All(ofCases.Append(plain), r => Assert.Contains(r.Id, ofReports.Keys));
    }

    /// <summary>
    /// Every reason for which the page withholds the text of a row about a record counts for a search that found the record behind another:
    /// a restriction on its report, a deletion, a name that closed records alone show or that is held for a court order itself, a victim's pseudonym.
    /// </summary>
    [Fact]
    public async Task Whatever_withholds_the_text_of_a_records_own_row_withholds_the_searchs()
    {
        var open = (await OfOneNumberAsync())[AuditSubjects.Incident];
        var (restricted, deleted, protecting) = (await CreateIncidentAsync(), await CreateIncidentAsync(open: false), await CreateIncidentAsync());
        var (hidden, known) = (await CreateNameAsync("MARLOW", "IRIS"), await CreateNameAsync("MARLOW", "JUNE"));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, restricted, hidden, suspect));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, open.Id, known, suspect));
        await Send(new RecordVictimPseudonymCommand(await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, protecting,
                await CreateNameAsync("HOLLAND", "VERA"), await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))),
            "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, restricted, nameof(RecordRestrictions.Sensitive), "Under review."));
        await Send(new SoftDeleteIncidentCommand(deleted));
        var held = await CreateNameAsync("MARLOW", "ADA");
        await HoldForCourtOrderAsync(AuditSubjects.Name, held);

        var first = new AuditSubject(AuditSubjects.Incident, open.Id, open.Number);
        AuditLogReadModel Behind(string type, Guid id) =>
            SearchedBy(nameof(FindPossibleDuplicateIncidentsQuery), first, AuditSubject.ById(type, id));
        AuditLogReadModel[] withheld =
        [
            Behind(AuditSubjects.Incident, restricted), Behind(AuditSubjects.Incident, deleted), Behind(AuditSubjects.Name, hidden),
            Behind(AuditSubjects.Incident, protecting), Behind(AuditSubjects.Name, held),
        ];
        var plain = Behind(AuditSubjects.Name, known);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange([.. withheld, plain]);
            await db.SaveChangesAsync();
        }

        // Read in full by who may see all of them.
        AsCustodian();
        var full = (await RowsAsync(new(UserId: Custodian))).ToDictionary(r => r.Id);
        Assert.All(withheld.Append(plain), r => Assert.Equal(("Searched.", false), (full[r.Id].Message, full[r.Id].RecordRestricted)));

        AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedSensitive, Permissions.IncidentDelete, Permissions.RecordsPseudonym,
            Permissions.CourtOrderCarryOut);
        var shown = (await RowsAsync(new(UserId: Custodian))).ToDictionary(r => r.Id);
        Assert.All(withheld, r => Assert.Equal(
            full[r.Id] with { Message = AuditLogQueryExecutor.FoundWithheldMessage, Payload = string.Empty, RecordRestricted = true }, shown[r.Id]));
        Assert.Equal(full[plain.Id], shown[plain.Id]);
        Assert.Equal([plain.Id], (await RowsAsync(new(SearchText: "Searched.", UserId: Custodian))).Select(r => r.Id));
    }

    /// <summary>
    /// Where the details of names are withheld, a search that can find a name reads the same whatever it found: a mark for a restricted record
    /// behind the first would say it of the person looked up.
    /// </summary>
    [Theory]
    [InlineData(nameof(SearchNamesQuery))]
    [InlineData(nameof(SearchAllQuery))]
    public async Task A_search_for_a_name_does_not_say_that_it_also_found_a_restricted_record(string request)
    {
        await PseudonymInForceAsync();
        var (open, restricted) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        var (known, alsoKnown, hidden) = (await CreateNameAsync("MARLOW", "JUNE"), await CreateNameAsync("MARLOW", "ADA"), await CreateNameAsync("MARLOW", "IRIS"));
        foreach (var (name, report) in new[] { (known, open), (alsoKnown, open), (hidden, restricted) })
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, name, suspect));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, restricted, nameof(RecordRestrictions.Sensitive), "Under review."));

        var first = AuditSubject.ById(AuditSubjects.Name, known);
        var plain = SearchedBy(request, first, AuditSubject.ById(AuditSubjects.Name, alsoKnown));
        var others = new[] { AuditSubject.ById(AuditSubjects.Name, hidden), AuditSubject.ById(AuditSubjects.Incident, restricted) }
            .Select(s => SearchedBy(request, first, s)).ToList();
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange([plain, .. others]);
            await db.SaveChangesAsync();
        }

        async Task<Dictionary<Guid, AuditLogEntryDto>> ReadAsync() => (await RowsAsync(new(UserId: Custodian)))
            .ToDictionary(r => r.Id, r => r with { Id = Guid.Empty, OccurredOnUtc = default });
        AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedSensitive, Permissions.RecordsPseudonym);
        var shown = await ReadAsync();
        Assert.Equal((true, false, null), (shown[plain.Id].NameDetailsWithheld, shown[plain.Id].RecordRestricted, shown[plain.Id].RecordNumber));
        Assert.All(others, r => Assert.Equal(shown[plain.Id], shown[r.Id]));

        // Who may see every protected name is told that something found is not shown to them.
        AsReaderWithout(Permissions.RestrictedSealed, Permissions.RestrictedSensitive);
        shown = await ReadAsync();
        Assert.Equal("Searched.", shown[plain.Id].Message);
        Assert.All(others, r => Assert.Equal(AuditLogQueryExecutor.FoundWithheldMessage, shown[r.Id].Message));
    }

    /// <summary>
    /// A search that showed a protected victim's true name notes the pseudonym on its row, whichever report that is on. The report was not found,
    /// and the searcher may not know of it, so its mark changes nothing of the row: it would say that the person looked up is on such a report.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_search_that_showed_a_victims_name_says_nothing_of_the_report_their_pseudonym_is_on(bool sealedReport, bool seesNames)
    {
        var (victim, report) = await PseudonymInForceAsync();
        var open = await CreateIncidentAsync();
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, open, victim, suspect));
        var other = await CreateNameAsync("MARLOW", "IRIS");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, open, other, suspect));
        if (sealedReport)
            await SealAsync(AuditSubjects.Incident, report);
        else
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report, nameof(RecordRestrictions.Sensitive), "Under review."));

        // The searcher holds the names and opens neither kind of closed record: to them the two people are alike.
        string[] closed = [Permissions.RestrictedSealed, Permissions.RestrictedSensitive];
        AsReaderWithout(closed);
        foreach (var (name, id) in new[] { ("HOLLAND", victim), ("MARLOW", other) })
        {
            Assert.Equal([id], (await Send(new SearchNamesQuery(NameContains: name))).Select(n => n.Id));
            Assert.Equal([id], (await Send(new SearchAllQuery(name))).GetAuditSubjects().Select(s => s.RecordId!.Value));
        }
        await using (var db = CreateDb())
            Assert.Equal(2, await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.Category == AuditCategories.Search)
                .CountAsync(r => r.Subjects.Any(s => s.RecordType == AuditSubjects.VictimPseudonym)));

        AsReaderWithout(seesNames ? closed : [.. closed, Permissions.RecordsPseudonym]);
        foreach (var asked in (AuditLogSearchRequest[])[new(), new(RecordType: AuditSubjects.Name), new(SortField: AuditLogSortFields.RecordType)])
        {
            var rows = (await RowsAsync(asked)).Where(r => r.Category == AuditCategories.Search).ToList();
            Assert.Equal(4, rows.Count);
            foreach (var search in rows.GroupBy(r => r.EventType))
            {
                Assert.Equal(2, search.Count());
                Assert.Single(search.Select(r => (r.RecordType, r.Message, r.RecordRestricted, r.NameDetailsWithheld, r.VictimPseudonymWithheld)).Distinct());
                Assert.All(search, r => Assert.Equal((false, !seesNames), (r.RecordRestricted, r.NameDetailsWithheld)));
            }
        }
    }
}

using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// A record's number finds the audit log's rows that only list it, and none of them whose text the page withholds (roadmap 1.4 PR 6b, 1.3 PR 4c): that one of
/// a restricted report, or of a hidden name, was found would say that it has to do with the record asked for.
/// </summary>
public sealed class ListedRecordAuditLogTests : AuditLogOfRecordsHarness
{
    private sealed record Records(IReadOnlyDictionary<string, (Guid Id, long Number)> Open, IReadOnlyDictionary<string, AuditSubject> Closed);

    /// <summary>
    /// Records that every reader here may see, one of each type, and one closed in each way the page knows: restricted, deleted, a victim's pseudonym on it, held
    /// for a court order, a name that is on closed records alone, sealed.
    /// </summary>
    private async Task<Records> RecordsAsync()
    {
        var open = await OfOneNumberAsync();
        var (restricted, deleted, protecting) = (await CreateIncidentAsync(), await CreateIncidentAsync(open: false), await CreateIncidentAsync());
        var (hidden, held) = (await CreateNameAsync("MARLOW", "IRIS"), await CreateNameAsync("MARLOW", "ADA"));
        await LinkAsync(restricted, hidden, "Suspect");
        await Send(new RecordVictimPseudonymCommand(await LinkAsync(protecting, await CreateNameAsync("HOLLAND", "VERA"), "Victim"),
            "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, restricted, nameof(RecordRestrictions.Sensitive), "Under review."));
        await Send(new SoftDeleteIncidentCommand(deleted));
        await HoldForCourtOrderAsync(AuditSubjects.Name, held);
        var underSeal = (await OfOneNumberAsync("26-FND08"))[AuditSubjects.Citation].Id;
        await SealAsync(AuditSubjects.Citation, underSeal);

        var (person, place) = (await CreateNameAsync("MARLOW", "JUNE"), await CreateLocationAsync());
        await LinkAsync(open[AuditSubjects.Incident].Id, person, "Suspect");
        await LinkStolenCashAsync(open[AuditSubjects.Incident].Id);
        await using var db = CreateDb();
        open[AuditSubjects.Name] = (person, await NumberOfAsync(person));
        open[AuditSubjects.Location] = (place, await db.Locations.Where(l => l.Id == place).Select(l => l.RecordNumber).SingleAsync());
        open[AuditSubjects.PropertyItem] = await db.PropertyItems.Select(i => new ValueTuple<Guid, long>(i.Id, i.RecordNumber)).SingleAsync();
        return new(open, new Dictionary<string, AuditSubject>
        {
            ["restricted"] = AuditSubject.ById(AuditSubjects.Incident, restricted),
            ["deleted"] = AuditSubject.ById(AuditSubjects.Incident, deleted),
            ["pseudonym"] = AuditSubject.ById(AuditSubjects.Incident, protecting),
            ["held"] = AuditSubject.ById(AuditSubjects.Name, held),
            ["hidden name"] = AuditSubject.ById(AuditSubjects.Name, hidden),
            ["sealed"] = AuditSubject.ById(AuditSubjects.Citation, underSeal),
            // As the comparison of two names for a merge names them (GetNameMergePreviewQuery).
            ["held, by its number"] = AuditSubject.ByNumber(AuditSubjects.Name, await NumberOfAsync(held)),
            ["hidden name, by its number"] = AuditSubject.ByNumber(AuditSubjects.Name, await NumberOfAsync(hidden)),
        });
    }

    private async Task<long> NumberOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task<Guid> LinkAsync(Guid incidentId, Guid nameId, string role) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    /// <summary>The rows of requests about one record each that name every open one beside it, as a view, a list and a refused command would.</summary>
    private async Task<Dictionary<string, List<Guid>>> LoggedAsync(Records records)
    {
        AuditSubject[] listed = [.. records.Open.Select(r => AuditSubject.ById(r.Key, r.Value.Id))];
        AuditLogReadModel[] About(AuditSubject own) =>
        [
            .. new[] { AuditKind.View, AuditKind.List, AuditKind.Change }.Select(kind => Logged(kind, kind.ToString(), "Asked" + kind, [own, .. listed.Where(s => s != own)])),
        ];
        var rows = records.Closed.ToDictionary(c => c.Key, c => About(c.Value));
        rows["open"] = About(listed.Single(s => s.RecordType == AuditSubjects.Arrest));
        await using var db = CreateDb();
        db.AuditLogReadModels.AddRange(rows.Values.SelectMany(r => r));
        await db.SaveChangesAsync();
        return rows.ToDictionary(r => r.Key, r => r.Value.Select(x => x.Id).ToList());
    }

    /// <summary>Which of <paramref name="rows"/> each open record's number finds, asked for with its type; the count beside the page says no more.</summary>
    private async Task AssertFindsAsync(Records records, Dictionary<string, List<Guid>> rows, Func<AuditLogSearchRequest, Task<AuditLogQueryResult>> read,
        IEnumerable<string> found, string[]? byItsOwnAlone = null)
    {
        var expected = found.SelectMany(f => rows[f]).ToHashSet();
        foreach (var (type, (_, number)) in records.Open)
        {
            // The number of the record that the open rows are filed under is on those rows, whoever lists it.
            var finds = byItsOwnAlone?.Contains(type) == true && type != AuditSubjects.Arrest ? [] : expected;
            var result = await read(new(RecordNumber: number, SubjectRecordType: type, UserId: Custodian));
            Assert.Equal(result.TotalCount, result.Items.Count);
            var asked = result.Items.Select(r => r.Id).Intersect(rows.Values.SelectMany(r => r)).ToHashSet();
            Assert.True(finds.SetEquals(asked), $"{type}: " + string.Join(", ", rows.Where(r => r.Value.Any(asked.Contains)).Select(r => r.Key)));
        }
    }

    private Task<AuditLogQueryResult> ReadAsync(AuditLogSearchRequest asked) => Send(new GetJurisdictionAuditLogsQuery(Asked(asked)));

    [Fact]
    public async Task A_number_finds_no_row_that_lists_its_record_and_whose_text_is_withheld_and_every_one_to_who_reads_them_in_full()
    {
        var records = await RecordsAsync();
        var rows = await LoggedAsync(records);

        // Nothing is withheld from the custodian, whom each number tells who asked for the record, whatever it was asked for with.
        AsCustodian();
        await AssertFindsAsync(records, rows, ReadAsync, rows.Keys);

        // Without one permission, the rows it opens are not found, and all the others are.
        foreach (var (without, closed) in new Dictionary<string, string[]>
                 {
                     [Permissions.RestrictedSensitive] = ["restricted", "hidden name", "hidden name, by its number"],
                     [Permissions.IncidentDelete] = ["deleted"],
                     [Permissions.CourtOrderCarryOut] = ["held", "held, by its number"],
                     [Permissions.RestrictedSealed] = ["sealed"],
                 })
        {
            AsReaderWithout(without);
            await AssertFindsAsync(records, rows, ReadAsync, rows.Keys.Except(closed));
            // They are in the log, under what the page shows of them.
            var shown = (await ReadAsync(new(UserId: Custodian))).Items.ToDictionary(r => r.Id);
            Assert.All(closed.SelectMany(c => rows[c]), id => Assert.Equal(string.Empty, shown[id].Payload));
        }

        // Where the names are withheld too, a name's and an item's numbers find no other record's row, as before.
        AsReaderWithout(Permissions.RecordsPseudonym);
        await AssertFindsAsync(records, rows, ReadAsync, ["restricted", "deleted", "sealed", "open"], byItsOwnAlone: [AuditSubjects.Name, AuditSubjects.PropertyItem]);

        AsReaderWithout(Permissions.RestrictedSensitive, Permissions.IncidentDelete, Permissions.CourtOrderCarryOut, Permissions.RestrictedSealed);
        await AssertFindsAsync(records, rows, ReadAsync, ["pseudonym", "open"]);
    }

    /// <summary>The super-user's viewer opens no restricted record and shows no victim's name of any agency.</summary>
    [Fact]
    public async Task In_the_super_users_log_a_number_finds_only_the_rows_shown_in_full()
    {
        var records = await RecordsAsync();
        var rows = await LoggedAsync(records);
        ActAs(Reader, Guid.Empty);
        ActInRole(RoleNames.Super);
        Task<AuditLogQueryResult> SuperReadsAsync(AuditLogSearchRequest asked) => Send(new GetSuperAuditLogsQuery(Asked(asked)));

        var shown = (await SuperReadsAsync(new(UserId: Custodian))).Items.ToDictionary(r => r.Id);
        var inFull = rows.Where(r => r.Value.All(id => shown[id].Payload.Length > 0)).Select(r => r.Key).ToList();
        Assert.Equal(["open"], inFull);
        await AssertFindsAsync(records, rows, SuperReadsAsync, inFull, byItsOwnAlone: [AuditSubjects.Name, AuditSubjects.PropertyItem]);
    }

    /// <summary>
    /// What the page writes by itself: somebody was refused a change of a report, and the row names the person they tried to put on it. The report is restricted, or
    /// is deleted afterwards.
    /// </summary>
    [Theory]
    [InlineData(Permissions.RestrictedSensitive)]
    [InlineData(Permissions.IncidentDelete)]
    public async Task The_number_of_a_person_does_not_find_a_refused_attempt_to_put_them_on_a_report_closed_to_the_reader(string opens)
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var deleted = opens == Permissions.IncidentDelete;
        var (report, person) = (await CreateIncidentAsync(open: !deleted), await CreateNameAsync("MARLOW", "JUNE"));
        if (!deleted)
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report, nameof(RecordRestrictions.Sensitive), "Under review."));
        AsCustodian();
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report, person, Guid.NewGuid()))); // no such role
        if (deleted)
            await Send(new SoftDeleteIncidentCommand(report));
        var number = await NumberOfAsync(person);
        async Task<List<AuditLogEntryDto>> AttemptsAsync(AuditLogSearchRequest asked) =>
            [.. (await RowsAsync(asked)).Where(r => r.EventType == nameof(LinkNameInvolvementCommand))];

        var full = Assert.Single(await AttemptsAsync(new(RecordNumber: number, SubjectRecordType: AuditSubjects.Name)));
        Assert.Equal((AuditSubjects.Incident, report, false, false), (full.RecordType, full.AggregateId, full.RecordRestricted, full.RecordDeleted));

        AsReaderWithout(opens);
        var masked = Assert.Single(await AttemptsAsync(new()));
        Assert.Equal((full.Id, !deleted, deleted, string.Empty), (masked.Id, masked.RecordRestricted, masked.RecordDeleted, masked.Payload));
        Assert.Empty(await AttemptsAsync(new(RecordNumber: number, SubjectRecordType: AuditSubjects.Name)));
        Assert.Empty(await AttemptsAsync(new(RecordNumber: number, SubjectRecordType: AuditSubjects.Name, Outcome: full.Outcome)));
    }

    /// <summary>
    /// An edit refused for possible duplicates says which it showed, by the number of the first. One of them is a hidden name, so the entry is found by the edited
    /// person's own number, its text withheld, and not by the other duplicate's or by its text.
    /// </summary>
    [Fact]
    public async Task An_edit_refused_for_a_hidden_duplicate_says_no_number_and_is_not_found_by_the_other_duplicates()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var born = new DateTime(1990, 5, 6);
        var (report, hidden) = (await CreateIncidentAsync(), await CreateNameAsync("MARLOW", "IRIS", born, ssn: "123456789"));
        var (other, edited) = (await CreateNameAsync("MARLOW", "IRIS", born), await CreateNameAsync("MARLOW", "JUNE"));
        await LinkAsync(report, hidden, "Suspect");
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report, nameof(RecordRestrictions.Sensitive), "Under review."));
        AsCustodian();
        await Send(new AcquireNameLockCommand(edited));
        await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(Versioned(new UpdateNameDetailsCommand(edited, NameTypes.Person, "MARLOW", "IRIS", null,
            null, null, born, null, null, null, null, null, null, null, null, null, null, "123456789", false, null))));
        var shown = $"Showed name {await NumberOfAsync(hidden)} and 1 more.";
        async Task<List<AuditLogEntryDto>> EditsAsync(AuditLogSearchRequest asked) => [.. (await RowsAsync(asked)).Where(r => r.EventType == nameof(UpdateNameDetailsCommand))];
        var (byEdited, byOther) = (new AuditLogSearchRequest(RecordNumber: await NumberOfAsync(edited), SubjectRecordType: AuditSubjects.Name),
            new AuditLogSearchRequest(RecordNumber: await NumberOfAsync(other), SubjectRecordType: AuditSubjects.Name));
        var full = Assert.Single(await EditsAsync(byEdited));
        Assert.EndsWith(shown, full.Message, StringComparison.Ordinal);
        Assert.Equal([full], await EditsAsync(byOther));
        Assert.Equal([full], await EditsAsync(new(SearchText: shown)));

        AsReaderWithout(Permissions.RestrictedSensitive);
        Assert.Equal(full with { Message = AuditLogQueryExecutor.ShowedWithheldMessage, Payload = string.Empty, RecordRestricted = true }, Assert.Single(await EditsAsync(byEdited)));
        Assert.Empty(await EditsAsync(byOther));
        Assert.Empty(await EditsAsync(new(SearchText: shown)));
    }

    /// <summary>A change that answered with a report, as the accepting of a suggestion does, says its number too, and is filed under something else.</summary>
    [Fact]
    public async Task A_change_that_says_the_number_of_the_report_it_showed_reads_as_a_row_about_that_report()
    {
        var (report, number) = (await OfOneNumberAsync())[AuditSubjects.Incident];
        AuditSubject[] named = [AuditSubject.ById(AuditSubjects.InterfaceSuggestion, Guid.NewGuid()), new(AuditSubjects.Incident, report, number)];
        var message = $"Change to suggestion. {AuditMessages.Shown(nameof(AcceptSuggestionCommand), named[1..])}";
        var row = AuditLogReadModel.CreateAccess(Entry(AuditKind.Change, nameof(AuditKind.Change), nameof(AcceptSuggestionCommand), named) with { Message = message, Payload = "{}" }, "Custodian");
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.Add(row);
            await db.SaveChangesAsync();
        }
        async Task<AuditLogEntryDto?> ShownAsync(AuditLogSearchRequest asked) => (await RowsAsync(asked)).SingleOrDefault(r => r.Id == row.Id);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report, nameof(RecordRestrictions.Sensitive), "Under review."));
        AsCustodian();
        var full = await ShownAsync(new());
        Assert.Contains($"incident {number}", full!.Message, StringComparison.Ordinal);

        AsReaderWithout(Permissions.RestrictedSensitive);
        Assert.Equal(full with { Message = AuditLogQueryExecutor.ShowedWithheldMessage, Payload = string.Empty, RecordRestricted = true }, await ShownAsync(new()));

        await SealAsync(AuditSubjects.Incident, report);
        AsReaderWithout(Permissions.RestrictedSealed);
        AssertSealed(full, (await ShownAsync(new()))!);
        Assert.Null(await ShownAsync(new(RecordType: AuditSubjects.InterfaceSuggestion)));
        Assert.Null(await ShownAsync(new(SearchText: message)));
    }

    /// <summary>
    /// The comparison of two names for a merge names both by their numbers alone, the first as its own. It keeps the mark of a hidden name, for everybody but
    /// who asked for one by its number and was told that there is none.
    /// </summary>
    [Fact]
    public async Task The_number_of_a_person_does_not_find_the_comparison_of_a_hidden_name_with_them()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var (report, hidden, person) = (await CreateIncidentAsync(), await CreateNameAsync("MARLOW", "IRIS"), await CreateNameAsync("MARLOW", "JUNE"));
        await LinkAsync(report, hidden, "Suspect");
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report, nameof(RecordRestrictions.Sensitive), "Under review."));
        var (first, second) = (await NumberOfAsync(hidden), await NumberOfAsync(person));
        AsCustodian();
        Assert.NotNull(await Send(new GetNameMergePreviewQuery(first, second)));
        async Task<List<AuditLogEntryDto>> ComparedAsync(AuditLogSearchRequest asked) =>
            [.. (await RowsAsync(asked)).Where(r => r.EventType == nameof(GetNameMergePreviewQuery))];
        var byPerson = new AuditLogSearchRequest(RecordNumber: second, SubjectRecordType: AuditSubjects.Name);
        var full = Assert.Single(await ComparedAsync(byPerson));
        Assert.Equal((AuditSubjects.Name, first, false), (full.RecordType, full.RecordNumber, full.RecordRestricted));

        AsReaderWithout(Permissions.RestrictedSensitive);
        var masked = Assert.Single(await ComparedAsync(new()));
        Assert.Equal((full.Id, true, string.Empty), (masked.Id, masked.RecordRestricted, masked.Payload));
        Assert.Empty(await ComparedAsync(byPerson));

        Assert.Null(await Send(new GetNameMergePreviewQuery(first, second)));
        var own = Assert.Single(await ComparedAsync(byPerson));
        Assert.Equal((Reader, false), (own.UserId, own.RecordRestricted));
        ActInRole(RoleNames.Super);
        ActAs(Guid.NewGuid(), Guid.Empty);
        Assert.DoesNotContain((await Send(new GetSuperAuditLogsQuery(Asked(byPerson)))).Items, r => r.EventType == nameof(GetNameMergePreviewQuery));
    }

    /// <summary>
    /// What closes a row need not be a mark of the reader's own agency: it can be a report that only another agency holds, which somebody here asked for by its id;
    /// a name that such a report hides, or one that the other agency sealed, from a custodian too; and a name on nothing but an arrest sealed here, for a custodian who reads no arrests.
    /// </summary>
    [Theory]
    [InlineData("another agency's held report", Permissions.CourtOrderCarryOut)]
    [InlineData("a name on another agency's held report", Permissions.CourtOrderCarryOut)]
    [InlineData("a name on another agency's sealed report", null)]
    [InlineData("a name on an arrest sealed here", Permissions.ArrestRead)]
    public async Task A_row_withheld_from_who_holds_nearly_every_permission_is_found_by_no_number_and_no_text(string of, string? without)
    {
        ActAs(UserB, AgencyB);
        ActWith(Permissions.All.ToHashSet());
        var (report, hidden) = (await CreateIncidentAsync(), await CreateNameAsync("MARLOW", "IRIS"));
        ActAs(UserA, AgencyA);
        var person = await CreateNameAsync("MARLOW", "JUNE");
        if (of == "a name on an arrest sealed here")
        {
            var arrest = (await OfOneNumberAsync())[AuditSubjects.Arrest].Id;
            await SealAsync(AuditSubjects.Arrest, arrest);
            await using var arrests = CreateDb();
            hidden = await arrests.Arrests.Where(a => a.Id == arrest).Select(a => a.NameId!.Value).SingleAsync();
        }
        else
        {
            ActAs(UserB, AgencyB);
            if (of != "another agency's held report")
                await LinkAsync(report, hidden, "Suspect");
            await using var marks = CreateDb();
            marks.Set<RestrictedRecord>().Add(of == "a name on another agency's sealed report"
                ? new RestrictedRecord(report, JurisdictionId, AgencyB, AuditSubjects.Incident, RecordRestrictions.Sealed, DateTime.UtcNow)
                : RestrictedRecord.HeldForCourtOrder(report, JurisdictionId, AgencyB, AuditSubjects.Incident, DateTime.UtcNow));
            await marks.SaveChangesAsync();
        }
        var row = Logged(AuditKind.Change, nameof(AuditKind.Change), "Asked",
            of == "another agency's held report" ? AuditSubject.ById(AuditSubjects.Incident, report) : AuditSubject.ById(AuditSubjects.Name, hidden),
            AuditSubject.ById(AuditSubjects.Name, person));
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.Add(row);
            await db.SaveChangesAsync();
        }
        AuditLogSearchRequest[] searches =
            [new(RecordNumber: await NumberOfAsync(person), SubjectRecordType: AuditSubjects.Name, UserId: Custodian), new(SearchText: row.Message, UserId: Custodian)];

        if (without is not null)
        {
            AsCustodian();
            foreach (var asked in searches)
                Assert.Contains((await ReadAsync(asked)).Items, r => r.Id == row.Id);
        }
        AsReaderWithout(without is null ? [] : [without]);
        var shown = Assert.Single((await ReadAsync(new(UserId: Custodian))).Items, r => r.Id == row.Id);
        Assert.Equal((true, string.Empty), (shown.RecordRestricted, shown.Payload));
        foreach (var asked in searches)
            Assert.DoesNotContain((await ReadAsync(asked)).Items, r => r.Id == row.Id);
    }

    /// <summary>However many rows list it: each is asked about, not the newest alone.</summary>
    [Fact]
    public async Task Every_row_that_lists_a_record_is_found_however_many_there_are()
    {
        ActAs(UserA, AgencyA);
        ActWith(Permissions.All.ToHashSet());
        var (open, person, restricted) = (await CreateIncidentAsync(), await CreateNameAsync("MARLOW", "JUNE"), await CreateIncidentAsync());
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, restricted, nameof(RecordRestrictions.Sensitive), "Under review."));
        var number = await NumberOfAsync(person);
        await using (var db = CreateDb())
        {
            db.AuditLogReadModels.AddRange(Enumerable.Range(0, AuditLogQueryExecutor.ListingCheckSize + 2).Select(i => Logged(AuditKind.View, nameof(AuditKind.View), "Asked",
                AuditSubject.ById(AuditSubjects.Incident, i % 500 == 0 ? restricted : open), AuditSubject.ById(AuditSubjects.Name, person))));
            await db.SaveChangesAsync();
        }
        var asked = new AuditLogSearchRequest(RecordNumber: number, SubjectRecordType: AuditSubjects.Name, UserId: Custodian);
        AsCustodian();
        Assert.Equal(AuditLogQueryExecutor.ListingCheckSize + 2, (await ReadAsync(asked)).TotalCount);
        AsReaderWithout(Permissions.RestrictedSensitive);
        Assert.Equal(AuditLogQueryExecutor.ListingCheckSize + 2 - 3, (await ReadAsync(asked)).TotalCount);
    }
}

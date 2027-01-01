using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;
using static Infrastructure.IntegrationTests.Audit.Integrity.AuditTombstoneScenarios;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Audit entries about a record that is gone (roadmap 1.20 PR 9): what they say of it is replaced, every check of the trail accepts that,
/// and accepts it from nobody but the application. On PostgreSQL: <c>PostgresAuditTombstoneTests</c>.
/// </summary>
public sealed class AuditTombstoneTests : IAsyncLifetime
{
    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-1_200);

    private AuditIntegrityHarness _h = null!;

    public async Task InitializeAsync()
    {
        _h = await AuditIntegrityHarness.SqliteAsync();
        await _h.StartAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Every_entry_that_names_a_removed_record_loses_it_and_every_chain_still_verifies(bool sealedFirst) =>
        ReplacesEveryEntryThatNamesTheRecordAsync(_h, sealedFirst);

    [Fact]
    public Task The_row_of_a_file_that_failed_its_check_goes_with_the_file_and_no_other_integrity_row_does() =>
        EmptiesTheRowOfAFileThatFailedItsCheckAsync(_h);

    // ---- Which entries, and what of them --------------------------------------------------------------------------

    [Fact]
    public async Task A_list_whose_first_record_goes_keeps_the_others_and_loses_the_number_where_its_words_say_it()
    {
        var (gone, stays) = (Guid.NewGuid(), Guid.NewGuid());
        AuditSubject[] both = [new(AuditSubjects.Arrest, gone, 71402), new(AuditSubjects.Arrest, stays, 71403)];
        var search = await _h.AccessAsync("Searched (SearchArrests): 2 results.", """{"Term":"burglary"}""", AuditKind.Search, subjects: both);
        var byNumber = await _h.AccessAsync("Searched (SearchArrests): 2 results.", """{"Number":"71402"}""", AuditKind.Search, subjects: both);
        var view = await _h.AccessAsync("Viewed arrest 71402 and 1 more (GetArrests).", """{"Sort":"Date"}""", subjects: both);
        var shown = await _h.AccessAsync("Rejected: change (CreateArrest). Showed arrest 71402 and 1 more.", "{}", subjects: [both[1], both[0]]);

        Assert.Equal(new AuditTombstoneCount(Line, 4, 4), Assert.Single(await _h.TombstoneAsync(Removal(gone))));

        foreach (var id in new[] { search, byNumber, view })
        {
            var row = await _h.RowAsync(id);
            Assert.Equal((AuditSubjects.Arrest, Guid.Empty, null, null, (int?)2), (row.RecordType, row.AggregateId, row.RecordNumber, row.RestrictedRecordId, row.SubjectCount));
            Assert.Equal([(0, null, null), (1, (Guid?)stays, (long?)71403)], (await _h.SubjectsOfAsync(id)).Select(s => (s.Ordinal, s.RecordId, s.RecordNumber)));
        }
        Assert.Equal(("Searched (SearchArrests): 2 results.", """{"Term":"burglary"}"""), await WordsAsync(search));
        Assert.Equal(("Searched (SearchArrests): 2 results.", AuditTombstone.Payload), await WordsAsync(byNumber));
        Assert.Equal((AuditTombstone.Message, """{"Sort":"Date"}"""), await WordsAsync(view));
        Assert.Equal((AuditTombstone.Message, "{}"), await WordsAsync(shown));
        Assert.Equal(stays, (await _h.RowAsync(shown)).AggregateId);
        await AssertVerifiesAsync();
    }

    /// <summary>A name record is the agencies' together. Every agency's entries lose it, and the one that removed it is told of its own, and of those of no agency.</summary>
    [Fact]
    public async Task Another_agencys_entries_lose_the_record_too_and_are_not_counted_for_the_one_that_removed_it()
    {
        var gone = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { NameId = gone });
        var (ours, theirs, nobodys) = (await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, payload: payload),
            await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyB, payload: payload), await _h.WriteAccessAsync(null, payload: payload));

        var counted = await _h.TombstoneAsync(Removal(gone) with { CountedFor = AuditIntegrityHarness.AgencyA });

        Assert.Equal(new AuditTombstoneCount(Line, 2, 0), Assert.Single(counted));
        foreach (var id in new[] { ours, theirs, nobodys })
            Assert.Equal(AuditTombstone.Payload, (await WordsAsync(id)).Payload);
        await AssertVerifiesAsync();
    }

    /// <summary>
    /// A list's row is marked with the sealed records it had, after them (3.3 D25). The mark is part of what the row's MAC covers, whether the
    /// lines are saved with the row or in one statement after it, and it goes with the record like the line that names it.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task The_mark_of_a_sealed_record_on_a_list_verifies_and_goes_with_the_record(int records)
    {
        var (gone, stays) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = _h.RawRecords())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(gone, AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA, AuditSubjects.Arrest,
                RecordRestrictions.Sealed, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        AuditSubject[] listed = [new(AuditSubjects.Arrest, gone, 71402), new(AuditSubjects.Arrest, stays, 71403)];
        var id = await _h.AccessAsync("Listed (GetArrests).", "{}", AuditKind.List, subjects: listed[..records]);

        // One record alone is on the row itself, and has no line.
        var lines = await _h.SubjectsOfAsync(id);
        Assert.Equal(records == 1 ? [(1, AuditSubjects.SealedRecord, gone)]
            : [(0, AuditSubjects.Arrest, gone), (1, AuditSubjects.Arrest, stays), (2, AuditSubjects.SealedRecord, gone)],
            lines.Select(s => (s.Ordinal, s.RecordType, s.RecordId!.Value)));
        Assert.Equal(records == 1 ? null : records, (await _h.RowAsync(id)).SubjectCount);
        await AssertVerifiesAsync();

        await _h.TombstoneAsync(Removal(gone));

        Assert.DoesNotContain(await _h.SubjectsOfAsync(id), s => s.RecordId == gone);
        await AssertVerifiesAsync();
    }

    /// <summary>
    /// A narrative that goes, listed alone, leaves the mark of the sealed arrest it was on, which stays. The mark is nothing that was listed, so
    /// the entry is still about the narrative alone and says nothing more; the same where the narrative was the last of several.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_mark_that_stays_keeps_nothing_of_what_the_entry_said_of_a_record_that_went(int records)
    {
        var (arrest, narratives) = (Guid.NewGuid(), new[] { Guid.NewGuid(), Guid.NewGuid() });
        await using (var db = _h.RawRecords())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(arrest, AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA, AuditSubjects.Arrest,
                RecordRestrictions.Sealed, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc)));
            var links = narratives.Select((id, i) =>
                new NarrativeLink(AuditIntegrityHarness.Jurisdiction, id, NarrativeOwnerTypes.Arrest, arrest, AuditIntegrityHarness.User, i)).ToList();
            links.ForEach(link => link.ClearDomainEvents()); // this context would write their rows with no MAC
            db.AddRange(links);
            await db.SaveChangesAsync();
        }
        var id = await _h.AccessAsync("Listed (GetNarratives).", """{"Term":"burglary"}""", AuditKind.List,
            subjects: narratives.Take(records).Select(n => AuditSubject.ById(AuditSubjects.Narrative, n)).ToArray());
        Assert.Equal((AuditSubjects.SealedRecord, (Guid?)arrest), (await _h.SubjectsOfAsync(id)).Select(s => (s.RecordType, s.RecordId)).Last());

        await _h.TombstoneAsync(Removal(narratives[..records]));

        var row = await _h.RowAsync(id);
        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload), (row.Message, row.Payload));
        Assert.Equal([(Guid?)arrest], (await _h.SubjectsOfAsync(id)).Select(s => s.RecordId).Where(r => r is not null));
        await AssertVerifiesAsync();
    }

    /// <summary>What was typed into a search can be the person's name: it goes with the last of what was found, and with any of it where the caller asks.</summary>
    [Fact]
    public async Task What_was_asked_goes_with_all_that_was_found_and_with_some_of_it_where_the_caller_says_so()
    {
        var (name, arrest, stays) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        const string words = "Searched (SearchAll): 2 results.", asked = """{"Term":"Marlowe Quillfeather"}""";
        var (ofName, ofArrest) = (AuditSubject.ById(AuditSubjects.Name, name), new AuditSubject(AuditSubjects.Arrest, arrest, 71402));
        var both = await _h.AccessAsync(words, asked, AuditKind.Search, subjects: [ofName, ofArrest]);
        var some = await _h.AccessAsync(words, asked, AuditKind.Search, subjects: [ofArrest, new AuditSubject(AuditSubjects.Arrest, stays, 71403)]);
        var nothing = await _h.AccessAsync("Listed (GetArrests): 2 results.", "{}", AuditKind.List, subjects: [new AuditSubject(AuditSubjects.Arrest, stays, 71403), ofArrest]);
        var other = await _h.AccessAsync(words, asked, AuditKind.Search, subjects: [new AuditSubject(AuditSubjects.Arrest, stays, 71403), AuditSubject.ById(AuditSubjects.Name, Guid.NewGuid())]);

        // One order after another: the entry still lists what the first left.
        await _h.TombstoneAsync(Removal(name));
        Assert.Equal((words, asked), await WordsAsync(both));
        await _h.TombstoneAsync(Removal(arrest));
        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload), await WordsAsync(both));
        Assert.Equal((words, asked), await WordsAsync(some));

        var later = await _h.AccessAsync(words, asked, AuditKind.Search, subjects: [ofArrest, new AuditSubject(AuditSubjects.Arrest, stays, 71403)]);
        var listed = await _h.AccessAsync("Listed (GetArrests): 2 results.", "{}", AuditKind.List, subjects: [new AuditSubject(AuditSubjects.Arrest, stays, 71403), ofArrest]);
        Assert.Equal(new AuditTombstoneCount(Line, 1, 2), Assert.Single(await _h.TombstoneAsync(Removal(arrest) with { WithWhatWasAsked = true })));

        Assert.Equal((words, AuditTombstone.Payload), await WordsAsync(later));
        Assert.Equal([(null, null), ((Guid?)stays, (long?)71403)], (await _h.SubjectsOfAsync(later)).Select(s => (s.RecordId, s.RecordNumber)));
        foreach (var id in new[] { nothing, listed })
            Assert.Equal(("Listed (GetArrests): 2 results.", "{}"), await WordsAsync(id));
        Assert.Equal((words, asked), await WordsAsync(other));
        await AssertVerifiesAsync();
    }

    [Fact]
    public async Task A_number_is_known_from_the_request_or_from_an_entry_that_has_it_beside_the_id()
    {
        var (known, told) = (Guid.NewGuid(), Guid.NewGuid());
        await _h.AccessAsync("Viewed arrest 5 (GetArrest).", "{}", subjects: new AuditSubject(AuditSubjects.Arrest, known, 5));
        var five = await _h.AccessAsync("Viewed arrest 5 (GetArrestByNumber).", """{"Number":5}""", subjects: AuditSubject.ByNumber(AuditSubjects.Arrest, 5));
        var six = await _h.AccessAsync("Viewed arrest 6 (GetArrestByNumber).", """{"Number":6}""", subjects: AuditSubject.ByNumber(AuditSubjects.Arrest, 6));
        var seven = await _h.AccessAsync("Viewed arrest 7 (GetArrestByNumber).", """{"Number":7}""", subjects: AuditSubject.ByNumber(AuditSubjects.Arrest, 7));

        await _h.TombstoneAsync(Removal(known, told) with { Numbers = new Dictionary<(string, long), Guid> { [(AuditSubjects.Arrest, 6)] = Line } });

        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload), await WordsAsync(five));
        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload), await WordsAsync(six));
        Assert.Equal(("Viewed arrest 7 (GetArrestByNumber).", """{"Number":7}"""), await WordsAsync(seven));
        await AssertVerifiesAsync();
    }

    [Fact]
    public async Task A_change_to_a_record_that_stays_loses_what_it_said_before_the_record_changed()
    {
        var (incident, involvement, person, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var at = DateTime.UtcNow.AddHours(-1);
        var described = await _h.ChangeAsync(incident, """{"Description":"Marlow broke in"}""", AuditSubjects.Incident, "Description: Marlow broke in.", "Described", at.AddMinutes(-9), incident);
        var closed = await _h.ChangeAsync(incident, """{"Status":"Closed","Reason":"Marlow confessed"}""", AuditSubjects.Incident, "Incident closed.", "Closed", at.AddMinutes(-8), incident);
        var ofPart = await _h.ChangeAsync(involvement, """{"Role":"Witness"}""", AuditSubjects.Involvement, "Involvement updated.", "Closed", at.AddMinutes(-7));
        var inOther = await _h.ChangeAsync(other, $$"""{"IncidentId":"{{incident}}"}""", AuditSubjects.Case, "Case opened.", "Closed", at.AddMinutes(-6));
        var after = await _h.ChangeAsync(incident, """{"Description":"rewritten"}""", AuditSubjects.Incident, "Description: rewritten.", "Described", at.AddMinutes(1), incident);
        var viewed = await _h.AccessAsync("Viewed incident 10023 (GetIncident).", """{"Section":"People"}""", at: at.AddMinutes(-5), subjects: new AuditSubject(AuditSubjects.Incident, incident, 10023));
        // Somebody taken out of the incident, on an entry with it and on one without.
        var both = await _h.AccessAsync("Viewed name 1001 (GetNameOnIncident).", $$"""{"IncidentId":"{{incident}}"}""", at: at.AddMinutes(-4), subjects: new AuditSubject(AuditSubjects.Name, person, 1001));
        var people = await _h.AccessAsync("Viewed incident 10023 and 1 more (GetPeople).", "{}", at: at.AddMinutes(-3),
            subjects: [new AuditSubject(AuditSubjects.Incident, incident, 10023), new AuditSubject(AuditSubjects.Name, person, 1001)]);
        var alone = await _h.AccessAsync("Viewed name 1001 (GetName).", "{}", at: at.AddMinutes(-2), subjects: new AuditSubject(AuditSubjects.Name, person, 1001));
        var later = await _h.AccessAsync("Viewed name 1001 (GetNameOnIncident).", $$"""{"IncidentId":"{{incident}}"}""", at: at.AddMinutes(2), subjects: new AuditSubject(AuditSubjects.Name, person, 1001));

        var counts = await _h.TombstoneAsync(new AuditTombstoneRequest(AuditIntegrityHarness.Jurisdiction)
        {
            Changed = new Dictionary<Guid, Guid> { [incident] = Line, [involvement] = OtherLine },
            ChangedBeforeUtc = at,
            PlainMessages = new HashSet<string> { "Closed" },
            People = [new AuditPersonOnRecord(person, incident, Line)],
        });

        Assert.Equal([new AuditTombstoneCount(Line, 4, 1), new AuditTombstoneCount(OtherLine, 1, 0)], counts.OrderByDescending(c => c.Entries));
        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload), await WordsAsync(described));
        Assert.Equal(("Incident closed.", AuditTombstone.Payload), await WordsAsync(closed));
        Assert.Equal((incident, (Guid?)incident), await RecordAsync(closed));
        Assert.Equal(("Involvement updated.", AuditTombstone.Payload), await WordsAsync(ofPart));
        Assert.Equal((involvement, null), await RecordAsync(ofPart));
        Assert.Equal(("Case opened.", AuditTombstone.Payload), await WordsAsync(inOther));
        Assert.Equal(("Description: rewritten.", """{"Description":"rewritten"}"""), await WordsAsync(after));
        Assert.Equal(("Viewed incident 10023 (GetIncident).", """{"Section":"People"}"""), await WordsAsync(viewed));

        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload), await WordsAsync(both));
        Assert.Equal((Guid.Empty, incident), await RecordAsync(both)); // still read as the incident's
        Assert.Equal(("Viewed incident 10023 and 1 more (GetPeople).", "{}"), await WordsAsync(people));
        Assert.Equal([(Guid?)incident, null], (await _h.SubjectsOfAsync(people)).Select(s => s.RecordId));
        Assert.Equal((person, null), await RecordAsync(alone));
        Assert.Equal((person, (Guid?)incident), await RecordAsync(later));
        await AssertVerifiesAsync();
    }

    /// <summary>An export of a case lists the people on it by number, and a search for somebody can find no more than the report they were on.</summary>
    /// <summary>
    /// The old and new values of a text go by the record that was asked for its texts, though there is none to read now: it was cleared, or the part of the
    /// record that held it was deleted. What holds no text of it stays, and so do another record's and a later change.
    /// </summary>
    [Fact]
    public async Task A_text_that_is_no_longer_there_goes_from_the_values_of_the_record_that_was_asked_for_it()
    {
        var (incident, part, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var at = DateTime.UtcNow.AddHours(-1);
        static string Values(string entity, Guid id, Guid of, string act, string field, string? old, string? now) =>
            $$"""{"Changes":[{"Entity":"{{entity}}","Id":"{{id}}","Of":["Incident:{{of}}"],"Act":"{{act}}","Fields":[{"Field":"{{field}}","Old":{{JsonSerializer.Serialize(old)}},"New":{{JsonSerializer.Serialize(now)}}}]}]}""";
        async Task<Guid> ChangeAsync(string payload, int minutes, Guid? about = null) =>
            await _h.ChangeAsync(about ?? incident, payload, AuditSubjects.Incident, "Incident changed.", "Closed", at.AddMinutes(minutes), about ?? incident);
        var cleared = await ChangeAsync(Values("Incident", incident, incident, "Changed", "Description", "Marlow broke in", null), -9);
        var deleted = await ChangeAsync(Values("Remark", part, incident, "Removed", "Words", "Marlow again", null), -8);
        string[] kept =
        [
            Values("Incident", incident, incident, "Changed", "Status", "Open", "Closed"), // not a text
            Values("Remark", part, incident, "Changed", "Words", null, null), // nothing said
            Values("Remark", part, other, "Removed", "Words", "Of another report", null),
            """{"Changes":["Description"],"Description":"The event's own"}""",
        ];
        var stay = new List<Guid>();
        foreach (var payload in kept)
            stay.Add(await ChangeAsync(payload, -7, other));
        var later = Values("Incident", incident, incident, "Changed", "Description", null, "Rewritten");
        stay.Add(await ChangeAsync(later, 1));

        var counts = await _h.TombstoneAsync(new AuditTombstoneRequest(AuditIntegrityHarness.Jurisdiction)
        {
            Asked = new Dictionary<Guid, Guid> { [incident] = Line },
            Texts = new HashSet<(string, string)> { ("Incident", "Description"), ("Remark", "Words") },
            ChangedBeforeUtc = at,
            PlainMessages = new HashSet<string> { "Closed" },
        });

        Assert.Equal([new AuditTombstoneCount(Line, 2, 0)], counts);
        foreach (var id in new[] { cleared, deleted })
            Assert.Equal(("Incident changed.", AuditTombstone.Payload), await WordsAsync(id));
        foreach (var (id, payload) in stay.Zip(kept.Append(later)))
            Assert.Equal(("Incident changed.", payload), await WordsAsync(id));
        await AssertVerifiesAsync();
    }

    [Fact]
    public async Task Somebody_taken_out_of_a_record_goes_by_number_too_and_from_what_was_typed_to_find_it()
    {
        var (incident, person, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var at = DateTime.UtcNow.AddHours(-1);
        AuditSubject[] ofPacket = [new(AuditSubjects.Incident, incident, 10023), AuditSubject.ByNumber(AuditSubjects.Name, 1001), AuditSubject.ByNumber(AuditSubjects.Name, 1002)];
        var packet = await _h.AccessAsync("Exported incident 10023 and 2 more (ExportFilingPacket).", "{}", AuditKind.Export, at.AddMinutes(-9), ofPacket);
        var ofOther = await _h.AccessAsync("Exported incident 10024 and 1 more (ExportFilingPacket).", "{}", AuditKind.Export, at.AddMinutes(-8),
            new AuditSubject(AuditSubjects.Incident, other, 10024), AuditSubject.ByNumber(AuditSubjects.Name, 1001));
        var sameNumber = await _h.AccessAsync("Viewed incident 10023 and 1 more (GetVehicles).", "{}", AuditKind.View, at.AddMinutes(-7),
            new AuditSubject(AuditSubjects.Incident, incident, 10023), AuditSubject.ByNumber(AuditSubjects.Vehicle, 1001));
        var found = await _h.AccessAsync("Searched (SearchIncidents): 1 result.", """{"SearchTerm":"Marlow"}""", AuditKind.Search, at.AddMinutes(-6), new AuditSubject(AuditSubjects.Incident, incident, 10023));
        var foundOther = await _h.AccessAsync("Searched (SearchIncidents): 1 result.", """{"SearchTerm":"Marlow"}""", AuditKind.Search, at.AddMinutes(-5), new AuditSubject(AuditSubjects.Incident, other, 10024));
        var foundSince = await _h.AccessAsync("Searched (SearchIncidents): 1 result.", """{"SearchTerm":"door"}""", AuditKind.Search, at.AddMinutes(5), new AuditSubject(AuditSubjects.Incident, incident, 10023));
        await _h.SealAllAsync();

        var counts = await _h.TombstoneAsync(new AuditTombstoneRequest(AuditIntegrityHarness.Jurisdiction)
        {
            Changed = new Dictionary<Guid, Guid> { [incident] = Line },
            ChangedBeforeUtc = at,
            WithWhatWasAsked = true,
            People = [new AuditPersonOnRecord(person, incident, Line, 1001)],
        });

        Assert.Equal(new AuditTombstoneCount(Line, 1, 1), Assert.Single(counts));
        Assert.Equal([(incident, 10023L), (null, null), (null, (long?)1002)], (await _h.SubjectsOfAsync(packet)).Select(s => (s.RecordId, s.RecordNumber)));
        Assert.Equal([1001L], (await _h.SubjectsOfAsync(ofOther)).Skip(1).Select(s => s.RecordNumber));
        Assert.Equal([1001L], (await _h.SubjectsOfAsync(sameNumber)).Skip(1).Select(s => s.RecordNumber));
        Assert.Equal(("Searched (SearchIncidents): 1 result.", AuditTombstone.Payload), await WordsAsync(found));
        Assert.Equal(incident, (await _h.RowAsync(found)).AggregateId);
        Assert.Equal(("Searched (SearchIncidents): 1 result.", """{"SearchTerm":"Marlow"}"""), await WordsAsync(foundOther));
        Assert.Equal(("Searched (SearchIncidents): 1 result.", """{"SearchTerm":"door"}"""), await WordsAsync(foundSince));
        await AssertVerifiesAsync();
    }

    [Fact]
    public async Task Only_the_jurisdictions_entries_from_the_time_asked_for_are_touched()
    {
        var gone = Guid.NewGuid();
        var since = DateTime.UtcNow.AddHours(-1);
        var early = await _h.ChangeAsync(gone, "{}", at: since.AddMinutes(-1));
        var late = await _h.ChangeAsync(gone, "{}", at: since.AddMinutes(1));

        Assert.Empty(await _h.TombstoneAsync(new AuditTombstoneRequest(Guid.NewGuid()) { Removed = new Dictionary<Guid, Guid> { [gone] = Line } }));
        Assert.Equal(new AuditTombstoneCount(Line, 1, 0), Assert.Single(await _h.TombstoneAsync(Removal(gone) with { WrittenSinceUtc = since })));

        Assert.Equal((gone, gone), await RecordAsync(early));
        Assert.Equal((Guid.Empty, null), await RecordAsync(late));
    }

    [Fact]
    public async Task Content_is_replaced_only_in_the_callers_transaction_and_with_nothing_of_the_callers_unsaved()
    {
        await using var scope = _h.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tombstones = scope.ServiceProvider.GetRequiredService<IAuditTombstones>();
        var id = await _h.ChangeAsync(Guid.NewGuid(), "{}");
        var gone = (await _h.RowAsync(id)).AggregateId;

        await Assert.ThrowsAsync<InvalidOperationException>(() => tombstones.ReplaceAsync(db, Removal(gone), CancellationToken.None));
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            Assert.Single(await tombstones.ReplaceAsync(db, Removal(gone), CancellationToken.None));
            Assert.Empty(db.ChangeTracker.Entries());
        }
        // Rolled back with the rest of what the caller did.
        Assert.Equal(gone, (await RecordAsync(id)).AggregateId);
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.Redaction));

        await using (await db.Database.BeginTransactionAsync())
        {
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA, "k", "v"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => tombstones.ReplaceAsync(db, Removal(gone), CancellationToken.None));
        }
    }

    // ---- What the checks accept -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("none")]
    [InlineData("no MAC")]
    [InlineData("flag cleared")]
    [InlineData("another jurisdiction")]
    [InlineData("another entry")]
    [InlineData("another digest")]
    [InlineData("another tombstone")]
    [InlineData("altered")]
    public async Task Content_replaced_by_anyone_but_the_application_is_still_altered_content(string forgery)
    {
        await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA);
        var target = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: 1);
        var other = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: 1);
        await _h.SealAllAsync();
        var was = await _h.RowAsync(target);

        // Emptied by hand, with a backing row as good as whoever has the database, and not the key, can make it.
        var empty = await _h.RowAsync(target);
        empty.Empty(AuditContentParts.Message | AuditContentParts.Payload | AuditContentParts.Record);
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == target).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Message, empty.Message).SetProperty(r => r.Payload, empty.Payload)
                .SetProperty(r => r.AggregateId, empty.AggregateId).SetProperty(r => r.RecordNumber, empty.RecordNumber));
        var digest = AuditCanonical.Sha256(AuditCanonical.Content(empty, []));
        var zeros = new string('0', 64);
        var backing = AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Integrity, ActionType = IntegrityActions.Redaction, EventType = AuditTombstoner.Writer, Outcome = AuditOutcomes.Succeeded,
            Severity = "Information", OccurredOnUtc = DateTime.UtcNow, Source = AuditSources.System,
            JurisdictionId = forgery == "another jurisdiction" ? Guid.NewGuid() : AuditIntegrityHarness.Jurisdiction, AgencyId = AuditIntegrityHarness.AgencyA,
            Subjects = [AuditSubject.ById(AuditSubjects.AuditEntry, forgery == "another entry" ? other : target)],
            Message = "The content of an audit entry was removed.",
            Payload = new AuditRedaction(target, forgery == "another digest" ? zeros : was.ContentDigest!, forgery == "another tombstone" ? zeros : digest).ToPayload(),
        }, null);
        // The last ones are of the application's own making, so that what is wrong with them is the only thing wrong.
        if (forgery is "no MAC" or "flag cleared")
            await using (var db = _h.RawRecords())
            {
                db.AuditLogReadModels.Add(backing);
                await db.SaveChangesAsync();
            }
        else if (forgery != "none")
            await using (var scope = _h.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.AuditLogReadModels.Add(backing);
                await db.SaveChangesAsync();
            }
        if (forgery == "flag cleared")
        {
            await _h.SealAllAsync();
            Assert.Equal(AuditSealFlags.Unauthenticated, (await _h.RowAsync(backing.Id)).SealFlag);
            await using var db = _h.RawRecords();
            await db.AuditLogReadModels.Where(r => r.Id == backing.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.SealFlag, (string?)null));
        }
        if (forgery == "altered")
            await using (var db = _h.RawRecords())
                await db.AuditLogReadModels.Where(r => r.Id == backing.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Severity, "Warning"));

        await _h.VerifyAsync(full: true);

        Assert.Contains(await _h.BreaksAsync(), b => b.ChainId == AccessChain && b.Sequence == was.ChainSequence && b.Kind == AuditBreakKinds.AlteredContent);
        // The same backing, whole and the application's, is accepted: the forgeries fail for what is wrong with them.
        if (forgery is "none")
        {
            await using (var auth = _h.RawAccounts())
                await auth.AuditChainBreaks.ExecuteDeleteAsync();
            await using var scope = _h.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AuditLogReadModels.Add(backing);
            await db.SaveChangesAsync();
            await _h.VerifyAsync(full: true);
            Assert.DoesNotContain(await _h.BreaksAsync(), b => b.Kind == AuditBreakKinds.AlteredContent);
        }
    }

    [Fact]
    public async Task An_entry_altered_before_its_content_was_replaced_is_still_found_altered()
    {
        var gone = Guid.NewGuid();
        var id = await _h.ChangeAsync(gone, """{"Suspect":"Marlow"}""");
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Message, "Something else."));

        await _h.TombstoneAsync(Removal(gone));
        await _h.VerifyAsync(full: true);

        Assert.Contains(await _h.BreaksAsync(), b => b.Sequence == 1 && b.Kind == AuditBreakKinds.AlteredContent);
    }

    [Fact]
    public async Task An_entry_replaced_twice_and_again_after_its_content_came_back_verifies_each_time()
    {
        var (first, second, stays) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        AuditSubject[] three = [new(AuditSubjects.Name, stays, 1001), new(AuditSubjects.Name, first, 1002), new(AuditSubjects.Name, second, 1003)];
        var id = await _h.AccessAsync("Searched (SearchNames): 3 results.", """{"Term":"x"}""", AuditKind.Search, subjects: three);
        await _h.SealAllAsync();

        await _h.TombstoneAsync(Removal(first));
        await AssertVerifiesAsync();
        await _h.TombstoneAsync(Removal(second));
        await AssertVerifiesAsync();
        Assert.Equal([(Guid?)stays, null, null], (await _h.SubjectsOfAsync(id)).Select(s => s.RecordId));

        // As a restored table brings it back, with the backing rows of both.
        await using (var db = _h.RawRecords())
            foreach (var (subject, i) in three.Select((s, i) => (s, i)))
                await db.Set<AuditEntrySubjectReadModel>().Where(s => s.AuditEntryId == id && s.Ordinal == i)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.RecordId, subject.RecordId).SetProperty(s => s.RecordNumber, subject.RecordNumber));
        await AssertVerifiesAsync();
        // The other one first, then both at once.
        await _h.TombstoneAsync(Removal(second));
        await AssertVerifiesAsync();
        await _h.TombstoneAsync(Removal(first, second));
        await AssertVerifiesAsync();
        Assert.Equal(4, (await _h.IntegrityRowsAsync(IntegrityActions.Redaction)).Count);
    }

    [Fact]
    public async Task Retention_removes_past_an_entry_whose_content_was_replaced()
    {
        var gone = Guid.NewGuid();
        var old = new List<Guid>
        {
            await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, at: Old),
            await _h.AccessAsync("Viewed arrest 5 (GetArrest).", "{}", at: Old.AddMinutes(1), subjects: new AuditSubject(AuditSubjects.Arrest, gone, 5)),
            await _h.AccessAsync("Searched (SearchArrests): 2 results.", "{}", AuditKind.Search, at: Old.AddMinutes(2),
                subjects: [new AuditSubject(AuditSubjects.Arrest, gone, 5), new AuditSubject(AuditSubjects.Arrest, Guid.NewGuid(), 6)]),
            await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, at: Old.AddMinutes(3)),
        };
        await _h.SealAllAsync();
        await _h.TombstoneAsync(Removal(gone));
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.Retention.ApplyAsync(CancellationToken.None)).Removed); // a period starts to count
        _h.Clock.Now += TimeSpan.FromDays(31);

        var result = await _h.Retention.ApplyAsync(CancellationToken.None);

        Assert.Equal(old.Count, result.Removed);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
        // What backed the replacement stays: that chain is never cut.
        Assert.Equal(2, (await _h.IntegrityRowsAsync(IntegrityActions.Redaction)).Count);
    }

    [Fact]
    public async Task Replacing_the_content_of_an_entry_with_an_acknowledged_break_does_not_open_the_break_again()
    {
        var gone = Guid.NewGuid();
        var id = await _h.AccessAsync("Viewed arrest 5 (GetArrest).", "{}", subjects: new AuditSubject(AuditSubjects.Arrest, gone, 5));
        await _h.SealAllAsync();
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == id).ExecuteUpdateAsync(set => set.SetProperty(r => r.UserDisplayName, "Someone else"));
        await _h.VerifyAsync(full: true);
        var scope = new AuditIntegrityScope(AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA);
        await using (var auth = _h.RawAccounts())
        {
            var alert = await auth.AuditAlerts.AsNoTracking().SingleAsync();
            await using var services = _h.Services.CreateAsyncScope();
            Assert.Equal(AuditAcknowledgementOutcome.Acknowledged, (await services.ServiceProvider.GetRequiredService<IAuditIntegrity>()
                .AcknowledgeAsync(scope, alert.Id, "Known: a support script.", AuditIntegrityHarness.User, CancellationToken.None)).Outcome);
        }

        await _h.TombstoneAsync(Removal(gone));
        await _h.SealAllAsync();

        var verified = await _h.VerifyAsync(full: true);
        Assert.Equal((0, 1), (verified.Breaks, verified.Acknowledged));
        // Another change to it does.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.Id == id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Message, "Nothing happened."));
        Assert.True((await _h.VerifyAsync(full: true)).Breaks > 0);
    }

    [Fact]
    public async Task After_the_key_is_lost_a_replaced_entry_is_one_whose_key_is_not_there_and_not_an_altered_one()
    {
        var gone = Guid.NewGuid();
        await _h.ChangeAsync(gone, """{"Suspect":"Marlow"}""");
        await _h.SealAllAsync();
        await _h.TombstoneAsync(Removal(gone));
        await _h.SealAllAsync();

        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAsync();
        await _h.VerifyAsync(full: true);

        Assert.All(await _h.BreaksAsync(), b => Assert.Equal(AuditBreakKinds.KeyUnavailable, b.Kind));
    }

    private async Task<(string Message, string Payload)> WordsAsync(Guid id) => await _h.RowAsync(id) is var row ? (row.Message, row.Payload) : default;
    private async Task<(Guid AggregateId, Guid? Stamped)> RecordAsync(Guid id) => await _h.RowAsync(id) is var row ? (row.AggregateId, row.RestrictedRecordId) : default;

    private async Task AssertVerifiesAsync()
    {
        await _h.SealAllAsync();
        await _h.VerifyAsync(full: true);
        Assert.Empty((await _h.BreaksAsync()).Select(b => (b.ChainId, b.Sequence, b.Kind, b.Detail)));
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Audit.Integrity;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>Audit entries that name a record in each of the ways one can, for the tests on SQLite and on PostgreSQL.</summary>
internal static class AuditTombstoneScenarios
{
    public static readonly Guid Line = Guid.NewGuid();
    public static readonly Guid OtherLine = Guid.NewGuid();

    public static string AccessChain { get; } =
        AuditChains.For(AuditCategories.Of(AuditKind.View), AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA);

    public static AuditTombstoneRequest Removal(params Guid[] gone) => new(AuditIntegrityHarness.Jurisdiction) { Removed = gone.ToDictionary(id => id, _ => Line) };

    /// <summary>A change row, as a save writes one.</summary>
    public static async Task<Guid> ChangeAsync(
        this AuditIntegrityHarness h, Guid aggregateId, string payload, string recordType = AuditSubjects.Arrest, string message = "Arrest updated.",
        string eventType = "ArrestDetailsUpdatedDomainEvent", DateTime? at = null, Guid? stamped = null)
    {
        var row = AuditLogReadModel.Create(
            Guid.NewGuid(), Guid.NewGuid(), eventType, "Information", at ?? DateTime.UtcNow, AuditIntegrityHarness.Jurisdiction, aggregateId, 3, recordType,
            "Updated", AuditIntegrityHarness.User, message, payload, userDisplayName: "Officer Tester", agencyId: AuditIntegrityHarness.AgencyA);
        if (stamped is { } record)
            row.StampRestrictedRecord(record);
        await h.SaveAsync(row);
        return row.Id;
    }

    /// <summary>An access row, as a request writes one.</summary>
    public static async Task<Guid> AccessAsync(
        this AuditIntegrityHarness h, string message, string payload, AuditKind kind = AuditKind.View, DateTime? at = null, params AuditSubject[] subjects)
    {
        var row = AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(kind), ActionType = kind.ToString(), EventType = "GetThingQuery", RequestName = "GetThingQuery",
            Outcome = AuditOutcomes.Succeeded, Severity = "Information", OccurredOnUtc = at ?? DateTime.UtcNow,
            JurisdictionId = AuditIntegrityHarness.Jurisdiction, AgencyId = AuditIntegrityHarness.AgencyA, UserId = AuditIntegrityHarness.User,
            Source = AuditSources.Web, SessionId = "sid-1", CorrelationId = Guid.NewGuid(), DurationMs = 5,
            Message = message, Payload = payload, Subjects = subjects, ResultCount = subjects.Length > 1 ? subjects.Length : null,
        }, "Officer Tester");
        await h.SaveAsync(row);
        return row.Id;
    }

    private static async Task SaveAsync(this AuditIntegrityHarness h, AuditLogReadModel row)
    {
        await using var scope = h.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Shared.Infrastructure.Persistence.AppDbContext>();
        db.AuditLogReadModels.Add(row);
        await db.SaveChangesAsync();
    }

    public static async Task<List<AuditEntrySubjectReadModel>> SubjectsOfAsync(this AuditIntegrityHarness h, Guid entry)
    {
        await using var db = h.RawRecords();
        return await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(s => s.AuditEntryId == entry).OrderBy(s => s.Ordinal).ToListAsync();
    }

    /// <summary>Everything the audit tables hold, as text: what nothing of a removed record may be in.</summary>
    public static async Task<string> EverythingAsync(this AuditIntegrityHarness h)
    {
        await using var db = h.RawRecords();
        return string.Join('\n', (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().OrderBy(r => r.Id).ToListAsync())
            .Select(r => $"{r.Id} {r.AggregateId} {r.RestrictedRecordId} {r.RecordNumber} {r.Message} {r.Payload}")
            .Concat((await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().OrderBy(s => s.Id).ToListAsync()).Select(s => $"{s.AuditEntryId} {s.RecordId} {s.RecordNumber}")));
    }

    /// <summary>
    /// The whole of it on one database: every way an entry names a record, before and after the entries are sealed, and the chains after it.
    /// </summary>
    public static async Task ReplacesEveryEntryThatNamesTheRecordAsync(AuditIntegrityHarness h, bool sealedFirst)
    {
        var (arrest, link, incident, other, incidentChange) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var own = await h.ChangeAsync(arrest, $$"""{"AggregateId":"{{arrest}}","Suspect":"Marlow"}""", stamped: arrest);
        var inPayload = await h.ChangeAsync(incident, $$"""{"LinkId":"{{link:N}}","Remarks":"Marlow booked"}""", AuditSubjects.Incident, "Arrest 71402 linked.", stamped: incident);
        var inMessage = await h.ChangeAsync(incidentChange, "{}", AuditSubjects.Incident, $"Part {arrest.ToString().ToUpperInvariant()} was read.");
        var stamped = await h.ChangeAsync(other, """{"Title":"Marlow's statement"}""", AuditSubjects.Narrative, "Narrative \"Marlow's statement\" created.", stamped: arrest);
        var viewed = await h.AccessAsync("Viewed arrest 71402 (GetArrest).", "{}", subjects: new AuditSubject(AuditSubjects.Arrest, arrest, 71402));
        var byNumber = await h.AccessAsync("Viewed arrest 71402 (GetArrestByNumber).", """{"RecordNumber":71402}""", subjects: AuditSubject.ByNumber(AuditSubjects.Arrest, 71402));
        var listed = await h.AccessAsync("Searched (SearchArrests): 3 results.", """{"Term":"burglary"}""", AuditKind.Search, subjects:
        [
            new AuditSubject(AuditSubjects.Arrest, other, 71401), new AuditSubject(AuditSubjects.Arrest, arrest, 71402), AuditSubject.ByNumber(AuditSubjects.Arrest, 71402),
        ]);
        var kept = new[]
        {
            await h.ChangeAsync(other, $$"""{"AggregateId":"{{other}}"}""", stamped: other),
            await h.AccessAsync("Viewed citation 71402 (GetCitation).", """{"RecordNumber":71402}""", subjects: AuditSubject.ByNumber(AuditSubjects.Citation, 71402)),
            await h.WriteAccessAsync(AuditIntegrityHarness.AgencyB, subjects: 2),
        };
        var before = new List<string>();
        foreach (var id in kept)
            before.Add(Contents(await h.RowAsync(id)));
        if (sealedFirst)
        {
            await h.SealAllAsync();
            Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
        }
        var was = await h.RowAsync(own);

        var counts = await h.TombstoneAsync(Removal(arrest, link));

        Assert.Equal(new AuditTombstoneCount(Line, 6, 2), Assert.Single(counts));
        var text = await h.EverythingAsync();
        Assert.DoesNotContain(arrest.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(link.ToString("N"), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Marlow", text);
        Assert.DoesNotContain("arrest 71402", text, StringComparison.OrdinalIgnoreCase);

        // Who did what kind of thing, and when, is there as it was, with the digest and the MAC of what was written.
        var row = await h.RowAsync(own);
        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload, Guid.Empty, null, null), (row.Message, row.Payload, row.AggregateId, row.RecordNumber, row.RestrictedRecordId));
        Assert.Equal((was.OccurredOnUtc, was.UserId, was.UserDisplayName, was.EventType, was.ActionType, was.RecordType, was.ContentDigest, was.RowMac, was.Hash),
            (row.OccurredOnUtc, row.UserId, row.UserDisplayName, row.EventType, row.ActionType, row.RecordType, row.ContentDigest, row.RowMac, row.Hash));
        // One about a record that stays is still about it.
        row = await h.RowAsync(inPayload);
        Assert.Equal((AuditTombstone.Message, AuditTombstone.Payload, incident, (Guid?)incident), (row.Message, row.Payload, row.AggregateId, row.RestrictedRecordId));
        Assert.Equal(incidentChange, (await h.RowAsync(inMessage)).AggregateId);
        row = await h.RowAsync(stamped);
        Assert.Equal((other, null, AuditTombstone.Message), (row.AggregateId, row.RestrictedRecordId, row.Message));
        Assert.Null((await h.RowAsync(viewed)).RecordNumber);
        Assert.Null((await h.RowAsync(byNumber)).RecordNumber);
        // One that lists it among others keeps what was searched for, how many were found, and the others.
        row = await h.RowAsync(listed);
        Assert.Equal(("Searched (SearchArrests): 3 results.", """{"Term":"burglary"}""", other, 71401L), (row.Message, row.Payload, row.AggregateId, row.RecordNumber));
        Assert.Equal([(other, 71401L), (null, null), (null, null)], (await h.SubjectsOfAsync(listed)).Select(s => (s.RecordId, s.RecordNumber)));
        for (var i = 0; i < kept.Length; i++)
            Assert.Equal(before[i], Contents(await h.RowAsync(kept[i])));

        // Each is backed by a row that names the entry and the two digests, and nothing else.
        var backings = await h.IntegrityRowsAsync(IntegrityActions.Redaction);
        Assert.Equal(new[] { own, inPayload, inMessage, stamped, viewed, byNumber, listed }.Order(), backings.Select(b => b.AggregateId).Order());
        var backing = backings.Single(b => b.AggregateId == own);
        Assert.Equal((AuditSubjects.AuditEntry, AuditTombstoner.Writer, null, null, (Guid?)AuditIntegrityHarness.AgencyA),
            (backing.RecordType, backing.EventType, backing.UserId, backing.CorrelationId, backing.AgencyId));
        Assert.Equal(was.ContentDigest, AuditRedaction.Of(backing)!.ContentDigest);

        await h.SealAllAsync();
        var verified = await h.VerifyAsync(full: true);
        Assert.Equal((0, 0), (verified.Breaks, verified.Acknowledged));
        await using (var db = h.RawRecords())
            Assert.False(await db.AuditLogReadModels.AnyAsync(r => r.SealFlag != null));

        // Nothing is left of it, so nothing is done again.
        Assert.Empty(await h.TombstoneAsync(Removal(arrest, link)));
        Assert.Equal(backings.Count, (await h.IntegrityRowsAsync(IntegrityActions.Redaction)).Count);
    }

    /// <summary>
    /// A file that failed its check is told of in an integrity row, which names the file and the record it is on: the one kind that can be emptied. It goes
    /// with its record, or with the file alone; any other integrity row stays as it is.
    /// </summary>
    public static async Task EmptiesTheRowOfAFileThatFailedItsCheckAsync(AuditIntegrityHarness h)
    {
        var (arrest, itsFile, incident, file, order) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var withRecord = await h.FailedCheckAsync(itsFile, AuditSubject.ById(AuditSubjects.Arrest, arrest), "7-1");
        var alone = await h.FailedCheckAsync(file, AuditSubject.ById(AuditSubjects.Incident, incident), "8-2");
        var another = await h.FailedCheckAsync(Guid.NewGuid(), AuditSubject.ById(AuditSubjects.Incident, incident), "8-3");
        var ofOrder = await h.IntegrityAsync(IntegrityActions.RestoredRecordsRemoved, "Checked.", "{}", AuditSubject.ById(AuditSubjects.CourtOrder, order));
        await h.SealAllAsync();

        await h.TombstoneAsync(Removal(arrest, itsFile, file, order));

        foreach (var id in new[] { withRecord, alone })
        {
            var row = await h.RowAsync(id);
            Assert.Equal((AuditSubjects.Attachment, Guid.Empty, AuditTombstone.Message, AuditTombstone.Payload), (row.RecordType, row.AggregateId, row.Message, row.Payload));
        }
        Assert.Equal([null, null], (await h.SubjectsOfAsync(withRecord)).Select(s => s.RecordId));
        Assert.Equal([null, incident], (await h.SubjectsOfAsync(alone)).Select(s => s.RecordId));
        Assert.StartsWith("Attachment 8-3:", (await h.RowAsync(another)).Message, StringComparison.Ordinal);
        Assert.Equal((order, "Checked."), ((await h.RowAsync(ofOrder)).AggregateId, (await h.RowAsync(ofOrder)).Message));
        await h.SealAllAsync();
        Assert.Equal(0, (await h.VerifyAsync(full: true)).Breaks);
    }

    /// <summary>The row <c>AttachmentIntegrityAlarm</c> writes.</summary>
    private static Task<Guid> FailedCheckAsync(this AuditIntegrityHarness h, Guid file, AuditSubject on, string reference) =>
        h.IntegrityAsync(IntegrityActions.RecordFileMismatch, $"Attachment {reference}: its stored file is missing, so it was not served.",
            $$"""{"reference":"{{reference}}","expectedSha256":"ab","actualSha256":null,"problem":"Missing"}""", AuditSubject.ById(AuditSubjects.Attachment, file), on);

    public static async Task<Guid> IntegrityAsync(this AuditIntegrityHarness h, string action, string message, string payload, params AuditSubject[] subjects)
    {
        var row = AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Integrity, ActionType = action, EventType = "Check", Outcome = AuditOutcomes.Succeeded, Severity = "Critical",
            OccurredOnUtc = DateTime.UtcNow, JurisdictionId = AuditIntegrityHarness.Jurisdiction, AgencyId = AuditIntegrityHarness.AgencyA,
            Source = AuditSources.System, Subjects = subjects, Message = message, Payload = payload,
        }, null);
        await h.SaveAsync(row);
        return row.Id;
    }

    public static string Contents(AuditLogReadModel r) => $"{r.AggregateId} {r.RecordNumber} {r.RestrictedRecordId} {r.Message} {r.Payload}";
}

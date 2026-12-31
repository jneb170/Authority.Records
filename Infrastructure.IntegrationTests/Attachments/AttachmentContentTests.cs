using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentContent;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Attachments;

/// <summary>
/// Roadmap 1.8 PR 4b, serving a file (D16 to D18 with A7, D23, D24): the content view shows an image a browser may show
/// inline; a download hands out any kind as stored, under a name made of its reference and its record's number, and is an
/// export on the output log, Completed with its access row. Nothing is served until the whole stored file has hashed to the
/// SHA-256 recorded with it: one that does not, or is missing, raises an integrity row and is refused with no output logged.
/// A file whose scan could not answer is served to nobody. A file of a restricted record opens that record, and a refused
/// attempt is a refused attempt on it.
/// </summary>
public sealed class AttachmentContentTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly Guid OtherOfficer = Guid.NewGuid();

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();
    private readonly SwitchedScanner _scanner = new();
    private readonly WriterSwitch _writer = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner>(_scanner);
        services.AddScoped<IAuditWriter>(sp => new SwitchedWriter(
            new ScopedAuditWriter(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<AuditDisplayNameCache>()), _writer));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    private sealed class SwitchedScanner : IAttachmentScanner
    {
        public AttachmentScanVerdict Verdict { get; set; } = AttachmentScanVerdict.NotScanned;

        public Task<AttachmentScanVerdict> ScanAsync(Stream content, CancellationToken cancellationToken) => Task.FromResult(Verdict);
    }

    private sealed class WriterSwitch
    {
        /// <summary>The request whose access row cannot be written, if any.</summary>
        public string? FailRequest { get; set; }
    }

    private sealed class SwitchedWriter(IAuditWriter inner, WriterSwitch state) : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            state.FailRequest is { } request && entry.EventType == request
                ? throw new InvalidOperationException("The audit store is unavailable.")
                : inner.WriteAsync(entry, cancellationToken);
    }

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    private async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, byte[] bytes, string fileName = "photo.jpg", string type = Photo)
    {
        var upload = await _uploads.BufferAsync(bytes, fileName);
        return await Send(new AddAttachmentCommand(ownerType, ownerId, upload, type, "Front door"));
    }

    private async Task<long> RecordNumberAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
    }

    private static async Task<byte[]> ReadAllAsync(AttachmentContent content)
    {
        using var copy = new MemoryStream();
        await content.Content.CopyToAsync(copy);
        return copy.ToArray();
    }

    private async Task<List<AuditLogReadModel>> RowsAsync(string eventType)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.EventType == eventType).OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    private async Task<List<RecordOutput>> OutputsAsync()
    {
        await using var db = CreateDb();
        return await db.RecordOutputs.IgnoreQueryFilters().ToListAsync();
    }

    // ---- What is served ----

    [Fact]
    public async Task The_content_of_an_image_is_its_stored_bytes_with_its_sniffed_type_and_no_output_is_logged()
    {
        var incidentId = await CreateIncidentAsync();
        var bytes = TestUploads.Jpeg();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, bytes);

        await using (var content = await Send(new GetAttachmentContentQuery(file.Id)))
        {
            Assert.Equal(("image/jpeg", (long)bytes.Length, file.Sha256), (content.ContentType, content.Length, content.Sha256));
            Assert.Null(content.FileName);
            Assert.Null(content.OutputNumber);
            Assert.Equal(bytes, await ReadAllAsync(content));
        }

        Assert.Empty(await OutputsAsync());
        var view = Assert.Single(await RowsAsync(nameof(GetAttachmentContentQuery)));
        Assert.Equal((AuditCategories.Of(AuditKind.View), AuditOutcomes.Succeeded), (view.Category, view.Outcome));
        // Its row names the file (and, among its subjects, the record it is on).
        Assert.Equal((file.Id, AuditSubjects.Attachment), (view.AggregateId, view.RecordType));
    }

    [Fact]
    public async Task A_pdf_is_not_shown_inline_and_downloads_as_an_opaque_file_named_by_its_reference_and_record()
    {
        var incidentId = await CreateIncidentAsync();
        var recordNumber = await RecordNumberAsync(incidentId);
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Pdf(), "Alma's statement.pdf", "ScannedDocument");

        var inline = await Assert.ThrowsAsync<AttachmentUnavailableException>(() => Send(new GetAttachmentContentQuery(file.Id)));
        Assert.Equal(AttachmentUnavailableException.NotInline, inline.Reason);
        Assert.Equal("Attachment not found.", inline.Message);
        Assert.Empty(_store.Opened);

        await using var download = await Send(new DownloadAttachmentCommand(file.Id));
        Assert.Equal("application/octet-stream", download.ContentType);
        // Never the original name, typed on the uploader's device (D17).
        Assert.Equal($"{file.Reference}-{recordNumber}.pdf", download.FileName);
        Assert.Equal(TestUploads.Pdf(), await ReadAllAsync(download));

        // Neither the original name nor the title is written to any row (D22), but among the values of the file's own change (1.4, "Old and new values").
        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => new { a.Message, a.Payload }).ToListAsync();
        Assert.DoesNotContain(rows, row => (row.Message + AuditLogValues.WithoutValues(row.Payload)).Contains("Alma", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_download_is_an_export_on_the_output_log_completed_in_the_save_of_its_access_row()
    {
        var incidentId = await CreateIncidentAsync();
        var recordNumber = await RecordNumberAsync(incidentId);
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());

        string? number;
        await using (var download = await Send(new DownloadAttachmentCommand(file.Id)))
        {
            Assert.Equal("image/jpeg", download.ContentType);
            Assert.Equal($"{file.Reference}-{recordNumber}.jpg", download.FileName);
            number = download.OutputNumber;
        }

        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.Export, RecordOutputs.Attachment, RecordOutputs.File, RecordOutputs.Completed),
            (output.Kind, output.OutputType, output.Format, output.Outcome));
        Assert.Equal((AuditSubjects.Incident, (Guid?)incidentId, (long?)recordNumber),
            (output.SubjectRecordType, output.SubjectId, output.SubjectRecordNumber));
        // By its reference and kind, never its title or original name.
        Assert.Equal($"{file.Reference}, {RecordFileKinds.Image}", output.FilterDescription);
        Assert.Equal((1, 0), (output.RowCount, output.WithheldCount));
        Assert.Equal(RecordOutputs.FormatNumber(output.Year, output.Number), number);

        await using var db = CreateDb();
        var change = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.ActionType == "Exported");
        Assert.Equal($"Attachment {file.Reference}, Image of incident (record {recordNumber}) prepared for download (file as stored). Output {number}.",
            change.Message);
        var access = Assert.Single(await RowsAsync(nameof(DownloadAttachmentCommand)));
        Assert.Equal((AuditCategories.Of(AuditKind.Export), AuditOutcomes.Succeeded), (access.Category, access.Outcome));
        Assert.Equal(file.SizeBytes, access.ResponseBytes);
    }

    [Fact]
    public async Task A_cases_file_downloads_under_its_incidents_number_and_is_logged_on_the_case()
    {
        var incidentId = await CreateIncidentAsync();
        var recordNumber = await RecordNumberAsync(incidentId);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var file = await AddAsync(AttachmentOwnerTypes.Case, caseId, TestUploads.Jpeg());

        await using (var download = await Send(new DownloadAttachmentCommand(file.Id)))
            Assert.Equal($"{file.Reference}-{recordNumber}.jpg", download.FileName);

        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((AuditSubjects.Case, (Guid?)caseId, (long?)recordNumber), (output.SubjectRecordType, output.SubjectId, output.SubjectRecordNumber));
    }

    // ---- What is not ----

    [Fact]
    public async Task A_file_whose_scan_could_not_answer_is_served_to_nobody_and_still_listed()
    {
        var incidentId = await CreateIncidentAsync();
        _scanner.Verdict = AttachmentScanVerdict.Failed;
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        Assert.Equal(AttachmentScanStatuses.Pending, file.ScanStatus);

        var content = await Assert.ThrowsAsync<AttachmentUnavailableException>(() => Send(new GetAttachmentContentQuery(file.Id)));
        var download = await Assert.ThrowsAsync<AttachmentUnavailableException>(() => Send(new DownloadAttachmentCommand(file.Id)));

        Assert.All([content, download], e => Assert.Equal(AttachmentUnavailableException.NotScannedClean, e.Reason));
        Assert.Empty(_store.Opened);
        Assert.Empty(await OutputsAsync());
        Assert.Equal(AttachmentScanStatuses.Pending, (await Send(new GetAttachmentQuery(file.Id))).ScanStatus);
        // Refused as an id that does not exist is, with why on the row.
        var row = Assert.Single(await RowsAsync(nameof(GetAttachmentContentQuery)));
        Assert.Equal(AuditOutcomes.NotFound, row.Outcome);
        Assert.Equal(AttachmentUnavailableException.NotScannedClean, JsonDocument.Parse(row.Payload).RootElement.GetProperty("Reason").GetString());
    }

    private async Task<string> StorageKeyAsync(Guid attachmentId)
    {
        await using var db = CreateDb();
        return await db.Attachments.IgnoreQueryFilters().Where(a => a.Id == attachmentId).Select(a => a.StorageKey).SingleAsync();
    }

    [Theory]
    [InlineData("changed", AttachmentFileProblem.Mismatch)]
    [InlineData("missing", AttachmentFileProblem.Missing)]
    [InlineData("unopenable", AttachmentFileProblem.Unreadable)]
    [InlineData("unreadable", AttachmentFileProblem.Unreadable)]
    public async Task A_stored_file_that_no_longer_matches_its_hash_is_missing_or_unreadable_is_refused_with_an_integrity_row(
        string state, AttachmentFileProblem problem)
    {
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        var key = await StorageKeyAsync(file.Id);
        switch (state)
        {
            case "changed":
                await _store.PutAsync(key, new MemoryStream(TestUploads.Jpeg(4_000)), CancellationToken.None);
                break;
            case "missing":
                await _store.DeleteAsync(key, CancellationToken.None);
                break;
            case "unopenable":
                // There, but the host took its permissions away: the store's fault, never the caller's refusal.
                _store.FailOpen = k => k == key ? new UnauthorizedAccessException("Access to the path is denied.") : null;
                break;
            default:
                // Opened, then a read error part way through the hash: the stream opened is closed again.
                _store.FailReads = true;
                break;
        }

        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => Send(new GetAttachmentContentQuery(file.Id)));
        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => Send(new DownloadAttachmentCommand(file.Id)));

        // Hashed whole before a byte went out (A7): nothing logged as handed out, every stream opened closed again.
        Assert.Empty(await OutputsAsync());
        Assert.Equal(state is "changed" or "unreadable" ? 2 : 0, _store.Opened.Count);
        Assert.All(_store.Opened, stream => Assert.False(stream.CanRead));
        var alarms = await RowsAsync(AttachmentIntegrityAlarm.Writer);
        Assert.Equal([nameof(GetAttachmentContentQuery), nameof(DownloadAttachmentCommand)], alarms.Select(a => a.RequestName));
        Assert.All(alarms, alarm =>
        {
            Assert.Equal((AuditCategories.Integrity, IntegrityActions.RecordFileMismatch, "Critical"), (alarm.Category, alarm.ActionType, alarm.Severity));
            Assert.Equal(UserA, alarm.UserId);
            // About the file, and through it the record it is on, so the log's viewer can withhold it as a row about that record.
            Assert.Equal((file.Id, AuditSubjects.Attachment, 2), (alarm.AggregateId, alarm.RecordType, alarm.SubjectCount));
            var payload = JsonDocument.Parse(alarm.Payload).RootElement;
            Assert.Equal(file.Sha256, payload.GetProperty("expectedSha256").GetString());
            Assert.Equal(problem.ToString(), payload.GetProperty("problem").GetString());
            if (problem == AttachmentFileProblem.Mismatch)
                Assert.NotEqual(file.Sha256, payload.GetProperty("actualSha256").GetString());
            else
                Assert.Equal(JsonValueKind.Null, payload.GetProperty("actualSha256").ValueKind);
            Assert.DoesNotContain("Front door", alarm.Payload + alarm.Message);
            Assert.DoesNotContain("denied", alarm.Payload + alarm.Message);
            Assert.DoesNotContain("device", alarm.Payload + alarm.Message);
        });
        // The requests themselves failed, as a fault, not a refusal.
        Assert.Equal(AuditOutcomes.Failed, Assert.Single(await RowsAsync(nameof(GetAttachmentContentQuery))).Outcome);
        Assert.Equal(AuditOutcomes.Failed, Assert.Single(await RowsAsync(nameof(DownloadAttachmentCommand))).Outcome);
    }

    [Fact]
    public async Task A_file_is_refused_with_no_alarm_lost_when_the_integrity_row_cannot_be_written()
    {
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        await _store.DeleteAsync(await StorageKeyAsync(file.Id), CancellationToken.None);
        _writer.FailRequest = AttachmentIntegrityAlarm.Writer;

        // Refused as before (the alarm never throws; its row's failure is logged as critical), not as an audit outage.
        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => Send(new GetAttachmentContentQuery(file.Id)));

        Assert.Empty(await RowsAsync(AttachmentIntegrityAlarm.Writer));
        Assert.Equal(AuditOutcomes.Failed, Assert.Single(await RowsAsync(nameof(GetAttachmentContentQuery))).Outcome);
    }

    [Fact]
    public async Task A_store_whose_streams_cannot_seek_is_refused_rather_than_serve_a_second_unchecked_read()
    {
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        _store.ForwardOnly = true;

        await Assert.ThrowsAsync<NotSupportedException>(() => Send(new DownloadAttachmentCommand(file.Id)));

        // Opened once, never read on, and closed; nothing logged as handed out.
        Assert.False(Assert.Single(_store.Opened).CanRead);
        Assert.Empty(await OutputsAsync());
    }

    [Fact]
    public async Task A_file_the_user_may_not_see_is_not_found_and_its_stored_file_is_never_opened()
    {
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());

        // Another officer who reads only their own reports.
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.Equal("Attachment not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentContentQuery(file.Id)))).Message);
        Assert.Equal("Attachment not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DownloadAttachmentCommand(file.Id)))).Message);
        // An id that does not exist, in the same words.
        Assert.Equal("Attachment not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DownloadAttachmentCommand(Guid.NewGuid())))).Message);

        Assert.Empty(_store.Opened);
        Assert.Empty(await OutputsAsync());
    }

    // ---- Restricted records (D24) ----

    [Fact]
    public async Task A_restricted_reports_file_opens_the_report_and_a_refused_attempt_is_a_refused_attempt_on_it()
    {
        // UserA writes a report with a 14-year-old suspect: Juvenile. Its case follows it.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var suspect = await CreateNameAsync("YOUNG", "SAM", YearsAgo(14));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        ActWith(null);
        var caseId = await Send(new OpenCaseCommand(incidentId));
        var caseFile = await AddAsync(AttachmentOwnerTypes.Case, caseId, TestUploads.Jpeg());
        var removed = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        await Send(new RemoveAttachmentCommand(removed.Id, "Added in error."));

        // A supervisor, who holds restricted.juvenile, looks at the photo, downloads it and looks at the case's: each request
        // opened the record the file is on (a view's row is coalesced per record, as a record page's is).
        var holder = Guid.NewGuid();
        ActAs(holder, AgencyA);
        ActWith(new HashSet<string>(Supervisor) { Permissions.RecordsDelete });
        await using (await Send(new GetAttachmentContentQuery(file.Id))) { }
        await using (await Send(new DownloadAttachmentCommand(file.Id))) { }
        await using (await Send(new GetAttachmentContentQuery(caseFile.Id))) { }
        // A removed file still opens its record for whoever may see it (D8).
        await using (await Send(new DownloadAttachmentCommand(removed.Id))) { }

        // An officer who took no part is refused, as for the report itself.
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetAttachmentContentQuery(file.Id)));
        await DrainRefusalChecksAsync();

        var opened = (await RowsAsync(IRestrictedRecordAccessLog.Opened)).Where(r => r.UserId == holder).ToList();
        Assert.Equal(4, opened.Count);
        Assert.Contains(opened, r => (r.AggregateId, r.RecordType, r.RequestName) == (incidentId, AuditSubjects.Incident, nameof(GetAttachmentContentQuery)));
        Assert.Equal(2, opened.Count(r => (r.AggregateId, r.RecordType, r.RequestName) == (incidentId, AuditSubjects.Incident, nameof(DownloadAttachmentCommand))));
        Assert.Contains(opened, r => (r.AggregateId, r.RecordType, r.RequestName) == (caseId, AuditSubjects.Case, nameof(GetAttachmentContentQuery)));
        var refused = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Equal((incidentId, OtherOfficer, nameof(GetAttachmentContentQuery)), (refused.AggregateId, refused.UserId, refused.RequestName));
    }

    // ---- When the trail cannot be written ----

    [Fact]
    public async Task A_download_whose_access_row_cannot_be_written_is_refused_with_its_file_closed_and_its_output_left_prepared()
    {
        var incidentId = await CreateIncidentAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, incidentId, TestUploads.Jpeg());
        _writer.FailRequest = nameof(DownloadAttachmentCommand);

        await Assert.ThrowsAsync<AuditUnavailableException>(() => Send(new DownloadAttachmentCommand(file.Id)));

        Assert.All(_store.Opened, stream => Assert.False(stream.CanRead));
        Assert.NotEmpty(_store.Opened);
        // Prepared, never Completed: the file did not count as handed out without its row.
        Assert.Equal(RecordOutputs.Prepared, Assert.Single(await OutputsAsync()).Outcome);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Attachments;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.8 PR 5: files on records over HTTP, against the real host. The multipart upload read as it arrives, the list,
/// details, edit, content, download, removal and restore; the transport's own refusals (the host's size, the form, two
/// uploads at once, the antiforgery header before a byte is read) and the requests' (the agency's size and kinds, the
/// record's count, lock and visibility, the pseudonym rule), each with its problem code; D17's headers; and a file that
/// fails its SHA-256 before or while it is sent.
/// </summary>
/// <remarks>
/// The host here allows <see cref="Host.HostMegabytes"/> MB a file and <see cref="Host.HostUploadsAtOnce"/> uploads at once.
/// Agency A keeps the defaults; agency B is narrowed (<see cref="NarrowAgencyBAsync"/>) to 1 MB, 10 files a record and
/// images only.
/// </remarks>
public sealed class AttachmentApiTests(AttachmentApiTests.Host host) : IClassFixture<AttachmentApiTests.Host>
{
    /// <summary>One of the <c>AttachmentType</c> list's defaults, taken while the agency has no items of its own (A11).</summary>
    private const string Photo = "ScenePhotograph";

    private const int Megabyte = 1024 * 1024;

    // ---- The lifecycle ----

    [Fact]
    public async Task AnIncidentsFile_IsUploadedListedChangedServedRemovedAndRestored()
    {
        var officerAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(officerAccount);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var incident = await CreateIncidentAsync(officer);
        var list = $"/api/v1/incidents/{incident}/attachments";

        var empty = await JsonAsync(await officer.GetAsync(list));
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.False(empty.GetProperty("newFilesWithheld").GetBoolean());

        var jpeg = Jpeg();
        var created = await officer.PostAsync(list, Form(jpeg, fileName: "IMG_0001 Alma Smith.jpg", title: "Front door",
            description: "From the porch", takenAt: "2026-12-01T14:30:00-06:00"));
        var added = await JsonAsync(created, HttpStatusCode.Created);
        var id = added.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/attachments/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal("Incident", added.GetProperty("ownerType").GetString());
        Assert.Equal(incident, added.GetProperty("ownerId").GetGuid());
        Assert.Equal("Front door", added.GetProperty("title").GetString());
        Assert.Equal(Photo, added.GetProperty("typeCode").GetString());
        Assert.Equal("Image", added.GetProperty("fileKind").GetString());
        Assert.Equal("image/jpeg", added.GetProperty("contentType").GetString());
        Assert.Equal(jpeg.Length, added.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(jpeg)), added.GetProperty("sha256").GetString());
        Assert.Equal(new DateTime(2026, 12, 1, 20, 30, 0, DateTimeKind.Utc), added.GetProperty("takenAtUtc").GetDateTime().ToUniversalTime());
        var reference = added.GetProperty("reference").GetString()!;

        var listed = Assert.Single((await JsonAsync(await officer.GetAsync(list))).GetProperty("items").EnumerateArray());
        Assert.Equal(id, listed.GetProperty("id").GetGuid());

        // The details change at the version read; a change over a newer one is refused, and one with none is a validation error.
        var version = (await JsonAsync(await officer.GetAsync($"/api/v1/attachments/{id}"))).GetProperty("version").GetInt64();
        var changed = await JsonAsync(await officer.SendAsync(HttpMethod.Patch, $"/api/v1/attachments/{id}",
            new { typeCode = Photo, title = "Front door, wide", expectedVersion = version }));
        Assert.Equal("Front door, wide", changed.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("description").ValueKind); // left out: cleared
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(await officer.SendAsync(HttpMethod.Patch,
            $"/api/v1/attachments/{id}", new { typeCode = Photo, title = "Stale", expectedVersion = version }), HttpStatusCode.Conflict)));
        var noVersion = await Problem.ReadAsync(await officer.SendAsync(HttpMethod.Patch, $"/api/v1/attachments/{id}",
            new { typeCode = Photo, title = "No version" }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(noVersion));
        Assert.True(HasError(noVersion, "ExpectedVersion"));

        // Shown inline as stored, with D17's headers and no file name.
        var content = await officer.GetAsync($"/api/v1/attachments/{id}/content");
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal("image/jpeg", content.Content.Headers.ContentType?.MediaType);
        Assert.Equal(jpeg, await content.Content.ReadAsByteArrayAsync());
        AssertServedSafely(content);
        Assert.Null(content.Content.Headers.ContentDisposition);

        // Downloaded under a generated name, never the one typed on the device.
        var recordNumber = (await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incident}"))).GetProperty("recordNumber").GetInt64();
        var download = await officer.PostAsync($"/api/v1/attachments/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(jpeg, await download.Content.ReadAsByteArrayAsync());
        AssertServedSafely(download);
        var disposition = download.Content.Headers.ContentDisposition!;
        Assert.Equal("attachment", disposition.DispositionType);
        Assert.Equal($"{reference}-{recordNumber}.jpg", disposition.FileNameStar ?? disposition.FileName?.Trim('"'));
        Assert.DoesNotContain("Alma", download.Content.Headers.ToString());

        // Removed with a reason by a holder of records.delete, who still sees it; restored.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await officer.SendAsync(HttpMethod.Delete, $"/api/v1/attachments/{id}", new { reason = "Added in error" }), HttpStatusCode.Forbidden)));
        var noReason = await Problem.ReadAsync(await supervisor.DeleteAsync($"/api/v1/attachments/{id}"), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(noReason));
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/attachments/{id}", new { reason = "Added in error" })).StatusCode);
        Assert.Empty((await JsonAsync(await officer.GetAsync(list))).GetProperty("items").EnumerateArray());
        Assert.Empty((await JsonAsync(await officer.GetAsync($"{list}?includeRemoved=true"))).GetProperty("items").EnumerateArray());
        await Problem.ReadAsync(await officer.GetAsync($"/api/v1/attachments/{id}"), HttpStatusCode.NotFound);
        var removed = Assert.Single((await JsonAsync(await supervisor.GetAsync($"{list}?includeRemoved=true"))).GetProperty("items").EnumerateArray());
        Assert.True(removed.GetProperty("isRemoved").GetBoolean());
        Assert.Equal("Added in error", removed.GetProperty("removedReason").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/attachments/{id}/restore")).StatusCode);
        Assert.Single((await JsonAsync(await officer.GetAsync(list))).GetProperty("items").EnumerateArray());

        // Each request is audited from the API: the reads by name, the changes as the change rows they fold into.
        var rows = await host.AuditRowsForAsync(officerAccount.UserId);
        Assert.All(rows, r => Assert.Equal(AuditSources.Api, r.Source));
        foreach (var request in new[] { "GetAttachmentsByOwnerQuery", "GetAttachmentQuery", "GetAttachmentContentQuery", "DownloadAttachmentCommand" })
            Assert.Contains(rows, r => r.RequestName == request && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Contains(rows, r => r.Category == AuditCategories.Change && r.ActionType == "Added");
        Assert.Contains(rows, r => r.Category == AuditCategories.Change && r.ActionType == "DetailsChanged");
        Assert.Contains(rows, r => r.Category == AuditCategories.Change && r.ActionType == "Exported");
        Assert.Contains(rows, r => r.RequestName == "RemoveAttachmentCommand" && r.Outcome == AuditOutcomes.Denied);
    }

    [Fact]
    public async Task APdf_IsDownloadedAsBytes_AndIsNotShownInline()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var incident = await CreateIncidentAsync(officer);
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/attachments",
            Form(Pdf(), fileName: "statement.pdf", typeCode: "SignedStatement", title: "Statement")), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await officer.GetAsync($"/api/v1/attachments/{id}/content"), HttpStatusCode.NotFound)));

        var download = await officer.PostAsync($"/api/v1/attachments/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith(".pdf", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(Pdf(), await download.Content.ReadAsByteArrayAsync());
        AssertServedSafely(download);
    }

    [Fact]
    public async Task DocumentsTextAndRecordings_AreTakenOnceTheAgencySaysSo_AndOnlyEverDownloaded()
    {
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.AttachmentFileKinds, "Image,Pdf");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";
        (byte[] Bytes, string ContentType, string Extension)[] files =
        [
            (Docx("<w:p><w:r><w:t>Statement</w:t></w:r></w:p>"), "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx"),
            ("Statement of the witness."u8.ToArray(), "text/plain", ".txt"),
            ([.. "RIFF\x24\0\0\0WAVEfmt "u8, .. new byte[64]], "audio/wav", ".wav"),
        ];

        foreach (var file in files)
        {
            var refused = await Problem.ReadAsync(await officer.PostAsync(route, Form(file.Bytes)), HttpStatusCode.UnsupportedMediaType);
            Assert.Equal(ApiProblems.AttachmentKindNotAllowedCode, Problem.Code(refused));
        }

        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.AttachmentFileKinds, "Image,Pdf,OfficeDocument,Text,Audio");
        foreach (var file in files)
        {
            // Sent as a JPEG named photo.jpg: what it is comes from its bytes, and so does the name it is downloaded with.
            var added = await JsonAsync(await officer.PostAsync(route, Form(file.Bytes)), HttpStatusCode.Created);
            Assert.Equal(file.ContentType, added.GetProperty("contentType").GetString());
            var id = added.GetProperty("id").GetGuid();

            Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"/api/v1/attachments/{id}/content")).StatusCode);
            var download = await officer.PostAsync($"/api/v1/attachments/{id}/download");
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
            Assert.EndsWith(file.Extension, download.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.Equal(file.Bytes, await download.Content.ReadAsByteArrayAsync());
            AssertServedSafely(download);
        }

        // A document of a kind the agency takes, refused for what it holds: a validation problem on the file, not a 415.
        var active = Docx("<w:p><w:fldSimple w:instr=\"DDEAUTO c:\\\\windows\\\\system32\\\\cmd.exe\"/></w:p>");
        var problem = await Problem.ReadAsync(await officer.PostAsync(route, Form(active, fileName: "report.docx")), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(problem));
        Assert.True(HasError(problem, "upload"));
        AssertBufferEmpty();
    }

    [Fact]
    public async Task ArrestsCitationsAndCases_TakeFilesAtTheirOwnAddresses()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var arrest = await CreateArrestAsync(officer, await CreatePersonAsync(officer));
        var citation = await CreateCitationAsync(officer);

        foreach (var (route, owner, ownerType) in new[] { ("arrests", arrest, "Arrest"), ("citations", citation, "Citation") })
        {
            var added = await JsonAsync(await officer.PostAsync($"/api/v1/{route}/{owner}/attachments", Form(Jpeg())), HttpStatusCode.Created);
            Assert.Equal(ownerType, added.GetProperty("ownerType").GetString());
            Assert.Single((await JsonAsync(await officer.GetAsync($"/api/v1/{route}/{owner}/attachments"))).GetProperty("items").EnumerateArray());
        }

        // A record that is not there, or of another kind, is not found at another kind's address.
        await Problem.ReadAsync(await officer.GetAsync($"/api/v1/cases/{Guid.NewGuid()}/attachments"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.GetAsync($"/api/v1/incidents/{arrest}/attachments"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.PostAsync($"/api/v1/cases/{Guid.NewGuid()}/attachments", Form(Jpeg())), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task IndexRecords_TakeFilesAtTheirOwnAddresses_AndAnotherUsersLock_IsAConflictNamingTheHolder()
    {
        // PR 4c: a name, location, property item or vehicle takes files without its lock, but not while another user holds it.
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records));
        var holderAccount = await host.CreateUserAsync(RoleNames.Records);
        using var holder = await host.SignedInAsync(holderAccount);
        var owners = new[]
        {
            ("names", await CreatePersonAsync(clerk), AttachmentOwnerTypes.Name),
            ("locations", await CreateLocationAsync(clerk), AttachmentOwnerTypes.Location),
            ("property", await CreatePropertyItemAsync(clerk), AttachmentOwnerTypes.Property),
            ("vehicles", await VehicleApiTests.CreateVehicleAsync(clerk, VehicleApiTests.NewVin()), AttachmentOwnerTypes.Vehicle),
        };

        foreach (var (route, owner, ownerType) in owners)
        {
            var added = await JsonAsync(await clerk.PostAsync($"/api/v1/{route}/{owner}/attachments", Form(Jpeg())), HttpStatusCode.Created);
            Assert.Equal((ownerType, $"{AttachmentOwnerTypes.PrefixOf(ownerType)}-A1"),
                (added.GetProperty("ownerType").GetString(), added.GetProperty("reference").GetString()));
            Assert.Single((await JsonAsync(await clerk.GetAsync($"/api/v1/{route}/{owner}/attachments"))).GetProperty("items").EnumerateArray());

            Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/{route}/{owner}/lock")).StatusCode);
            var problem = await Problem.ReadAsync(await clerk.PostAsync($"/api/v1/{route}/{owner}/attachments", Form(Jpeg())),
                HttpStatusCode.Conflict);
            Assert.Equal("record.locked", Problem.Code(problem));
            Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        }
        AssertBufferEmpty();

        // An index record of another kind is not found at this kind's address.
        await Problem.ReadAsync(await clerk.GetAsync($"/api/v1/vehicles/{owners[0].Item2}/attachments"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AChangeUnderAnotherUsersLock_IsAConflictNamingTheHolder()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var holderAccount = await host.CreateUserAsync(RoleNames.Supervisor);
        using var holder = await host.SignedInAsync(holderAccount);
        var arrest = await CreateArrestAsync(officer, await CreatePersonAsync(officer));
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/arrests/{arrest}/attachments", Form(Jpeg())), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var version = (await JsonAsync(await officer.GetAsync($"/api/v1/attachments/{id}"))).GetProperty("version").GetInt64();

        // Past draft, an arrest's files change under its edit lock (D6), which the supervisor holds.
        await host.SetArrestStatusAsync(arrest, RecordStatus.Open);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"/api/v1/arrests/{arrest}/lock")).StatusCode);

        foreach (var refused in new[]
        {
            await officer.PostAsync($"/api/v1/arrests/{arrest}/attachments", Form(Jpeg())),
            await officer.SendAsync(HttpMethod.Patch, $"/api/v1/attachments/{id}", new { typeCode = Photo, title = "Changed", expectedVersion = version }),
        })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            Assert.Equal("record.lock.ownership", Problem.Code(problem));
            Assert.Equal(holderAccount.UserId, problem.GetProperty("lockedBy").GetProperty("userId").GetGuid());
        }

        // The holder changes them.
        Assert.Equal(HttpStatusCode.Created, (await holder.PostAsync($"/api/v1/arrests/{arrest}/attachments", Form(Jpeg()))).StatusCode);
    }

    // ---- Visibility ----

    [Fact]
    public async Task EveryRoute_NeedsASignedInUser()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var incident = await CreateIncidentAsync(officer);
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg())), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        using var anonymous = host.NewClient();

        foreach (var refused in new[]
        {
            await anonymous.GetAsync($"/api/v1/incidents/{incident}/attachments"),
            await anonymous.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg())),
            await anonymous.GetAsync($"/api/v1/attachments/{id}"),
            await anonymous.GetAsync($"/api/v1/attachments/{id}/content"),
            await anonymous.PostAsync($"/api/v1/attachments/{id}/download"),
            await anonymous.SendAsync(HttpMethod.Patch, $"/api/v1/attachments/{id}", new { typeCode = Photo, title = "Anyone", expectedVersion = 1 }),
            await anonymous.SendAsync(HttpMethod.Delete, $"/api/v1/attachments/{id}", new { reason = "Signed out" }),
            await anonymous.PostAsync($"/api/v1/attachments/{id}/restore"),
            await anonymous.PostAsync($"/api/v1/attachments/{id}/clear-protected-names", new { pseudonymsRecordedUpToUtc = "2026-12-01T00:00:00Z", expectedVersion = 1 }),
            await anonymous.PostAsync($"/api/v1/attachments/{id}/unclear-protected-names", new { reason = "Signed out" }),
            await anonymous.GetAsync($"/api/v1/names/{Guid.NewGuid()}/attachments"),
        })
            Assert.Equal("unauthenticated", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Unauthorized)));
    }

    [Fact]
    public async Task AnotherAgencysFile_IsNotFound_AtEveryRoute()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var incident = await CreateIncidentAsync(officer);
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg())), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        foreach (var refused in new[]
        {
            await other.GetAsync($"/api/v1/incidents/{incident}/attachments"),
            await other.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg())),
            await other.GetAsync($"/api/v1/attachments/{id}"),
            await other.GetAsync($"/api/v1/attachments/{id}/content"),
            await other.PostAsync($"/api/v1/attachments/{id}/download"),
            await other.SendAsync(HttpMethod.Patch, $"/api/v1/attachments/{id}", new { typeCode = Photo, title = "Mine now", expectedVersion = 1 }),
            await other.SendAsync(HttpMethod.Delete, $"/api/v1/attachments/{id}", new { reason = "Not ours to keep" }),
            await other.PostAsync($"/api/v1/attachments/{id}/restore"),
            await other.PostAsync($"/api/v1/attachments/{id}/clear-protected-names", new { pseudonymsRecordedUpToUtc = "2026-12-01T00:00:00Z", expectedVersion = 1 }),
            await other.PostAsync($"/api/v1/attachments/{id}/unclear-protected-names", new { reason = "Not ours to judge" }),
        })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
        }
        AssertBufferEmpty();
    }

    [Fact]
    public async Task AnUploadByARoleThatCannotWrite_IsForbidden_AndLeavesNothingInTheBuffer()
    {
        // The permission is the command's, so the file is read first; refused, it is not kept.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var analyst = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Analyst));
        var incident = await CreateIncidentAsync(officer);

        var refused = await analyst.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg()));

        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(refused, HttpStatusCode.Forbidden)));
        AssertBufferEmpty();
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incident}/attachments"))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task AFileThatMayNameAProtectedVictim_IsWithheld_FromAReaderWithoutPseudonymAccess()
    {
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On);
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        var incident = await CreateCompleteIncidentAsync(clerk);
        var list = $"/api/v1/incidents/{incident}/attachments";
        var id = (await JsonAsync(await clerk.PostAsync(list, Form(Jpeg(), title: "Victim's injuries")), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        Assert.False((await JsonAsync(await officer.GetAsync(list))).GetProperty("newFilesWithheld").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/attachments/{id}/content")).StatusCode);

        var nameId = (await JsonAsync(await clerk.PostAsync("/api/v1/names",
                new { nameType = "Person", lastOrBusinessName = $"Victim{Guid.NewGuid():N}"[..20], firstName = "Alma", dateOfBirth = "1980-06-01" }),
            HttpStatusCode.Created)).GetProperty("name").GetProperty("id").GetGuid();
        var involvement = (await JsonAsync(await clerk.PostAsync($"/api/v1/incidents/{incident}/persons", new { nameId, roleId = victimRole }),
            HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();
        await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "A.B.", basis = "FamilyViolence", formReceivedOn = "2026-11-20" }), HttpStatusCode.Created);

        // Listed as withheld: its sequence, reference and type, nothing typed or stored about it.
        var withheldList = await JsonAsync(await officer.GetAsync(list));
        Assert.True(withheldList.GetProperty("newFilesWithheld").GetBoolean());
        var row = Assert.Single(withheldList.GetProperty("items").EnumerateArray());
        Assert.True(row.GetProperty("withheld").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("title").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("sha256").ValueKind);
        Assert.DoesNotContain("injuries", withheldList.GetRawText());

        // Every other route answers as for a file that does not exist.
        foreach (var refused in new[]
        {
            await officer.GetAsync($"/api/v1/attachments/{id}"),
            await officer.GetAsync($"/api/v1/attachments/{id}/content"),
            await officer.PostAsync($"/api/v1/attachments/{id}/download"),
        })
        {
            var problem = await Problem.ReadAsync(refused, HttpStatusCode.NotFound);
            Assert.Equal("not-found", Problem.Code(problem));
            Assert.DoesNotContain("withheld", problem.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        // Why is kept in the log, not sent.
        Assert.Contains(host.Logs.Lines, line => line.Contains($"answered as not found ({AttachmentWithheldException.Code})"));

        // A holder of records.pseudonym still sees and serves it, and adds files that stay shown to them.
        var shownList = await JsonAsync(await clerk.GetAsync(list));
        Assert.False(shownList.GetProperty("newFilesWithheld").GetBoolean());
        Assert.False(Assert.Single(shownList.GetProperty("items").EnumerateArray()).GetProperty("withheld").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync($"/api/v1/attachments/{id}/content")).StatusCode);
        var marked = await JsonAsync(await clerk.GetAsync($"/api/v1/attachments/{id}"));
        Assert.True(marked.GetProperty("mayNameProtectedVictim").GetBoolean());
        var pseudonymsRecordedUpToUtc = marked.GetProperty("pseudonymsRecordedUpToUtc").GetString();
        var version = marked.GetProperty("version").GetInt64();
        var seen = new { pseudonymsRecordedUpToUtc, expectedVersion = version };

        // D13: only a holder clears it, having weighed the pseudonyms the file showed, and then every reader sees it.
        var clear = $"/api/v1/attachments/{id}/clear-protected-names";
        var unclear = $"/api/v1/attachments/{id}/unclear-protected-names";
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await officer.PostAsync(clear, seen), HttpStatusCode.Forbidden)));
        var nothingSeen = await Problem.ReadAsync(await clerk.PostAsync(clear), HttpStatusCode.BadRequest);
        Assert.True(HasError(nothingSeen, "PseudonymsRecordedUpToUtc"));
        Assert.True(HasError(nothingSeen, "ExpectedVersion"));
        Assert.True(HasError(await Problem.ReadAsync(
            await clerk.PostAsync(clear, new { pseudonymsRecordedUpToUtc }), HttpStatusCode.BadRequest), "ExpectedVersion"));
        Assert.Equal("attachment.clear.changed", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync(clear, new { pseudonymsRecordedUpToUtc = "2026-01-01T00:00:00Z", expectedVersion = version }),
            HttpStatusCode.UnprocessableEntity)));
        // The file is not the one the holder looked at.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await clerk.PostAsync(clear, new { pseudonymsRecordedUpToUtc, expectedVersion = version + 1 }), HttpStatusCode.Conflict)));
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync(clear, seen)).StatusCode);
        var cleared = await JsonAsync(await clerk.GetAsync($"/api/v1/attachments/{id}"));
        Assert.False(cleared.GetProperty("mayNameProtectedVictim").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, cleared.GetProperty("clearedAtUtc").ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/attachments/{id}/content")).StatusCode);
        Assert.Equal("attachment.clear.cleared",
            Problem.Code(await Problem.ReadAsync(await clerk.PostAsync(clear, seen), HttpStatusCode.UnprocessableEntity)));

        // Withdrawing it needs a reason, and withholds it again.
        Assert.True(HasError(await Problem.ReadAsync(await clerk.PostAsync(unclear), HttpStatusCode.BadRequest), "Reason"));
        Assert.Equal(HttpStatusCode.NoContent, (await clerk.PostAsync(unclear, new { reason = "The photo shows the victim's face." })).StatusCode);
        await Problem.ReadAsync(await officer.GetAsync($"/api/v1/attachments/{id}/content"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheReferenceAFileHadBeforeAMerge_IsSentOnlyToAHolderOfPseudonymAccess()
    {
        var agency = Guid.NewGuid();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var last = $"Merge{Guid.NewGuid():N}"[..20];
        var survivor = await CreatePersonAsync(clerk, last);
        var retired = await CreatePersonAsync(clerk, last + "a");
        await JsonAsync(await clerk.PostAsync($"/api/v1/names/{survivor}/attachments", Form(Jpeg())), HttpStatusCode.Created);
        var id = (await JsonAsync(await clerk.PostAsync($"/api/v1/names/{retired}/attachments", Form(Jpeg())), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        var mergeId = (await JsonAsync(await clerk.PostAsync("/api/v1/names/merge",
            new { survivorNameId = survivor, retiredNameId = retired, fieldsFromRetired = Array.Empty<string>(), reason = "Same person" })))
            .GetProperty("mergeId").GetGuid();
        await JsonAsync(await clerk.PostAsync($"/api/v1/name-merges/{mergeId}/unmerge", new { reason = "Two people after all" }));

        // Back on its own name, it was the survivor's second file meanwhile. To an officer it reads as one that never moved.
        foreach (var route in new[] { $"/api/v1/names/{retired}/attachments", $"/api/v1/attachments/{id}" })
        {
            Assert.Contains("\"previousReference\":\"NAME-A2\"", (await JsonAsync(await clerk.GetAsync(route))).GetRawText());
            var told = (await JsonAsync(await officer.GetAsync(route))).GetRawText();
            Assert.Contains("\"reference\":\"NAME-A1\"", told);
            Assert.Contains("\"previousReference\":null", told);
            Assert.DoesNotContain("NAME-A2", told);
        }
    }

    // ---- The form ----

    [Fact]
    public async Task TheForm_IsReadInAnyOrder_AndWhatIsNotTheForm_IsRefusedBeforeAnyRequestRuns()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";

        // The file last, a part name in another case.
        var reordered = new MultipartFormDataContent
        {
            { new StringContent("Back door"), "Title" },
            { new StringContent(Photo), "typeCode" },
            { File(Jpeg(), "back.jpg"), "file", "back.jpg" },
        };
        Assert.Equal("Back door", (await JsonAsync(await officer.PostAsync(route, reordered), HttpStatusCode.Created)).GetProperty("title").GetString());

        var refusals = new (string Why, HttpContent Body)[]
        {
            ("no file", new MultipartFormDataContent { { new StringContent("Only a title"), "title" } }),
            ("two files", new MultipartFormDataContent
            {
                { File(Jpeg(), "a.jpg"), "file", "a.jpg" }, { File(Jpeg(), "b.jpg"), "file", "b.jpg" }, { new StringContent("Two"), "title" },
            }),
            ("an unknown part", new MultipartFormDataContent
            {
                { File(Jpeg(), "a.jpg"), "file", "a.jpg" }, { new StringContent("Two"), "title" }, { new StringContent("x"), "secretField" },
            }),
            ("a part twice", new MultipartFormDataContent
            {
                { File(Jpeg(), "a.jpg"), "file", "a.jpg" }, { new StringContent("One"), "title" }, { new StringContent("Two"), "title" },
            }),
            ("a text part over its limit", new MultipartFormDataContent
            {
                { File(Jpeg(), "a.jpg"), "file", "a.jpg" }, { new StringContent(new string('d', 8 * 1024 + 1)), "description" },
            }),
            ("text that is not UTF-8", new MultipartFormDataContent
            {
                { File(Jpeg(), "a.jpg"), "file", "a.jpg" }, { new ByteArrayContent([0x54, 0xC3, 0x28]), "title" },
            }),
            ("no boundary", Raw("multipart/form-data", "--x\r\n\r\n--x--\r\n")),
            ("a body that ends early", Raw("multipart/form-data; boundary=cut",
                "--cut\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.jpg\"\r\n\r\n\u00ff\u00d8\u00ff\u00e0")),
            ("a part with no disposition", Raw("multipart/form-data; boundary=b", "--b\r\nContent-Type: text/plain\r\n\r\nhello\r\n--b--\r\n")),
        };
        foreach (var (why, body) in refusals)
        {
            var problem = await Problem.ReadAsync(await officer.PostAsync(route, body), HttpStatusCode.BadRequest);
            Assert.True(Problem.Code(problem) == "invalid-upload", $"{why}: {problem.GetRawText()}");
            Assert.DoesNotContain("secretField", problem.GetRawText());
        }

        // A takenAt with no offset is the validation error for its field, from the reader: the server would read it in its own zone.
        var noOffset = await Problem.ReadAsync(await officer.PostAsync(route, Form(Jpeg(), takenAt: "2026-12-01T14:30:00")), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(noOffset));
        Assert.True(HasError(noOffset, "TakenAtUtc"));

        // Another content type never reaches the route.
        Assert.Equal("unsupported-media-type", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync(route, new { title = "JSON" }), HttpStatusCode.UnsupportedMediaType)));

        // Only the upload that was the form ran its request, and nothing was left in the buffer.
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Single(rows, r => r.Category == AuditCategories.Change && r.ActionType == "Added");
        Assert.DoesNotContain(rows, r => r.RequestName == "AddAttachmentCommand");
        AssertBufferEmpty();
    }

    [Fact]
    public async Task AFileWhoseBytesAreNotAKindTheAgencyTakes_IsUnsupported_WhateverItsNameOrType()
    {
        await NarrowAgencyBAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB);
        using var officer = await host.SignedInAsync(account);
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";

        // Text named and typed as a JPEG; a PDF where the agency takes images only.
        foreach (var form in new[] { Form("Not a photo at all"u8.ToArray(), fileName: "photo.jpg"), Form(Pdf(), fileName: "statement.pdf") })
        {
            var problem = await Problem.ReadAsync(await officer.PostAsync(route, form), HttpStatusCode.UnsupportedMediaType);
            Assert.Equal(ApiProblems.AttachmentKindNotAllowedCode, Problem.Code(problem));
            Assert.True(problem.GetProperty("errors").EnumerateObject().Any());
        }

        // The request's refusals, so each is audited.
        Assert.Equal(2, (await host.AuditRowsForAsync(account.UserId))
            .Count(r => r.RequestName == "AddAttachmentCommand" && r.Outcome == AuditOutcomes.Rejected));
    }

    // ---- Limits ----

    [Fact]
    public async Task AFilePastTheAgencysLimit_IsRefusedByTheRequest_AndOnePastTheHosts_AtTheTransport()
    {
        await NarrowAgencyBAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB);
        using var officer = await host.SignedInAsync(account);
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";

        // The agency's 1 MB: exactly that is taken, a byte more is the validator's 413, audited.
        Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync(route, Form(Jpeg(Megabyte)))).StatusCode);
        var agencyLimit = await Problem.ReadAsync(await officer.PostAsync(route, Form(Jpeg(Megabyte + 1))), HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal("too-large", Problem.Code(agencyLimit));
        Assert.True(agencyLimit.GetProperty("errors").EnumerateObject().Any());
        Assert.Contains(await host.AuditRowsForAsync(account.UserId),
            r => r.RequestName == "AddAttachmentCommand" && r.Outcome == AuditOutcomes.Rejected);

        // The host's: refused before any request, in the same shape, with no audit row.
        var before = (await host.AuditRowsForAsync(account.UserId)).Count(r => r.RequestName == "AddAttachmentCommand");
        var hostLimit = await Problem.ReadAsync(await officer.PostAsync(route, Form(Jpeg(Host.HostMegabytes * Megabyte + 1))),
            HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal("too-large", Problem.Code(hostLimit));
        Assert.Contains($"{Host.HostMegabytes} MB", hostLimit.GetProperty("errors").GetRawText());
        Assert.Equal(before, (await host.AuditRowsForAsync(account.UserId)).Count(r => r.RequestName == "AddAttachmentCommand"));
        AssertBufferEmpty();

        // The client settings give the smaller of the two, and the kinds.
        var narrow = await JsonAsync(await officer.GetAsync("/api/v1/agency/settings"));
        Assert.Equal(1, narrow.GetProperty("attachmentMaxFileMegabytes").GetInt32());
        Assert.Equal(["Image"], narrow.GetProperty("attachmentFileKinds").EnumerateArray().Select(k => k.GetString()));
        Assert.False(narrow.GetProperty("attachmentTypeRequired").GetBoolean());
        using var wide = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var widest = await JsonAsync(await wide.GetAsync("/api/v1/agency/settings"));
        Assert.Equal(Host.HostMegabytes, widest.GetProperty("attachmentMaxFileMegabytes").GetInt32());
        Assert.Equal(["Image", "Pdf"], widest.GetProperty("attachmentFileKinds").EnumerateArray().Select(k => k.GetString()));
        Assert.True(widest.GetProperty("attachmentTypeRequired").GetBoolean());
    }

    [Fact]
    public void TheUploadRoutes_AskTheServerForTheHostsLimitAndTheFormsOverhead()
    {
        var limits = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.EndsWith("/attachments", StringComparison.Ordinal) == true
                        && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true)
            .ToList();
        Assert.Equal(AttachmentOwnerTypes.All.Count, limits.Count);
        Assert.All(limits, e =>
        {
            Assert.Equal(Host.HostMegabytes * (long)Megabyte + AttachmentUploadReader.FormOverheadBytes,
                e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
            Assert.Contains(e.Metadata.OfType<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>(),
                a => a.PolicyName == AttachmentApiEndpoints.UploadConcurrencyPolicy);
        });
    }

    [Fact]
    public async Task ARecordHoldingTheAgencysCount_TakesNoMore_AndRestoresNone()
    {
        await NarrowAgencyBAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, ApiTestHost.AgencyB));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";
        var ids = new List<Guid>();
        for (var i = 0; i < 10; i++)
            ids.Add((await JsonAsync(await officer.PostAsync(route, Form(Jpeg())), HttpStatusCode.Created)).GetProperty("id").GetGuid());

        var full = await Problem.ReadAsync(await officer.PostAsync(route, Form(Jpeg())), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(ApiProblems.AttachmentLimitReachedCode, Problem.Code(full));

        // A removed file frees its place; restoring it once the place is taken again is refused.
        Assert.Equal(HttpStatusCode.NoContent,
            (await supervisor.SendAsync(HttpMethod.Delete, $"/api/v1/attachments/{ids[0]}", new { reason = "Added in error" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync(route, Form(Jpeg()))).StatusCode);
        Assert.Equal(ApiProblems.AttachmentLimitReachedCode, Problem.Code(await Problem.ReadAsync(
            await supervisor.PostAsync($"/api/v1/attachments/{ids[0]}/restore"), HttpStatusCode.UnprocessableEntity)));
    }

    [Fact]
    public async Task AThirdUploadOfOneUser_OrOnePastTheHosts_IsBusy_WhileTheOthersAreRead()
    {
        var firstAccount = await host.CreateUserAsync(RoleNames.Officer);
        var secondAccount = await host.CreateUserAsync(RoleNames.Officer);
        using var first = await host.SignedInAsync(firstAccount);
        using var second = await host.SignedInAsync(secondAccount);
        var firstRoute = $"/api/v1/incidents/{await CreateIncidentAsync(first)}/attachments";
        var secondRoute = $"/api/v1/incidents/{await CreateIncidentAsync(second)}/attachments";
        var release = new TaskCompletionSource();
        var entered = host.Buffer.Watch();
        var held = new List<Task<HttpResponseMessage>>();
        try
        {
            for (var i = 0; i < AttachmentApiEndpoints.UploadsAtOncePerUser; i++)
            {
                held.Add(first.PostAsync(firstRoute, await HeldAsync(release.Task)));
                Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(30)), "The held upload never reached the buffer.");
            }

            var busy = await Problem.ReadAsync(await first.PostAsync(firstRoute, Form(Jpeg())), HttpStatusCode.TooManyRequests);
            Assert.Equal("upload-busy", Problem.Code(busy));

            // Another user has their own two, within the host's three.
            held.Add(second.PostAsync(secondRoute, await HeldAsync(release.Task)));
            Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(30)), "The held upload never reached the buffer.");
            Assert.Equal("upload-busy", Problem.Code(await Problem.ReadAsync(
                await second.PostAsync(secondRoute, Form(Jpeg())), HttpStatusCode.TooManyRequests)));
        }
        finally
        {
            release.TrySetResult();
        }

        foreach (var upload in held)
            Assert.Equal(HttpStatusCode.Created, (await upload).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await first.PostAsync(firstRoute, Form(Jpeg()))).StatusCode);

        // A busy upload never reached its request: the files added are the only rows of it.
        foreach (var (account, added) in new[] { (firstAccount, 3), (secondAccount, 1) })
        {
            var rows = await host.AuditRowsForAsync(account.UserId);
            Assert.Equal(added, rows.Count(r => r.Category == AuditCategories.Change && r.ActionType == "Added"));
            Assert.DoesNotContain(rows, r => r.RequestName == "AddAttachmentCommand");
        }
    }

    // ---- Antiforgery ----

    [Fact]
    public async Task EveryUnsafeRoute_NeedsTheAntiforgeryHeader()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var incident = await CreateIncidentAsync(officer);
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg())), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, $"/api/v1/incidents/{incident}/attachments", Form(Jpeg())),
            (HttpMethod.Patch, $"/api/v1/attachments/{id}", new { typeCode = Photo, title = "No token", expectedVersion = 1 }),
            (HttpMethod.Post, $"/api/v1/attachments/{id}/download", null),
            (HttpMethod.Delete, $"/api/v1/attachments/{id}", new { reason = "No token here" }),
            (HttpMethod.Post, $"/api/v1/attachments/{id}/restore", null),
            (HttpMethod.Post, $"/api/v1/attachments/{id}/clear-protected-names", new { pseudonymsRecordedUpToUtc = "2026-12-01T00:00:00Z", expectedVersion = 1 }),
            (HttpMethod.Post, $"/api/v1/attachments/{id}/unclear-protected-names", new { reason = "No token here" }),
            (HttpMethod.Post, $"/api/v1/names/{Guid.NewGuid()}/attachments", Form(Jpeg())),
        })
        {
            var problem = await Problem.ReadAsync(await officer.SendAsync(method, url, body, withToken: false), HttpStatusCode.BadRequest);
            Assert.True(Problem.Code(problem) == "antiforgery", $"{method} {url}: {problem.GetRawText()}");
        }
    }

    [Fact]
    public async Task AnUploadWithNoAntiforgeryHeader_IsRefused_BeforeItsBodyIsRead()
    {
        // A5: the framework's check would read the whole form looking for a token. The body here never ends, so an answer at
        // all shows it was not read; nor did the buffer see it.
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";
        var never = new TaskCompletionSource();
        var entered = host.Buffer.Watch();
        try
        {
            var send = officer.SendAsync(HttpMethod.Post, route, await HeldAsync(never.Task), withToken: false);
            Assert.Same(send, await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(30))));
            Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(await send, HttpStatusCode.BadRequest)));
            Assert.Equal(0, entered.CurrentCount);
        }
        finally
        {
            never.TrySetResult();
        }
    }

    // ---- Integrity ----

    [Fact]
    public async Task AFileThatFailsItsHash_BeforeItIsSent_IsAnIntegrityProblem_WithNoByteOfIt()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var incident = await CreateIncidentAsync(officer);
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(Jpeg())), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        // Changed on disk before the request reads it, and (a small file, sent in one write) between the request's check and
        // the send: either way nothing of it goes out.
        foreach (var change in new[] { ChangingStore.Change.BeforeTheCheck, ChangingStore.Change.AfterTheCheck })
        foreach (var serve in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => officer.GetAsync($"/api/v1/attachments/{id}/content"),
                     () => officer.PostAsync($"/api/v1/attachments/{id}/download"),
                 })
        {
            host.Store.ChangeTheNextFileOpened(change);
            var response = await serve();
            var problem = await Problem.ReadAsync(response, HttpStatusCode.InternalServerError);
            Assert.Equal(ApiProblems.AttachmentIntegrityCode, Problem.Code(problem));
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.False(response.Headers.Contains("Cross-Origin-Resource-Policy"));
        }

        var alarms = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.ActionType == IntegrityActions.RecordFileMismatch).ToList();
        Assert.Equal(4, alarms.Count);
        Assert.Contains(alarms, r => r.RequestName == "GetAttachmentContentQuery");
        Assert.Contains(alarms, r => r.RequestName == "DownloadAttachmentCommand");

        // The file itself is untouched: served again once the store is.
        Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync($"/api/v1/attachments/{id}/content")).StatusCode);
    }

    [Fact]
    public async Task AFileThatFailsItsHash_WhileItIsSent_IsCutOff_NeverCompleted()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var incident = await CreateIncidentAsync(officer);
        var jpeg = Jpeg(300_000);
        var id = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incident}/attachments", Form(jpeg)), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        host.Store.ChangeTheNextFileOpened(ChangingStore.Change.AfterTheCheck);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/attachments/{id}/download");
        request.Headers.Add("RequestVerificationToken", officer.AntiforgeryToken);
        using var response = await officer.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(jpeg.Length, response.Content.Headers.ContentLength);

        // The bytes before the last chunk arrive, then the response fails: the client never holds the whole (wrong) file.
        var received = new MemoryStream();
        await Assert.ThrowsAnyAsync<IOException>(async () => await (await response.Content.ReadAsStreamAsync()).CopyToAsync(received));
        Assert.True(received.Length < jpeg.Length);

        // The alarm is raised after the request's own row, which says the download was made: the integrity row beside it
        // names the same session and source, so the two are read together.
        var rows = await host.AuditRowsForAsync(account.UserId);
        var alarm = Assert.Single(rows, r => r.ActionType == IntegrityActions.RecordFileMismatch && r.RequestName == "DownloadAttachmentCommand");
        var download = rows.Last(r => r.RequestName == "DownloadAttachmentCommand");
        Assert.Equal(AuditSources.Api, alarm.Source);
        Assert.NotNull(alarm.SessionId);
        Assert.Equal(download.SessionId, alarm.SessionId);
    }

    // ---- The document ----

    [Fact]
    public async Task TheDocument_DescribesTheRoutes_AndTheUploadsForm()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        foreach (var owner in new[] { "incidents", "arrests", "citations", "cases", "names", "locations", "property", "vehicles" })
        {
            var route = paths.GetProperty($"/api/v1/{owner}/{{id}}/attachments");
            Assert.Contains("#/components/schemas/AttachmentListDto", route.GetProperty("get").GetRawText());
            var upload = route.GetProperty("post");
            var form = upload.GetProperty("requestBody").GetProperty("content").GetProperty("multipart/form-data");
            Assert.Contains("AttachmentUploadForm", form.GetRawText());
            foreach (var status in new[] { "201", "400", "413", "415", "422", "429" })
                Assert.True(upload.GetProperty("responses").TryGetProperty(status, out _), $"{owner} upload lacks {status}");
        }

        foreach (var route in new[] { "/api/v1/attachments/{id}", "/api/v1/attachments/{id}/content", "/api/v1/attachments/{id}/download",
                     "/api/v1/attachments/{id}/restore", "/api/v1/attachments/{id}/clear-protected-names",
                     "/api/v1/attachments/{id}/unclear-protected-names" })
            Assert.True(paths.TryGetProperty(route, out _), route);
    }

    // ---- Helpers ----

    /// <summary>Agency B as an agency that narrowed the defaults: 1 MB a file, 10 files a record, images only.</summary>
    private async Task NarrowAgencyBAsync()
    {
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.AttachmentMaxFileMegabytes, "1");
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.AttachmentMaxPerRecord, "10");
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.AttachmentFileKinds, "Image");
        await host.SetAgencySettingAsync(ApiTestHost.AgencyB, ConfigurationKeys.AttachmentTypeRequired, "Off");
    }

    private void AssertBufferEmpty()
    {
        var incoming = Path.Combine(Path.GetDirectoryName(host.AttachmentStoreRoot)!, "incoming");
        Assert.True(!Directory.Exists(incoming) || Directory.GetFiles(incoming, "*", SearchOption.AllDirectories).Length == 0,
            "A refused upload left its file in the buffer.");
    }

    private static void AssertServedSafely(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(AttachmentApiEndpoints.FileContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Resource-Policy")));
    }

    private static bool HasError(JsonElement problem, string field) =>
        problem.GetProperty("errors").EnumerateObject().Any(e => e.Name.Equals(field, StringComparison.OrdinalIgnoreCase));

    /// <summary>A JPEG's signature and enough bytes after it: what the type check takes for an image.</summary>
    internal static byte[] Jpeg(int length = 4_096)
    {
        var bytes = new byte[length];
        byte[] head = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00];
        head.CopyTo(bytes, 0);
        for (var i = head.Length; i < length; i++)
            bytes[i] = (byte)(i * 7 % 251);
        return bytes;
    }

    /// <summary>The smallest PDF the type check takes.</summary>
    private static byte[] Pdf() => "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n"u8.ToArray();

    /// <summary>The smallest Word document the type check takes, with <paramref name="body"/> in it.</summary>
    private static byte[] Docx(string body)
    {
        using var bytes = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(bytes, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            Write("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\""
                + " Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Write("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" + body + "</w:body></w:document>");

            void Write(string name, string xml)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(xml));
            }
        }

        return bytes.ToArray();
    }

    private static ByteArrayContent File(byte[] bytes, string fileName)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(fileName.EndsWith(".pdf", StringComparison.Ordinal) ? "application/pdf" : "image/jpeg");
        return content;
    }

    internal static MultipartFormDataContent Form(byte[] file, string fileName = "photo.jpg", string? typeCode = Photo,
        string title = "Scene photograph", string? description = null, string? takenAt = null)
    {
        var form = new MultipartFormDataContent { { File(file, fileName), "file", fileName } };
        if (typeCode is not null)
            form.Add(new StringContent(typeCode), "typeCode");
        form.Add(new StringContent(title), "title");
        if (description is not null)
            form.Add(new StringContent(description), "description");
        if (takenAt is not null)
            form.Add(new StringContent(takenAt), "takenAt");
        return form;
    }

    private static ByteArrayContent Raw(string contentType, string body)
    {
        var content = new ByteArrayContent(Encoding.Latin1.GetBytes(body));
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        return content;
    }

    /// <summary>An upload whose body stops short of its end until <paramref name="release"/> completes.</summary>
    internal static async Task<HttpContent> HeldAsync(Task release)
    {
        var form = new MultipartFormDataContent { { new StringContent("Held"), "title" }, { new StringContent(Photo), "typeCode" } };
        form.Add(File(Jpeg(), "held.jpg"), "file", "held.jpg");
        var bytes = await form.ReadAsByteArrayAsync();
        return new HeldContent(bytes, bytes.Length - 200, form.Headers.ContentType!, release);
    }

    /// <summary>A text body that stops halfway until <paramref name="release"/> completes.</summary>
    internal static HttpContent Held(string body, string contentType, Task release) =>
        new HeldContent(Encoding.UTF8.GetBytes(body), body.Length / 2, new MediaTypeHeaderValue(contentType), release);

    private sealed class HeldContent : HttpContent
    {
        private readonly byte[] _body;
        private readonly int _heldFrom;
        private readonly Task _release;

        public HeldContent(byte[] body, int heldFrom, MediaTypeHeaderValue contentType, Task release)
        {
            (_body, _heldFrom, _release) = (body, heldFrom, release);
            Headers.ContentType = contentType;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(_body.AsMemory(0, _heldFrom));
            await stream.FlushAsync();
            await _release;
            await stream.WriteAsync(_body.AsMemory(_heldFrom));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>
    /// The API host with a smaller file limit and fewer uploads at once, a store that can change a file the next time it
    /// is opened, and a buffer that says when an upload reaches it.
    /// </summary>
    public sealed class Host : ApiTestHost
    {
        public const int HostMegabytes = 2;
        public const int HostUploadsAtOnce = 3;

        public ChangingStore Store => Services.GetRequiredService<ChangingStore>();

        /// <summary>The host's log, where the code of a refusal answered as not found is kept.</summary>
        public SearchApiLimitsTests.LineCapture Logs { get; } = new();

        public WatchedBuffer Buffer => Services.GetRequiredService<WatchedBuffer>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Attachments:MaxUploadMegabytes", HostMegabytes.ToString());
            builder.UseSetting("Attachments:MaxConcurrentUploads", HostUploadsAtOnce.ToString());
            // Production logs from Warning up; the line kept for a refusal answered as not found is Information.
            builder.UseSetting("Logging:LogLevel:Modules.Records.UI.Api", "Information");
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRecordFileStore>();
                services.AddSingleton(sp => new ChangingStore(new LocalRecordFileStore(sp.GetRequiredService<RecordFileStorePaths>())));
                services.AddSingleton<IRecordFileStore>(sp => sp.GetRequiredService<ChangingStore>());
                services.RemoveAll<IAttachmentUploadBuffer>();
                services.AddSingleton(sp => new WatchedBuffer(new LocalAttachmentUploadBuffer(sp.GetRequiredService<RecordFileStorePaths>())));
                services.AddSingleton<IAttachmentUploadBuffer>(sp => sp.GetRequiredService<WatchedBuffer>());
            });
        }
    }

    /// <summary>The disk store, with the next file opened changed before or after the request checks its hash.</summary>
    public sealed class ChangingStore(IRecordFileStore inner) : IRecordFileStore
    {
        public enum Change { BeforeTheCheck, AfterTheCheck }

        /// <summary>The change for the next file opened, or -1 for none.</summary>
        private int _next = -1;

        public void ChangeTheNextFileOpened(Change change) => Volatile.Write(ref _next, (int)change);

        public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
        {
            var stream = await inner.OpenReadAsync(key, cancellationToken);
            if (stream is null || Interlocked.Exchange(ref _next, -1) is var next && next < 0)
                return stream;
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            await stream.DisposeAsync();
            if ((Change)next == Change.BeforeTheCheck)
                bytes[^1] ^= 0xFF;
            return new ChangedOnRewind(bytes, (Change)next == Change.AfterTheCheck);
        }

        public Task PutAsync(string key, Stream content, CancellationToken cancellationToken) => inner.PutAsync(key, content, cancellationToken);
        public Task DeleteAsync(string key, CancellationToken cancellationToken) => inner.DeleteAsync(key, cancellationToken);
        public Task<bool> MoveAsync(string key, string toKey, CancellationToken cancellationToken) => inner.MoveAsync(key, toKey, cancellationToken);
        public IAsyncEnumerable<string> ListOlderThanAsync(string prefix, TimeSpan age, CancellationToken cancellationToken) =>
            inner.ListOlderThanAsync(prefix, age, cancellationToken);

        /// <summary>A file whose last byte changes when it is read again from the start, as the request does after its check.</summary>
        private sealed class ChangedOnRewind(byte[] bytes, bool changeOnRewind) : MemoryStream(bytes)
        {
            public override long Position
            {
                get => base.Position;
                set
                {
                    if (changeOnRewind && value == 0 && base.Position > 0)
                        bytes[^1] ^= 0xFF;
                    base.Position = value;
                }
            }
        }
    }

    /// <summary>The upload buffer, which releases the watcher's semaphore each time an upload reaches it.</summary>
    public sealed class WatchedBuffer(IAttachmentUploadBuffer inner) : IAttachmentUploadBuffer
    {
        private SemaphoreSlim? _watcher;

        public SemaphoreSlim Watch() => _watcher = new SemaphoreSlim(0);

        public Task<AttachmentUpload?> TryBufferAsync(Stream source, string declaredFileName, long maxBytes, CancellationToken cancellationToken)
        {
            _watcher?.Release();
            return inner.TryBufferAsync(source, declaredFileName, maxBytes, cancellationToken);
        }
    }
}

/// <summary>
/// Roadmap 1.8 PR 5, A6: an upload's body has <c>Attachments:UploadTimeoutSeconds</c> to arrive, so clients sending slowly
/// cannot hold the host's places. A host of its own, whose uploads have two seconds.
/// </summary>
public sealed class AttachmentUploadTimeoutTests(AttachmentUploadTimeoutTests.Host host) : IClassFixture<AttachmentUploadTimeoutTests.Host>
{
    [Fact]
    public async Task ABodyStillArriving_WhenItsTimeRunsOut_IsRefused_AndFreesItsPlace()
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        using var officer = await host.SignedInAsync(account);
        var route = $"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments";
        var never = new TaskCompletionSource();
        try
        {
            // Both of the user's places, each held by a body that never ends.
            var held = new[]
            {
                officer.PostAsync(route, await AttachmentApiTests.HeldAsync(never.Task)),
                officer.PostAsync(route, await AttachmentApiTests.HeldAsync(never.Task)),
            };
            var both = Task.WhenAll(held);
            Assert.Same(both, await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(60))));
            foreach (var response in await both)
            {
                var problem = await Problem.ReadAsync(response, HttpStatusCode.RequestTimeout);
                Assert.Equal(ApiProblems.UploadTimeoutCode, Problem.Code(problem));
            }
        }
        finally
        {
            never.TrySetResult();
        }

        // The places were given back, and nothing was left in the buffer or the trail.
        Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync(route, AttachmentApiTests.Form(AttachmentApiTests.Jpeg()))).StatusCode);
        var incoming = Path.Combine(Path.GetDirectoryName(host.AttachmentStoreRoot)!, "incoming");
        Assert.True(!Directory.Exists(incoming) || Directory.GetFiles(incoming, "*", SearchOption.AllDirectories).Length == 0);
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Single(rows, r => r.Category == AuditCategories.Change && r.ActionType == "Added");
        Assert.DoesNotContain(rows, r => r.RequestName == "AddAttachmentCommand");
    }

    /// <summary>1G.0 PR 5a: a file or a sample for an interface connection has the same time to arrive.</summary>
    [Theory]
    [InlineData("POST", "files")]
    [InlineData("POST", "test-files")]
    [InlineData("PUT", "samples/call-for-service/1")]
    public async Task An_interface_file_still_arriving_when_its_time_runs_out_is_refused(string method, string route)
    {
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin));
        var never = new TaskCompletionSource();
        try
        {
            var sending = admin.SendAsync(new HttpMethod(method), $"/api/v1/interfaces/connections/{Guid.NewGuid()}/{route}",
                AttachmentApiTests.Held("no,received\n26-0001,2026-01-05T14:05\n", "text/csv", never.Task));
            Assert.Same(sending, await Task.WhenAny(sending, Task.Delay(TimeSpan.FromSeconds(60))));
            var problem = await Problem.ReadAsync(await sending, HttpStatusCode.RequestTimeout);
            Assert.Equal(ApiProblems.UploadTimeoutCode, Problem.Code(problem));
        }
        finally
        {
            never.TrySetResult();
        }
    }

    public sealed class Host : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Attachments:UploadTimeoutSeconds", "2");
        }
    }
}

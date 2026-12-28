using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Api;
using Shared.Infrastructure.Attachments;
using UglyToad.PdfPig;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// A filing packet with its files over HTTP (roadmap 1.8, D26), against the real host with its real PDF and its real temporary files: the
/// ZIP, a served file's headers, the transport's refusals, and how many are put together at once.
/// </summary>
public sealed class FilingPacketBundleApiTests(FilingPacketBundleApiTests.Host host) : IClassFixture<FilingPacketBundleApiTests.Host>
{
    private sealed record Filed(Guid IncidentId, string Url, Guid Id);

    /// <summary>A case of the investigator's with a file on the report and one on the case, filed on one defendant: disclosure 1.</summary>
    private async Task<Filed> FileAsync(ApiClient supervisor, ApiClient investigator, Guid investigatorId, byte[] onReport, byte[] onCase)
    {
        var incidentId = await CreateCompleteIncidentAsync(supervisor, "Burglary of a building");
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        var caseId = (await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incidentId}/case"), HttpStatusCode.Created))
            .GetProperty("summary").GetProperty("id").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{caseId}/assign", new { investigatorUserId = investigatorId }));
        await JsonAsync(await investigator.PostAsync($"/api/v1/incidents/{incidentId}/attachments",
            AttachmentApiTests.Form(onReport, fileName: "IMG_0001 Alma Smith.jpg", title: "Front door")), HttpStatusCode.Created);
        await JsonAsync(await investigator.PostAsync($"/api/v1/cases/{caseId}/attachments",
            AttachmentApiTests.Form(onCase, title: "Canvass notes")), HttpStatusCode.Created);

        var office = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.ProsecutorOffice, $"DA{Guid.NewGuid():N}"[..10], "District Attorney");
        var defendant = await CreatePersonAsync(investigator, $"Doyle{Guid.NewGuid():N}"[..14]);
        var filing = (await JsonAsync(await investigator.PostAsync($"/api/v1/cases/{caseId}/filings", new
        {
            defendantNameId = defendant, arrestId = await CreateArrestAsync(investigator, defendant, incidentId),
            prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond,
            charges = new[] { new { chargeId = await host.AddChargeAsync(ApiTestHost.AgencyA, "Burglary of a building"), counts = 1 } },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await JsonAsync(await investigator.PostAsync($"/api/v1/filings/{filing}/file", new { method = CaseFilings.Email, certified = true }));
        return new Filed(incidentId, $"/api/v1/filings/{filing}/packet/bundle", filing);
    }

    private int FilesWaiting()
    {
        var incoming = Path.Combine(Path.GetDirectoryName(host.AttachmentStoreRoot)!, "incoming");
        return Directory.Exists(incoming) ? Directory.GetFiles(incoming, "output-*").Length : 0;
    }

    [Fact]
    public async Task ADisclosure_IsDownloadedAsAZipOfItsPacketAndItsFiles()
    {
        var account = await host.CreateUserAsync(RoleNames.Investigator);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var investigator = await host.SignedInAsync(account);
        var (onReport, onCase) = (AttachmentApiTests.Jpeg(), AttachmentApiTests.Jpeg(300_000));
        var filed = await FileAsync(supervisor, investigator, account.UserId, onReport, onCase);

        var response = await investigator.PostAsync(filed.Url, new { disclosureNumber = 1 });

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        var name = (response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName)!.Trim('"');
        Assert.EndsWith("-filing-1-disclosure-1.zip", name);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(AttachmentApiEndpoints.FileContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(bytes.Length, response.Content.Headers.ContentLength);

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal([Path.ChangeExtension(name, ".pdf"), "manifest.csv", "INC-A1.jpg", "CASE-A1.jpg"], zip.Entries.Select(e => e.FullName));
        byte[] Read(string entry)
        {
            using var from = zip.GetEntry(entry)!.Open();
            using var to = new MemoryStream();
            from.CopyTo(to);
            return to.ToArray();
        }
        Assert.Equal(onReport, Read("INC-A1.jpg"));
        Assert.Equal(onCase, Read("CASE-A1.jpg"));
        Assert.DoesNotContain("Alma", Encoding.UTF8.GetString(Read("manifest.csv")));
        using (var pdf = PdfDocument.Open(Read(Path.ChangeExtension(name, ".pdf"))))
        {
            var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
            Assert.Contains("INC-A1", text);
            Assert.Contains("Canvass notes", text);
            Assert.DoesNotContain("Alma", text); // what the file was called on the device is not sent
        }

        // Logged on the filing, and in the audit log with the files that left; the temporary file is gone.
        Assert.Equal(1, await host.FilingExportCountAsync(filed.Id));
        Assert.Contains(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "ExportFilingPacketBundleCommand" && r.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal(0, FilesWaiting());

        // The screen says how many files the disclosure sent, and the JSON packet lists them.
        var packet = await JsonAsync(await investigator.PostAsync($"/api/v1/filings/{filed.Id}/packet", new { disclosureNumber = 1 }));
        Assert.Equal(["INC-A1", "CASE-A1"], packet.GetProperty("attachments").EnumerateArray().Select(a => a.GetProperty("reference").GetString()));

        // Refused before anything is put together: no token, no disclosure, one never sent, and somebody else's case.
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await investigator.SendAsync(HttpMethod.Post, filed.Url, new { disclosureNumber = 1 }, withToken: false), HttpStatusCode.BadRequest)));
        await Problem.ReadAsync(await investigator.PostAsync(filed.Url, new { }), HttpStatusCode.BadRequest);
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await investigator.PostAsync(filed.Url, new { disclosureNumber = 0 }), HttpStatusCode.BadRequest)));
        await Problem.ReadAsync(await investigator.PostAsync(filed.Url, new { disclosureNumber = 99 }), HttpStatusCode.UnprocessableEntity);
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator));
        await Problem.ReadAsync(await other.PostAsync(filed.Url, new { disclosureNumber = 1 }), HttpStatusCode.Forbidden);
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        await Problem.ReadAsync(await otherAgency.PostAsync(filed.Url, new { disclosureNumber = 1 }), HttpStatusCode.NotFound);
        Assert.Equal(2, await host.FilingExportCountAsync(filed.Id)); // the ZIP and the JSON packet
    }

    [Fact]
    public async Task ASecondDownloadOfOneUser_OrOnePastTheHosts_IsBusy_WhileTheOthersArePutTogether()
    {
        var account = await host.CreateUserAsync(RoleNames.Investigator);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var investigator = await host.SignedInAsync(account);
        var filed = await FileAsync(supervisor, investigator, account.UserId, AttachmentApiTests.Jpeg(), AttachmentApiTests.Jpeg(5_000));
        var body = new { disclosureNumber = 1 };
        var supervisors = new List<ApiClient>();
        var held = new List<Task<HttpResponseMessage>>();
        var release = new TaskCompletionSource();
        var reached = host.Store.HoldReads(release.Task);
        try
        {
            async Task HoldOneAsync(ApiClient client)
            {
                held.Add(client.PostAsync(filed.Url, body));
                Assert.True(await reached.WaitAsync(TimeSpan.FromSeconds(60)), "The download never reached the store.");
            }

            await HoldOneAsync(investigator);
            Assert.Equal(ApiProblems.DownloadBusyCode, Problem.Code(await Problem.ReadAsync(
                await investigator.PostAsync(filed.Url, body), HttpStatusCode.TooManyRequests)));

            // Others have their own, up to the host's.
            for (var i = 0; i < OutputApiEndpoints.FilingBundlesAtOnce; i++)
                supervisors.Add(await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor)));
            foreach (var one in supervisors.SkipLast(1))
                await HoldOneAsync(one);
            Assert.Equal(ApiProblems.DownloadBusyCode, Problem.Code(await Problem.ReadAsync(
                await supervisors[^1].PostAsync(filed.Url, body), HttpStatusCode.TooManyRequests)));
            // The packet alone is not held back.
            Assert.Equal(HttpStatusCode.OK, (await investigator.PostAsync($"/api/v1/filings/{filed.Id}/packet/pdf", body)).StatusCode);
        }
        finally
        {
            release.TrySetResult();
        }

        foreach (var download in held)
            Assert.Equal(HttpStatusCode.OK, (await download).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await supervisors[^1].PostAsync(filed.Url, body)).StatusCode);
        Assert.Equal(0, FilesWaiting());
        supervisors.ForEach(s => s.Dispose());
    }

    /// <summary>The API host with a store whose reads a test can hold.</summary>
    public sealed class Host : ApiTestHost
    {
        public HeldStore Store => Services.GetRequiredService<HeldStore>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRecordFileStore>();
                services.AddSingleton(sp => new HeldStore(new LocalRecordFileStore(sp.GetRequiredService<RecordFileStorePaths>())));
                services.AddSingleton<IRecordFileStore>(sp => sp.GetRequiredService<HeldStore>());
            });
        }
    }

    /// <summary>The disk store, whose files open only once a test lets them.</summary>
    public sealed class HeldStore(IRecordFileStore inner) : IRecordFileStore
    {
        private readonly SemaphoreSlim _reached = new(0);
        private Task _release = Task.CompletedTask;

        /// <summary>Holds every read until <paramref name="release"/> completes; the answer is released once for each that waits.</summary>
        public SemaphoreSlim HoldReads(Task release)
        {
            _release = release;
            return _reached;
        }

        public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
        {
            if (!_release.IsCompleted)
            {
                _reached.Release();
                await _release;
            }
            return await inner.OpenReadAsync(key, cancellationToken);
        }

        public Task PutAsync(string key, Stream content, CancellationToken cancellationToken) => inner.PutAsync(key, content, cancellationToken);
        public Task DeleteAsync(string key, CancellationToken cancellationToken) => inner.DeleteAsync(key, cancellationToken);
        public Task<bool> MoveAsync(string key, string toKey, CancellationToken cancellationToken) => inner.MoveAsync(key, toKey, cancellationToken);
        public IAsyncEnumerable<string> ListOlderThanAsync(string prefix, TimeSpan age, CancellationToken cancellationToken) =>
            inner.ListOlderThanAsync(prefix, age, cancellationToken);
    }
}

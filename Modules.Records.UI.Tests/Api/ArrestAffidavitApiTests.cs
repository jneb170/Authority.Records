using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using UglyToad.PdfPig;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The probable cause affidavit through the HTTP API (post-MVP item 12, PR 2): written, printed, marked as sworn and kept, with the
/// words the real PDF holds. What each request allows is in the integration tests (<c>ArrestAffidavitTests</c>); this is the paper.
/// </summary>
public sealed class ArrestAffidavitApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Facts = "I saw the person leave the store with the drill still in its box.";

    [Fact]
    public async Task AnAffidavit_IsPrintedAsItIsSigned_AndThePrintThatWasSignedIsKeptByteForByte()
    {
        var account = await host.CreateUserAsync(RoleNames.Supervisor);
        using var officer = await host.SignedInAsync(account);
        var id = await CreateArrestAsync(officer, incidentId: await CreateIncidentAsync(officer));
        var path = $"/api/v1/arrests/{id}/affidavits";

        var empty = await JsonAsync(await officer.GetAsync(path));
        Assert.Equal(("Probable cause affidavit", true, 0),
            (empty.GetProperty("title").GetString(), empty.GetProperty("canWrite").GetBoolean(), empty.GetProperty("affidavits").GetArrayLength()));

        // Nothing written and nobody named: a draft on every page, and no file of it is kept.
        var draft = Only(await JsonAsync(await officer.PostAsync(path, new { })));
        var affidavit = $"{path}/{draft.GetProperty("id").GetGuid()}";
        Assert.True(draft.GetProperty("printsAsDraft").GetBoolean());
        Assert.All(MarkOf(await (await officer.PostAsync($"{affidavit}/print", new { })).Content.ReadAsByteArrayAsync()), mark => Assert.Equal("DRAFT", mark));
        Assert.Equal(0, Only(await JsonAsync(await officer.GetAsync(path))).GetProperty("prints").GetArrayLength());

        await WriteAsync(officer, draft.GetProperty("statement"));
        var ready = Only(await JsonAsync(await officer.PutAsync(affidavit, new { chargeLineIds = Array.Empty<Guid>(), affiantIsWriter = true })));
        Assert.False(ready.GetProperty("printsAsDraft").GetBoolean());
        var missing = ready.GetProperty("missing").EnumerateArray().Select(m => m.GetString()!).ToList();
        Assert.Contains(missing, m => m.StartsWith("A charge:", StringComparison.Ordinal));

        var printed = await officer.PostAsync($"{affidavit}/print", new { });
        var signed = await printed.Content.ReadAsByteArrayAsync();
        var text = await PdfAsync(printed);
        foreach (var words in new[]
        {
            "Probable cause affidavit", "The accused", "Place of offense", "Statement", Facts, "Sworn to and subscribed before me on",
            "Signature of the person giving the oath", "Printed name and title", "For the court.",
        })
            Assert.Contains(words, text, StringComparison.OrdinalIgnoreCase);
        Assert.All(MarkOf(signed), Assert.Empty);
        Assert.DoesNotContain("penalty of perjury", text);
        // A second print, which nobody signs.
        await PdfAsync(await officer.PostAsync($"{affidavit}/print", new { }));

        var prints = Only(await JsonAsync(await officer.GetAsync(path))).GetProperty("prints").EnumerateArray().ToList();
        Assert.Equal([true, true], prints.Select(p => p.GetProperty("isCurrent").GetBoolean()));
        // Newest first: the first print is the last of them.
        var fileId = prints[^1].GetProperty("fileId").GetGuid();
        Assert.Contains(prints[^1].GetProperty("outputNumber").GetString()!, text);

        // The clock where it was signed, just now: never before the print was made.
        var signedAt = AgencyLocalTime.FromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)).Local.ToString("yyyy-MM-ddTHH:mm:00", CultureInfo.InvariantCulture);
        var marking = new { fileId, swornAt = new { at = signedAt }, oathGiverName = "Mara Whitfield", oathGiverTitle = "Magistrate" };
        Assert.Equal("arrest.affidavit.oath-giver.affiant", Problem.Code(await Problem.ReadAsync(
            await officer.PostAsync($"{affidavit}/sworn", marking with { oathGiverName = account.DisplayName }), HttpStatusCode.UnprocessableEntity)));
        var sworn = Only(await JsonAsync(await officer.PostAsync($"{affidavit}/sworn", marking)));
        Assert.Equal(("Sworn", "Mara Whitfield", signedAt),
            (sworn.GetProperty("state").GetString(), sworn.GetProperty("sworn").GetProperty("oathGiverName").GetString(),
                sworn.GetProperty("sworn").GetProperty("swornAt").GetProperty("at").GetString()));

        // What is opened is the paper that was signed, to the byte; the other print's file is gone, and nothing prints it again.
        var kept = await officer.GetAsync($"{path}/files/{fileId}");
        Assert.Contains(Facts, await PdfAsync(kept));
        Assert.Equal(SHA256.HashData(signed), SHA256.HashData(await kept.Content.ReadAsByteArrayAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await officer.GetAsync($"{path}/files/{prints[0].GetProperty("fileId").GetGuid()}")).StatusCode);
        Assert.Equal("arrest.affidavit.sworn.print",
            Problem.Code(await Problem.ReadAsync(await officer.PostAsync($"{affidavit}/print", new { }), HttpStatusCode.UnprocessableEntity)));
        var statement = sworn.GetProperty("statement").GetProperty("id").GetGuid();
        Assert.Equal("arrest.affidavit.sworn",
            Problem.Code(await Problem.ReadAsync(await officer.PostAsync($"/api/v1/narratives/{statement}/lock"), HttpStatusCode.UnprocessableEntity)));

        // A mistake in the marking is put right with the reason, and the paper stays the one that was signed.
        var correction = new { swornAt = new { at = signedAt }, oathGiverName = "Mara Whitfield", oathGiverTitle = "Judge", reason = "The title was mistyped." };
        Assert.Equal(HttpStatusCode.BadRequest, (await officer.PutAsync($"{affidavit}/sworn", correction with { reason = "" })).StatusCode);
        var corrected = Only(await JsonAsync(await officer.PutAsync($"{affidavit}/sworn", correction))).GetProperty("sworn");
        Assert.Equal(("Judge", "The title was mistyped.", "Magistrate", fileId),
            (corrected.GetProperty("oathGiverTitle").GetString(), corrected.GetProperty("correctionReason").GetString(),
                corrected.GetProperty("first").GetProperty("oathGiverTitle").GetString(), corrected.GetProperty("signedFileId").GetGuid()));
        Assert.Equal("arrest.affidavit.correction.nothing",
            Problem.Code(await Problem.ReadAsync(await officer.PutAsync($"{affidavit}/sworn", correction), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(SHA256.HashData(signed), SHA256.HashData(await (await officer.GetAsync($"{path}/files/{fileId}")).Content.ReadAsByteArrayAsync()));

        // The custody record says so, and no narrative list shows it.
        Assert.Equal(1, (await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/custody"))).GetProperty("swornAffidavit").GetProperty("number").GetInt32());
        Assert.Empty((await JsonAsync(await officer.GetAsync($"/api/v1/arrests/{id}/narratives"))).EnumerateArray());

        // The name of whoever gave the oath is in no audit row of a request, and in a change row only among its values.
        var rows = await host.AuditRowsForAsync(account.UserId);
        Assert.Contains(rows, r => r.RequestName == "MarkArrestAffidavitSwornCommand" && r.AggregateId == id);
        Assert.DoesNotContain(rows, r => AuditLogValues.WithoutValues(r.Payload ?? "").Contains("Whitfield", StringComparison.Ordinal) || (r.Message ?? "").Contains("Whitfield", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnotherAgencysAffidavits_AreNotFound()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var id = await CreateArrestAsync(officer);
        var path = $"/api/v1/arrests/{id}/affidavits";
        var affidavit = Only(await JsonAsync(await officer.PostAsync(path, new { }))).GetProperty("id").GetGuid();

        foreach (var response in new[]
        {
            await other.GetAsync(path),
            await other.PostAsync(path, new { }),
            await other.PutAsync($"{path}/{affidavit}", new { affiantIsWriter = true }),
            await other.PostAsync($"{path}/{affidavit}/print", new { }),
            await other.PostAsync($"{path}/{affidavit}/sworn", new { fileId = Guid.NewGuid(), swornAt = new { at = "2026-11-20T18:05:00" }, oathGiverName = "x" }),
            await other.PutAsync($"{path}/{affidavit}/sworn", new { swornAt = new { at = "2026-11-20T18:05:00" }, oathGiverName = "x", reason = "x" }),
            await other.GetAsync($"{path}/files/{Guid.NewGuid()}"),
        })
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        Assert.Single((await JsonAsync(await officer.GetAsync(path))).GetProperty("affidavits").EnumerateArray());
    }

    private static JsonElement Only(JsonElement read) => Assert.Single(read.GetProperty("affidavits").EnumerateArray());

    /// <summary>What is written across each page: it is slanted, so its letters are found by their size, not as a word.</summary>
    private static List<string> MarkOf(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var marks = document.GetPages().Select(p => string.Concat(p.Letters.Where(l => l.PointSize > 40).Select(l => l.Value))).ToList();
        Assert.NotEmpty(marks);
        return marks;
    }

    private static async Task WriteAsync(ApiClient client, JsonElement statement)
    {
        var narrative = $"/api/v1/narratives/{statement.GetProperty("id").GetGuid()}";
        Assert.True((await client.PostAsync($"{narrative}/lock")).IsSuccessStatusCode);
        var read = await JsonAsync(await client.GetAsync(narrative));
        var saved = await client.PutAsync(narrative,
            new { title = read.GetProperty("title").GetString(), content = Facts, expectedVersion = read.GetProperty("version").GetGuid() });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        Assert.True((await client.DeleteAsync($"{narrative}/lock")).IsSuccessStatusCode);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Mugshots;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 PR 12b (slice E): a name's and an arrest's photos over HTTP. The gallery, a multipart upload, the primary photo
/// and a removal, the image served at its <c>publicUrl</c>, and the rules moved into the handlers: the file must be the
/// image it says, and photos change under the record's own edit rules.
/// </summary>
public sealed class MugshotApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46];

    [Fact]
    public async Task ANamesPhotos_AreUploadedListedMadePrimaryAndRemoved_AndServed()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var path = $"/api/v1/names/{await CreatePersonAsync(officer)}/mugshots";

        var first = await UploadAsync(officer, path, Png, "image/png", "front.png");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var body = await JsonAsync(first, HttpStatusCode.Created);
        var firstId = body.GetProperty("mugshotId").GetGuid();
        var photo = Assert.Single(body.GetProperty("mugshots").EnumerateArray());
        Assert.True(photo.GetProperty("isPrimary").GetBoolean()); // the first photo is the primary one
        Assert.Equal(photo.GetProperty("publicUrl").GetString(), first.Headers.Location?.OriginalString);

        var second = await JsonAsync(await UploadAsync(officer, path, Jpeg, "image/jpeg", "side.jpg", capturedAt: "2026-11-20T09:30:00-06:00"),
            HttpStatusCode.Created);
        var secondId = second.GetProperty("mugshotId").GetGuid();
        var side = Single(second.GetProperty("mugshots"), secondId);
        Assert.False(side.GetProperty("isPrimary").GetBoolean());
        Assert.Equal(new DateTime(2026, 11, 20, 15, 30, 0, DateTimeKind.Utc), side.GetProperty("capturedAtUtc").GetDateTime().ToUniversalTime());

        Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"{path}/{secondId}/primary")).StatusCode);
        var gallery = await JsonAsync(await officer.GetAsync(path));
        Assert.True(Single(gallery, secondId).GetProperty("isPrimary").GetBoolean());
        Assert.False(Single(gallery, firstId).GetProperty("isPrimary").GetBoolean());

        // The image is served at its publicUrl, as it was stored.
        var image = await officer.GetAsync(Single(gallery, firstId).GetProperty("publicUrl").GetString()!);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await image.Content.ReadAsByteArrayAsync());

        // Removing the primary photo makes the other one primary.
        Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"{path}/{secondId}")).StatusCode);
        var left = Assert.Single((await JsonAsync(await officer.GetAsync(path))).EnumerateArray());
        Assert.Equal(firstId, left.GetProperty("id").GetGuid());
        Assert.True(left.GetProperty("isPrimary").GetBoolean());

        // A photo not on the record is not there for it.
        await Problem.ReadAsync(await officer.DeleteAsync($"{path}/{secondId}"), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await officer.PostAsync($"{path}/{Guid.NewGuid()}/primary"), HttpStatusCode.NotFound);
    }

    /// <summary>
    /// The file must be an image (1.25 PR 12b): bytes that are not a JPEG, PNG or WebP image are refused on the field,
    /// whatever type they are declared; a file over 5 MB is a 413; only those three types are taken. A photo whose
    /// declared type is wrong (a PNG saved as .jpg) is taken, and stored and served as what its bytes are.
    /// </summary>
    [Fact]
    public async Task AnUploadThatIsNotAnImage_IsRefused_AndOneMislabelled_IsStoredAsWhatItIs()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var path = $"/api/v1/names/{await CreatePersonAsync(officer)}/mugshots";

        foreach (var (content, type) in new (byte[], string)[]
                 {
                     ("<html><script>alert(1)</script></html>"u8.ToArray(), "image/png"),
                     ("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), "image/jpeg"),
                     ("GIF89a\u0001\u0000\u0001\u0000"u8.ToArray(), "image/webp"),
                     (Jpeg, "image/gif"),
                 })
        {
            var refused = await Problem.ReadAsync(await UploadAsync(officer, path, content, type, "photo"), HttpStatusCode.BadRequest);
            Assert.Equal("validation", Problem.Code(refused));
        }

        var tooLarge = new byte[MugshotImages.MaxBytes + 1];
        Png.CopyTo(tooLarge, 0);
        Assert.Equal("too-large", Problem.Code(await Problem.ReadAsync(await UploadAsync(officer, path, tooLarge, "image/png", "big.png"),
            HttpStatusCode.RequestEntityTooLarge)));

        Assert.Empty((await JsonAsync(await officer.GetAsync(path))).EnumerateArray());

        var mislabelled = await JsonAsync(await UploadAsync(officer, path, Png, "image/jpeg", "front.jpg"), HttpStatusCode.Created);
        var stored = Single(mislabelled.GetProperty("mugshots"), mislabelled.GetProperty("mugshotId").GetGuid());
        Assert.Equal("image/png", stored.GetProperty("contentType").GetString());
        var image = await officer.GetAsync(stored.GetProperty("publicUrl").GetString()!);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// The record's own write permission (1.25 PR 12b review): the commands need only records.write, and the page's
    /// gallery changes photos only in edit mode, which needs name.write or arrest.write. A role an agency gave
    /// records.write but not those is refused, for any id, and the photos are unchanged.
    /// </summary>
    [Fact]
    public async Task ARoleWithoutTheRecordsWritePermission_ChangesNoPhotos()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role,
            [Permissions.RecordsRead, Permissions.RecordsWrite, Permissions.NameRead, Permissions.ArrestRead]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var writer = await host.SignedInAsync(await host.CreateUserAsync(role, agency));

        foreach (var path in new[]
                 {
                     $"/api/v1/names/{await CreatePersonAsync(officer)}/mugshots",
                     $"/api/v1/arrests/{await CreateArrestAsync(officer)}/mugshots", // a draft: no lock needed
                 })
        {
            var photo = (await JsonAsync(await UploadAsync(officer, path, Png, "image/png", "a.png"), HttpStatusCode.Created))
                .GetProperty("mugshotId").GetGuid();
            foreach (var refused in new[]
                     {
                         await UploadAsync(writer, path, Jpeg, "image/jpeg", "b.jpg"),
                         await writer.PostAsync($"{path}/{photo}/primary"),
                         await writer.DeleteAsync($"{path}/{photo}"),
                         await writer.DeleteAsync($"{path}/{Guid.NewGuid()}"),
                     })
            {
                var problem = await Problem.ReadAsync(refused, HttpStatusCode.Forbidden);
                Assert.Contains(path.Contains("/names/") ? Permissions.NameWrite : Permissions.ArrestWrite, problem.GetProperty("detail").GetString());
            }

            var gallery = Assert.Single((await JsonAsync(await writer.GetAsync(path))).EnumerateArray());
            Assert.Equal(photo, gallery.GetProperty("id").GetGuid());
            Assert.True(gallery.GetProperty("isPrimary").GetBoolean());
        }
    }

    /// <summary>
    /// Photos change under the record's own edit rules, which the gallery's edit mode stood for on the page (the spec's
    /// finding): a name while nobody else edits it; an arrest freely as a draft, under the editor's lock once open, and
    /// never once closed. Another user's lock is the lock conflict, naming the holder.
    /// </summary>
    [Fact]
    public async Task PhotosChange_UnderTheRecordsOwnEditRules()
    {
        var agency = Guid.NewGuid();
        using var holder = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var other = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        var name = $"/api/v1/names/{await CreatePersonAsync(holder)}";
        var named = await JsonAsync(await UploadAsync(holder, $"{name}/mugshots", Png, "image/png", "a.png"), HttpStatusCode.Created);
        var namedId = named.GetProperty("mugshotId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{name}/lock")).StatusCode);
        foreach (var refused in new[]
                 {
                     await UploadAsync(other, $"{name}/mugshots", Png, "image/png", "b.png"),
                     await other.PostAsync($"{name}/mugshots/{namedId}/primary"),
                     await other.DeleteAsync($"{name}/mugshots/{namedId}"),
                 })
        {
            var conflict = await Problem.ReadAsync(refused, HttpStatusCode.Conflict);
            Assert.StartsWith("record.lock", Problem.Code(conflict));
            Assert.Equal(JsonValueKind.Object, conflict.GetProperty("lockedBy").ValueKind);
        }
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(holder, $"{name}/mugshots", Jpeg, "image/jpeg", "c.jpg")).StatusCode);

        // An arrest: free as a draft, the editor's lock once open, none once closed.
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(holder)}";
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(holder, $"{arrest}/mugshots", Png, "image/png", "booking.png")).StatusCode);
        await JsonAsync(await holder.PostAsync($"{arrest}/open"));
        await Problem.ReadAsync(await UploadAsync(holder, $"{arrest}/mugshots", Jpeg, "image/jpeg", "late.jpg"), HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.PostAsync($"{arrest}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(holder, $"{arrest}/mugshots", Jpeg, "image/jpeg", "late.jpg")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await holder.DeleteAsync($"{arrest}/lock")).StatusCode);
        await JsonAsync(await holder.PostAsync($"{arrest}/close"));
        // A closed arrest takes no lock, so no photo: the upload is refused for the lock it cannot have.
        Assert.Equal("record.lock.required", Problem.Code(await Problem.ReadAsync(
            await UploadAsync(holder, $"{arrest}/mugshots", Jpeg, "image/jpeg", "after.jpg"), HttpStatusCode.Conflict)));
        Assert.Equal("record.closed.lock", Problem.Code(await Problem.ReadAsync(await holder.PostAsync($"{arrest}/lock"), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(2, (await JsonAsync(await holder.GetAsync($"{arrest}/mugshots"))).GetArrayLength());
    }

    [Fact]
    public async Task ThePhotoRoutes_FollowTheRecordsReach_TheirPermissions_AndTheAntiforgeryToken()
    {
        var agency = Guid.NewGuid();
        const string role = RoleNames.Analyst;
        await host.SetAgencyRolePermissionsAsync(agency, role, [Permissions.RecordsRead, Permissions.NameRead, Permissions.ArrestRead]);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var reader = await host.SignedInAsync(await host.CreateUserAsync(role, agency));
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid()));
        using var otherJurisdiction = await host.SignedInAsync(
            await host.CreateUserAsync(RoleNames.Officer, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        var name = $"/api/v1/names/{await CreatePersonAsync(officer)}/mugshots";
        var arrest = $"/api/v1/arrests/{await CreateArrestAsync(officer)}/mugshots";
        var theirs = $"/api/v1/names/{await CreatePersonAsync(otherJurisdiction)}/mugshots";

        await JsonAsync(await reader.GetAsync(name));
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, name, Png, "image/png", "a.png")).StatusCode);

        // An arrest is its agency's; a name is the jurisdiction's, so another jurisdiction's is not there.
        await Problem.ReadAsync(await elsewhere.GetAsync(arrest), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await UploadAsync(elsewhere, arrest, Png, "image/png", "a.png"), HttpStatusCode.NotFound);
        await JsonAsync(await elsewhere.GetAsync(name)); // another agency of the jurisdiction reads its names
        await Problem.ReadAsync(await officer.GetAsync(theirs), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await UploadAsync(officer, theirs, Png, "image/png", "a.png"), HttpStatusCode.NotFound);
        Assert.Empty((await JsonAsync(await otherJurisdiction.GetAsync(theirs))).EnumerateArray());

        // The upload, a form, answers a missing token as every other route does, so a client knows to fetch a new one.
        var token = officer.AntiforgeryToken;
        officer.AntiforgeryToken = null;
        var unsigned = await UploadAsync(officer, name, Png, "image/png", "a.png");
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(unsigned, HttpStatusCode.BadRequest)));
        officer.AntiforgeryToken = token;
        Assert.Empty((await JsonAsync(await officer.GetAsync(name))).EnumerateArray());
    }

    [Fact]
    public async Task TheOpenApiDocument_DescribesTheUploadAsAForm()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await officer.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");
        foreach (var owner in new[] { "names", "arrests" })
        {
            var gallery = paths.GetProperty($"/api/v1/{owner}/{{id}}/mugshots");
            Assert.True(gallery.TryGetProperty("get", out _), owner);
            Assert.True(gallery.GetProperty("post").GetProperty("requestBody").GetProperty("content").TryGetProperty("multipart/form-data", out _), owner);
            Assert.True(paths.GetProperty($"/api/v1/{owner}/{{id}}/mugshots/{{mugshotId}}/primary").TryGetProperty("post", out _));
            Assert.True(paths.GetProperty($"/api/v1/{owner}/{{id}}/mugshots/{{mugshotId}}").TryGetProperty("delete", out _));
        }
    }

    private static Task<HttpResponseMessage> UploadAsync(
        ApiClient client, string path, byte[] content, string contentType, string fileName, bool? makePrimary = null, string? capturedAt = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        if (makePrimary is { } primary)
            form.Add(new StringContent(primary ? "true" : "false"), "makePrimary");
        if (capturedAt is not null)
            form.Add(new StringContent(capturedAt), "capturedAt");
        return client.PostAsync(path, form);
    }

    private static JsonElement Single(JsonElement gallery, Guid id) =>
        Assert.Single(gallery.EnumerateArray(), m => m.GetProperty("id").GetGuid() == id);
}

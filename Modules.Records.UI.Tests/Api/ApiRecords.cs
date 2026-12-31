using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using UglyToad.PdfPig;

namespace Modules.Records.UI.Tests.Api;

/// <summary>Records made through the API for a test, the way a client makes them, and the JSON a response carries.</summary>
public static class ApiRecords
{
    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    /// <summary>
    /// The Officer default without what Admin does not hold, its lookups (1G.1, D6): what the Roles screen sends when an administrator
    /// copies that role, since nobody gives a permission they don't hold.
    /// </summary>
    public static readonly object[] OfficerGrantsOfAdmin =
    [
        .. RoleGrants.Defaults(RoleNames.Officer).Where(g => RoleGrants.Defaults(RoleNames.Admin).ContainsKey(g.Key))
            .Select(g => new { permission = g.Key, scope = PermissionScopes.NameOf(g.Value) }),
    ];

    /// <summary>The words of a PDF the API answered as an attachment named *.pdf, never stored.</summary>
    public static async Task<string> PdfAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.EndsWith(".pdf", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var pdf = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return string.Join(' ', pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    /// <summary>A draft incident; its id.</summary>
    public static async Task<Guid> CreateIncidentAsync(ApiClient client, string description = "Created by a test", string? cfsNum = null)
    {
        var incident = await JsonAsync(await client.PostAsync("/api/v1/incidents", new { description, cfsNum }), HttpStatusCode.Created);
        return incident.GetProperty("id").GetGuid();
    }

    /// <summary>A location in the jurisdiction's index; its id.</summary>
    public static async Task<Guid> CreateLocationAsync(ApiClient client, string? street = null)
    {
        var location = await JsonAsync(await client.PostAsync("/api/v1/locations",
            new { streetAddress = street ?? $"Test {Guid.NewGuid():N}", city = "Plano" }), HttpStatusCode.Created);
        return location.GetProperty("id").GetGuid();
    }

    /// <summary>A computer (NIBRS 07) in the property index, with no serial; its id.</summary>
    public static async Task<Guid> CreatePropertyItemAsync(ApiClient client)
    {
        var item = await JsonAsync(await client.PostAsync("/api/v1/property", new
        {
            details = new { propertyDescriptionCode = "07", isIdentifiable = true, serialNumberState = "None", description = $"Laptop {Guid.NewGuid():N}" },
        }), HttpStatusCode.Created);
        return item.GetProperty("id").GetGuid();
    }

    /// <summary>A person in the name index, unique per call; its id.</summary>
    public static async Task<Guid> CreatePersonAsync(ApiClient client, string? lastName = null)
    {
        var created = await JsonAsync(await client.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = lastName ?? $"Test{Guid.NewGuid():N}", firstName = "Pat" }), HttpStatusCode.Created);
        return created.GetProperty("name").GetProperty("id").GetGuid();
    }

    /// <summary>A draft arrest of a new person, arrested at 14:30 on 20 Nov 2026 by the agency's clock; its id.</summary>
    public static async Task<Guid> CreateArrestAsync(ApiClient client, Guid? nameId = null, Guid? incidentId = null)
    {
        var arrest = await JsonAsync(await client.PostAsync("/api/v1/arrests", new
        {
            nameId = nameId ?? await CreatePersonAsync(client),
            arrestedAt = "2026-11-20T14:30:00",
            primaryIncidentId = incidentId,
        }), HttpStatusCode.Created);
        return arrest.GetProperty("id").GetGuid();
    }

    /// <summary>A citation not yet issued, dated 14:30 on 20 Nov 2026 by the agency's clock; its id.</summary>
    public static async Task<Guid> CreateCitationAsync(ApiClient client, string description = "Speeding", IReadOnlyList<long>? incidentRecordNumbers = null)
    {
        var citation = await JsonAsync(await client.PostAsync("/api/v1/citations", new
        {
            description,
            issueDate = "2026-11-20T14:30:00",
            incidentRecordNumbers,
        }), HttpStatusCode.Created);
        return citation.GetProperty("id").GetGuid();
    }

    /// <summary>
    /// A draft incident with what the agency's default <c>IncidentRequiredFields</c> asks for before it is opened or
    /// closed (when it occurred, a location and a narrative), saved under the lock and released; its id.
    /// </summary>
    public static async Task<Guid> CreateCompleteIncidentAsync(ApiClient client, string description = "Complete report", string? cfsNum = null)
    {
        var id = await CreateIncidentAsync(client, description, cfsNum);
        var locationId = await CreateLocationAsync(client);

        var incidentNum = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new
        {
            incidentNum,
            description,
            cfsNum,
            locationId,
            occurredOn = new DateTimeOffset(2026, 11, 20, 14, 30, 0, TimeSpan.FromHours(-6)),
        }));
        await JsonAsync(await client.PostAsync($"/api/v1/incidents/{id}/narratives", new { title = "Initial", content = "Officer arrived." }),
            HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        return id;
    }
}

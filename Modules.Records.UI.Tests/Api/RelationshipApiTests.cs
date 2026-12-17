using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// 1.25 slice F, the relationship graph: a record's related records by its number, on incidents, arrests, citations,
/// names and locations, sending the request the record pages' related-records panel sends. A record the caller may not
/// see is a 404 like a number not there; each group holds only what they may see, and a victim with a pseudonym is
/// shown by it.
/// </summary>
public sealed class RelationshipApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    /// <summary>A record number no record has.</summary>
    private const long NoSuchNumber = long.MaxValue;

    [Fact]
    public async Task EachRecordsGraph_IsReadByItsNumber_WithTheRecordsLinkedToIt()
    {
        var agency = Guid.NewGuid();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        var nameId = await CreatePersonAsync(officer);
        var incidentId = await CreateCompleteIncidentAsync(officer);
        var incident = await JsonAsync(await officer.GetAsync($"/api/v1/incidents/{incidentId}"));
        var incidentNumber = incident.GetProperty("recordNumber").GetInt64();
        var arrestNumber = await NumberAsync(officer, $"/api/v1/arrests/{await CreateArrestAsync(officer, nameId, incidentId)}");
        var citationNumber = await NumberAsync(officer, $"/api/v1/citations/{await CreateCitationAsync(officer, "Speeding", [incidentNumber])}");
        var nameNumber = await NumberAsync(officer, $"/api/v1/names/{nameId}");
        var locationNumber = await NumberAsync(officer, $"/api/v1/locations/{incident.GetProperty("locationId").GetGuid()}");

        var ofIncident = await GraphAsync(officer, "incidents", incidentNumber);
        Assert.Equal(("Incident", incidentNumber), Source(ofIncident));
        // The React app's by-number route of each record (classic retirement B3), the source's and every item's.
        Assert.Equal($"/app/incidents/by-number/{incidentNumber}", ofIncident.GetProperty("source").GetProperty("navigationUrl").GetString());
        Assert.Equal([("Location", locationNumber)], Group(ofIncident, "Location"));
        Assert.Equal([("Arrest", arrestNumber)], Group(ofIncident, "Linked Arrests"));
        Assert.Equal([("Citation", citationNumber)], Group(ofIncident, "Linked Citations"));

        var ofArrest = await GraphAsync(officer, "arrests", arrestNumber);
        Assert.Equal(("Arrest", arrestNumber), Source(ofArrest));
        Assert.Equal([("Incident", incidentNumber)], Group(ofArrest, "Primary Incident"));
        Assert.Equal([("Incident", incidentNumber)], Group(ofArrest, "Linked Incidents"));
        Assert.Equal([("Name", nameNumber)], Group(ofArrest, "Suspect"));

        var ofCitation = await GraphAsync(officer, "citations", citationNumber);
        Assert.Equal(("Citation", citationNumber), Source(ofCitation));
        Assert.Equal([("Incident", incidentNumber)], Group(ofCitation, "Linked Incidents"));

        var ofName = await GraphAsync(officer, "names", nameNumber);
        Assert.Equal(("Name", nameNumber), Source(ofName));
        Assert.Equal([("Arrest", arrestNumber)], Group(ofName, "Related Arrests"));

        var ofLocation = await GraphAsync(officer, "locations", locationNumber);
        Assert.Equal(("Location", locationNumber), Source(ofLocation));
        Assert.Equal([("Incident", incidentNumber)], Group(ofLocation, "Related Incidents"));

        foreach (var graph in new[] { ofIncident, ofArrest, ofCitation, ofName, ofLocation })
            Assert.All(Items(graph).Append(graph.GetProperty("source")), record => Assert.Equal(
                $"/app/{Area(record.GetProperty("recordType").GetString())}/by-number/{record.GetProperty("recordNumber").GetInt64()}",
                record.GetProperty("navigationUrl").GetString()));

        // Each view is audited as a view of the record it names, by its number.
        var rows = (await host.AuditRowsForAsync(account.UserId)).Where(r => r.RequestName == "GetRecordRelationshipsQuery").ToList();
        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.Equal(AuditOutcomes.Succeeded, row.Outcome));
        Assert.Equal(
            new HashSet<(string, long?)>
            {
                (AuditSubjects.Incident, incidentNumber), (AuditSubjects.Arrest, arrestNumber), (AuditSubjects.Citation, citationNumber),
                (AuditSubjects.Name, nameNumber), (AuditSubjects.Location, locationNumber),
            },
            rows.Select(r => (r.RecordType, r.RecordNumber)).ToHashSet());

        using var anonymous = host.NewClient();
        foreach (var type in Types)
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Route(type, NoSuchNumber))).StatusCode);
    }

    [Fact]
    public async Task ARecordTheCallerMayNotSee_IsA404_AsANumberNotThereIs()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var outsider = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid()));

        // Another agency's arrest; the arrestee is in the jurisdiction's shared name index, without it.
        var nameId = await CreatePersonAsync(supervisor);
        var nameNumber = await NumberAsync(supervisor, $"/api/v1/names/{nameId}");
        var arrestNumber = await NumberAsync(supervisor, $"/api/v1/arrests/{await CreateArrestAsync(supervisor, nameId)}");
        await AssertHiddenAsync(outsider, "arrests", arrestNumber);
        var seenByOutsider = await GraphAsync(outsider, "names", nameNumber);
        Assert.DoesNotContain(Items(seenByOutsider), i => i.GetProperty("recordType").GetString() == "Arrest");

        // The shared indexes are the jurisdiction's: another jurisdiction's name and location.
        using var elsewhere = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, Guid.NewGuid(), jurisdictionId: Guid.NewGuid()));
        await AssertHiddenAsync(elsewhere, "names", nameNumber);
        await AssertHiddenAsync(elsewhere, "locations", await NumberAsync(supervisor, $"/api/v1/locations/{await CreateLocationAsync(supervisor)}"));

        // Another agency's citation.
        await AssertHiddenAsync(outsider, "citations", await NumberAsync(supervisor, $"/api/v1/citations/{await CreateCitationAsync(supervisor)}"));

        // A deleted name and a deleted location, in the jurisdiction's shared indexes.
        var deletedName = await CreatePersonAsync(supervisor);
        var deletedNameNumber = await NumberAsync(supervisor, $"/api/v1/names/{deletedName}");
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/names/{deletedName}")).StatusCode);
        await AssertHiddenAsync(officer, "names", deletedNameNumber);
        var deletedLocation = await CreateLocationAsync(supervisor);
        var deletedLocationNumber = await NumberAsync(supervisor, $"/api/v1/locations/{deletedLocation}");
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/locations/{deletedLocation}")).StatusCode);
        await AssertHiddenAsync(officer, "locations", deletedLocationNumber);

        // A restricted incident nobody granted the officer.
        var restricted = await CreateIncidentAsync(officer);
        var restrictedNumber = await NumberAsync(officer, $"/api/v1/incidents/{restricted}");
        await host.RestrictRecordAsync(restricted, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        await AssertHiddenAsync(officer, "incidents", restrictedNumber);

        // A deleted incident, for those who may not restore it; those who may still read it (decision 2).
        var deleted = await CreateIncidentAsync(officer);
        var deletedNumber = await NumberAsync(officer, $"/api/v1/incidents/{deleted}");
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{deleted}")).StatusCode);
        await AssertHiddenAsync(officer, "incidents", deletedNumber);
        Assert.Equal(("Incident", deletedNumber), Source(await GraphAsync(supervisor, "incidents", deletedNumber)));

        // A deleted arrest, even for its deleter (the owner's ruling of 13 December), and gone from its arrestee's graph.
        var deletedArrestId = await CreateArrestAsync(supervisor, nameId);
        var deletedArrestNumber = await NumberAsync(supervisor, $"/api/v1/arrests/{deletedArrestId}");
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/arrests/{deletedArrestId}")).StatusCode);
        await AssertHiddenAsync(supervisor, "arrests", deletedArrestNumber);
        Assert.Equal([("Arrest", arrestNumber)], Group(await GraphAsync(supervisor, "names", nameNumber), "Related Arrests"));
    }

    /// <summary>
    /// The specification's known gap (a role holding records.read without arrest.read seeing arrests in the graph) does
    /// not hold: each group is read through the caller's visibility, which needs arrest.read for arrests.
    /// </summary>
    [Fact]
    public async Task ACallerWithoutArrestRead_GetsNoArrestsInAnyGraph()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.ArrestRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var nameId = await CreatePersonAsync(supervisor);
        var nameNumber = await NumberAsync(supervisor, $"/api/v1/names/{nameId}");
        var incidentId = await CreateIncidentAsync(supervisor);
        var incidentNumber = await NumberAsync(supervisor, $"/api/v1/incidents/{incidentId}");
        var locationId = await CreateLocationAsync(supervisor);
        var locationNumber = await NumberAsync(supervisor, $"/api/v1/locations/{locationId}");
        var arrestNumber = (await JsonAsync(await supervisor.PostAsync("/api/v1/arrests",
                new { nameId, arrestedAt = "2026-11-20T14:30:00", primaryIncidentId = incidentId, locationId }), HttpStatusCode.Created))
            .GetProperty("recordNumber").GetInt64();
        var citationNumber = await NumberAsync(supervisor, $"/api/v1/citations/{await CreateCitationAsync(supervisor, "Speeding", [incidentNumber])}");

        // Those who read arrests see it.
        Assert.Equal([("Arrest", arrestNumber)], Group(await GraphAsync(supervisor, "incidents", incidentNumber), "Linked Arrests"));
        Assert.Equal([("Arrest", arrestNumber)], Group(await GraphAsync(supervisor, "names", nameNumber), "Related Arrests"));
        Assert.Equal([("Arrest", arrestNumber)], Group(await GraphAsync(supervisor, "locations", locationNumber), "Related Arrests"));

        var ofIncident = await GraphAsync(officer, "incidents", incidentNumber);
        Assert.Equal([("Citation", citationNumber)], Group(ofIncident, "Linked Citations"));
        Assert.DoesNotContain(Items(ofIncident), i => i.GetProperty("recordType").GetString() == "Arrest");
        Assert.DoesNotContain(Items(await GraphAsync(officer, "names", nameNumber)), i => i.GetProperty("recordType").GetString() == "Arrest");
        Assert.DoesNotContain(Items(await GraphAsync(officer, "locations", locationNumber)), i => i.GetProperty("recordType").GetString() == "Arrest");
        await AssertHiddenAsync(officer, "arrests", arrestNumber);
    }

    /// <summary>
    /// The request needs records.read only, as on the page, so a type the agency has switched off is the missing number's
    /// 404 here, not the 403 module-switched-off of the module's own routes; its records leave the other graphs too.
    /// </summary>
    [Fact]
    public async Task ATypeSwitchedOffForTheAgency_IsA404_AndLeavesTheOtherGraphs()
    {
        var agency = Guid.NewGuid();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incidentNumber = await NumberAsync(officer, $"/api/v1/incidents/{await CreateIncidentAsync(officer)}");
        var citationNumber = await NumberAsync(officer, $"/api/v1/citations/{await CreateCitationAsync(officer, "Speeding", [incidentNumber])}");
        Assert.Equal([("Citation", citationNumber)], Group(await GraphAsync(officer, "incidents", incidentNumber), "Linked Citations"));

        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Citations}", new { enabled = false, expectedVersion = 0 })).StatusCode);

        await AssertHiddenAsync(officer, "citations", citationNumber);
        Assert.DoesNotContain(Items(await GraphAsync(officer, "incidents", incidentNumber)), i => i.GetProperty("recordType").GetString() == "Citation");
    }

    [Fact]
    public async Task ARoleWithoutRecordsRead_IsRefusedEveryGraph()
    {
        var agency = Guid.NewGuid();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead).ToArray());
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        foreach (var type in Types)
            await Problem.ReadAsync(await officer.GetAsync(Route(type, NoSuchNumber)), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AVictimWithAPseudonym_IsShownByIt_ToThoseWhoMayNotSeeTheTrueName()
    {
        const string trueName = "Quillfeather";
        var agency = Guid.NewGuid();
        var victimRole = await host.AddPicklistItemAsync(agency, PicklistTypes.NameInvolvementRole, "Victim", "Victim");
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Records, agency));
        var incidentId = await CreateIncidentAsync(officer, $"{trueName} reported the theft");
        var incidentNumber = await NumberAsync(officer, $"/api/v1/incidents/{incidentId}");
        var victimId = (await JsonAsync(await officer.PostAsync("/api/v1/names",
            new { nameType = "Person", lastOrBusinessName = trueName, firstName = "Pat", dateOfBirth = "1980-06-01" }), HttpStatusCode.Created))
            .GetProperty("name").GetProperty("id").GetGuid();
        var involvement = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{incidentId}/persons",
            new { nameId = victimId, roleId = victimRole }), HttpStatusCode.Created)).GetProperty("involvementId").GetGuid();

        // A dual arrest: the victim arrested too, on the same incident.
        var arrestNumber = await NumberAsync(officer, $"/api/v1/arrests/{await CreateArrestAsync(officer, victimId, incidentId)}");
        await JsonAsync(await clerk.PostAsync($"/api/v1/involvements/{involvement}/pseudonym",
            new { pseudonym = "A.B.", basis = "FamilyViolence", formReceivedOn = AgencyToday() }), HttpStatusCode.Created);

        // The officer (no records.pseudonym) sees the pseudonym in the incident's description and in place of the arrestee.
        var response = await officer.GetAsync(Route("incidents", incidentNumber));
        var ofIncident = await JsonAsync(response);
        Assert.DoesNotContain(trueName, Problem.WithoutTrace(await response.Content.ReadAsStringAsync()), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("A.B.", ofIncident.GetProperty("source").GetProperty("subtitle").GetString());
        var arrested = Assert.Single(Items(ofIncident), i => i.GetProperty("recordType").GetString() == "Arrest");
        Assert.Equal((arrestNumber, "A.B. (pseudonym)"), (arrested.GetProperty("recordNumber").GetInt64(), arrested.GetProperty("subtitle").GetString()));

        // The arrest's graph shows the incident's description as the officer may see it.
        var primary = Assert.Single(Items(await GraphAsync(officer, "arrests", arrestNumber)), i => i.GetProperty("recordType").GetString() == "Incident"
            && i.GetProperty("relationshipLabel").GetString() == "Primary incident");
        Assert.DoesNotContain(trueName, primary.GetProperty("subtitle").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("A.B.", primary.GetProperty("subtitle").GetString());

        // The records clerk, who holds records.pseudonym, sees the true name.
        var seenByClerk = await GraphAsync(clerk, "incidents", incidentNumber);
        Assert.Contains(trueName, seenByClerk.GetProperty("source").GetProperty("subtitle").GetString());
        Assert.StartsWith(trueName, Assert.Single(Items(seenByClerk), i => i.GetProperty("recordType").GetString() == "Arrest")
            .GetProperty("subtitle").GetString());
    }

    private static readonly string[] Types = ["incidents", "arrests", "citations", "names", "locations"];

    private static string Route(string type, long number) => $"/api/v1/{type}/by-number/{number}/relationships";

    private static async Task<JsonElement> GraphAsync(ApiClient client, string type, long number) =>
        await JsonAsync(await client.GetAsync(Route(type, number)));

    private static async Task<long> NumberAsync(ApiClient client, string path) =>
        (await JsonAsync(await client.GetAsync(path))).GetProperty("recordNumber").GetInt64();

    /// <summary>The 404 for the record is the one for a number not there, word for word.</summary>
    private static async Task AssertHiddenAsync(ApiClient client, string type, long number)
    {
        var hidden = await Problem.ReadAsync(await client.GetAsync(Route(type, number)), HttpStatusCode.NotFound);
        var missing = await Problem.ReadAsync(await client.GetAsync(Route(type, NoSuchNumber)), HttpStatusCode.NotFound);
        Assert.Equal("not-found", Problem.Code(hidden));
        Assert.Equal(
            (missing.GetProperty("title").GetString(), missing.GetProperty("detail").GetString()),
            (hidden.GetProperty("title").GetString(), hidden.GetProperty("detail").GetString()));
    }

    private static (string?, long) Source(JsonElement graph) =>
        (graph.GetProperty("source").GetProperty("recordType").GetString(), graph.GetProperty("source").GetProperty("recordNumber").GetInt64());

    private static string Area(string? recordType) => recordType switch
    {
        "Incident" => "incidents",
        "Arrest" => "arrests",
        "Citation" => "citations",
        "Name" => "names",
        "Location" => "locations",
        _ => throw new InvalidOperationException($"Not a graph record type: {recordType}"),
    };

    private static IEnumerable<JsonElement> Items(JsonElement graph) =>
        graph.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray());

    private static List<(string?, long)> Group(JsonElement graph, string title) =>
        Assert.Single(graph.GetProperty("groups").EnumerateArray(), g => g.GetProperty("title").GetString() == title)
            .GetProperty("items").EnumerateArray()
            .Select(i => (i.GetProperty("recordType").GetString(), i.GetProperty("recordNumber").GetInt64()))
            .ToList();

    private static DateOnly AgencyToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)));
}

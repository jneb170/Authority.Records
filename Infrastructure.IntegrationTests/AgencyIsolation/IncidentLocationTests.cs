using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.AgencyIsolation;

/// <summary>
/// The place of an incident is one of the location index its agency shares with the others of its jurisdiction, chosen by
/// someone who may read that index. A save refuses another as one that does not exist, so the refusal says nothing about a
/// location of agencies outside the jurisdiction. A place the report already has is kept. New reports are refused the same
/// over HTTP (<c>IncidentApiTests.ALocationOutsideTheJurisdiction_IsRefusedAsAnUnknownOne_OnASaveAndANewReport</c>).
/// </summary>
public sealed class IncidentLocationTests : MasterIndexHarness
{
    private const string NotFound = "Linked location not found.";

    /// <summary>A report of agency A's as it is saved again, by each request that saves one.</summary>
    public static TheoryData<string> Saves => [nameof(SaveIncidentPageCommand), nameof(UpdateIncidentDetailsCommand)];

    private static IncidentDetails Details(string number, string description) =>
        new() { IncidentNum = number, Description = description, LocalNum = string.Empty };

    private Task SaveAsync(string request, Guid incidentId, Guid? locationId, string description) =>
        request == nameof(SaveIncidentPageCommand)
            ? Send(Versioned(new SaveIncidentPageCommand(incidentId, Details("26-000801", description), locationId)))
            : Send(new UpdateIncidentDetailsCommand(incidentId, Details("26-000801", description), LocationId: locationId));

    private async Task<Guid> ReportAsync()
    {
        ActAs(UserA, AgencyA);
        return await CreateIncidentAsync(open: false, number: "26-000801");
    }

    /// <summary>A location of agencies outside this one's jurisdiction, in the same database.</summary>
    private async Task<Guid> LocationElsewhereAsync()
    {
        var location = new LocationFactory().Create(Guid.NewGuid(), "Elsewhere Rd", "Austin", streetNumber: "100");
        await using var db = CreateDb();
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    }

    private async Task<Guid> DeletedLocationAsync()
    {
        var id = await CreateLocationAsync("Gone St");
        await DeleteAsync(id);
        return id;
    }

    private async Task DeleteAsync(Guid locationId)
    {
        await using var db = CreateDb();
        (await db.Locations.SingleAsync(l => l.Id == locationId)).SoftDelete(UserA);
        await db.SaveChangesAsync();
    }

    private async Task<(Guid? LocationId, string Description)> StoredAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
        return (incident.LocationId, incident.Description);
    }

    private static async Task RefusedAsync(Func<Task> save) =>
        Assert.Equal(NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(save)).Message);

    private void WithoutLocations() =>
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.IncidentWrite });

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task A_save_refuses_a_location_outside_the_jurisdiction_as_one_that_does_not_exist(string request)
    {
        var elsewhere = await LocationElsewhereAsync();
        var deleted = await DeletedLocationAsync();
        var oak = await CreateLocationAsync("Oak");
        var incidentId = await ReportAsync();
        await SaveAsync(request, incidentId, oak, "As written");

        foreach (var place in new[] { elsewhere, Guid.NewGuid(), deleted })
            await RefusedAsync(() => SaveAsync(request, incidentId, place, "Changed with it"));

        // Nothing of a refused save is kept.
        Assert.Equal((oak, "As written"), await StoredAsync(incidentId));
    }

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task A_save_takes_a_location_another_agency_of_the_jurisdiction_added(string request)
    {
        ActAs(UserB, AgencyB);
        var shared = await CreateLocationAsync("Shared St");
        var incidentId = await ReportAsync();

        await SaveAsync(request, incidentId, shared, "At a shared place");

        Assert.Equal((shared, "At a shared place"), await StoredAsync(incidentId));
    }

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task Who_may_not_read_locations_chooses_none_but_saves_the_report_with_the_one_it_has(string request)
    {
        var oak = await CreateLocationAsync("Oak");
        var elm = await CreateLocationAsync("Elm");
        var incidentId = await ReportAsync();
        await SaveAsync(request, incidentId, oak, "As written");

        WithoutLocations();
        await RefusedAsync(() => SaveAsync(request, incidentId, elm, "Changed with it"));
        Assert.Equal((oak, "As written"), await StoredAsync(incidentId));

        await SaveAsync(request, incidentId, oak, "Same place");
        Assert.Equal((oak, "Same place"), await StoredAsync(incidentId));
        await SaveAsync(request, incidentId, null, "No place");
        Assert.Equal((null, "No place"), await StoredAsync(incidentId));
    }

    [Theory]
    [MemberData(nameof(Saves))]
    public async Task A_report_whose_location_was_deleted_since_is_still_saved(string request)
    {
        var oak = await CreateLocationAsync("Oak");
        var incidentId = await ReportAsync();
        await SaveAsync(request, incidentId, oak, "As written");
        await DeleteAsync(oak);

        await SaveAsync(request, incidentId, oak, "Written on");

        Assert.Equal((oak, "Written on"), await StoredAsync(incidentId));
    }

    [Fact]
    public async Task A_save_made_on_an_older_version_is_told_so_before_its_location_is_asked_about()
    {
        var gone = await DeletedLocationAsync();
        var incidentId = await ReportAsync();
        var older = Versioned(new SaveIncidentPageCommand(incidentId, Details("26-000801", "On the older version"), gone));
        await SaveAsync(nameof(SaveIncidentPageCommand), incidentId, null, "Saved since");

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(older));

        Assert.Equal((null, "Saved since"), await StoredAsync(incidentId));
    }
}

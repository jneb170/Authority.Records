using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The NIBRS property loader's queries on PostgreSQL (roadmap 1.10N PR 3, D12): the role read from the agency's picklist in
/// the same query, the report's copy of the item (an owned type), the live item's code past only its agency filter, the drug
/// lines, and the count of official-role entries on linked arrests, none of which the in-memory SQLite tests translate as
/// PostgreSQL does.
/// </summary>
public sealed class PostgresNibrsPropertyTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresNibrsPropertyTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task TheLoader_ReadsTheIncidentsOfficialEntries_AndCountsItsLinkedArrestsAndCitationsProperty()
    {
        var (tenant, agency, user) = (Database.TenantId, Database.AgencyId, Guid.NewGuid());
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = tenant,
            AgencyId = agency,
            Details = new IncidentDetails { IncidentNum = "26-PG0001", Description = "PostgreSQL property", LocalNum = string.Empty },
        });
        var arrest = new Arrest(tenant, agency, null, new DateTime(2026, 6, 16, 10, 0, 0), "AR-26-PG01", null, AgencyTimeZone.FromConfigValue(null));
        var arrestId = arrest.Id;
        PicklistItem Pick(string type, string value) => new(tenant, agency, type, value, value, 0);
        var stolen = Pick(PicklistTypes.PropertyInvolvementRole, "7");
        var seized = Pick(PicklistTypes.PropertyInvolvementRole, "6");
        var evidence = Pick(PicklistTypes.PropertyInvolvementRole, "EVIDENCE");
        var marijuana = Pick(PicklistTypes.DrugType, "E");
        var ounces = Pick(PicklistTypes.DrugMeasurement, "OZ");
        var laptop = new PropertyItem(tenant, agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.Known, SerialNumber = "PG123456",
        });
        var drugs = new PropertyItem(tenant, agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "10", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
        });
        var cash = new PropertyItem(tenant, agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "20", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None,
        });

        var onIncident = new PropertyInvolvement(tenant, agency, InvolvementOwnerTypes.Incident, incident.Id, laptop, stolen.Id, null, 1, 1, user);
        onIncident.UpdatePropertyDetails(new PropertyInvolvementFacts { Value = 1_200 }, laptop.PropertyDescriptionCode, user);
        var seizedDrugs = new PropertyInvolvement(tenant, agency, InvolvementOwnerTypes.Incident, incident.Id, drugs, seized.Id, null, 1, 2, user);
        seizedDrugs.UpdatePropertyDetails(new PropertyInvolvementFacts
        {
            DrugLines = [new PropertyDrugLine(marijuana.Id, "E", 0.6m, ounces.Id, "OZ")],
        }, drugs.PropertyDescriptionCode, user);
        var held = new PropertyInvolvement(tenant, agency, InvolvementOwnerTypes.Incident, incident.Id, cash, evidence.Id, null, 1, 3, user);
        var onArrest = new PropertyInvolvement(tenant, agency, InvolvementOwnerTypes.Arrest, arrestId, cash, seized.Id, null, 1, 1, user);
        var citation = new Citation(tenant, agency, "Possession of drug paraphernalia", new DateTime(2026, 6, 16), "CT-26-PG01");
        var onCitation = new PropertyInvolvement(tenant, agency, InvolvementOwnerTypes.Citation, citation.Id, cash, seized.Id, null, 1, 1, user);

        await using (var write = Database.CreateAppContext())
        {
            write.Incidents.Add(incident);
            write.Arrests.Add(arrest);
            write.IncidentArrestLinks.Add(new IncidentArrestLink(tenant, incident.Id, arrestId, user));
            write.Citations.Add(citation);
            write.IncidentCitationLinks.Add(new IncidentCitationLink(tenant, incident.Id, citation.Id, user));
            write.PicklistItems.AddRange(stolen, seized, evidence, marijuana, ounces);
            write.PropertyItems.AddRange(laptop, drugs, cash);
            write.PropertyInvolvements.AddRange(onIncident, seizedDrugs, held, onArrest, onCitation);
            await write.SaveChangesAsync();
        }

        await using var read = Database.CreateAppContext();
        var (entries, localEntries, linkedRecordProperty) = await IncidentNibrsProperty.LoadAsync(read, incident, CancellationToken.None);

        Assert.Equal([(1, "7", "07", "07", (long?)1_200), (2, "6", "10", "10", null)],
            entries.Select(e => (e.ItemNumber, e.LossType, e.DescriptionCode, e.ItemDescriptionCode!, e.Value)));
        var line = Assert.Single(entries[1].DrugLineList);
        Assert.Equal(("E", 0.6m, "OZ"), (line.DrugType, line.Quantity!.Value, line.Measurement));
        Assert.Equal(2, linkedRecordProperty);

        // The item held as Evidence is never reported; 074's and 078's messages name it by its role's label (1.10N PR 4a).
        var local = Assert.Single(localEntries);
        Assert.Equal((held.Id, 3, evidence.Label), (local.InvolvementId, local.ItemNumber, local.Role));
    }
}

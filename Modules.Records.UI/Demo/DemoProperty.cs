using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Property on the seeded incidents (roadmap 1.10), so the property index and the incident's
/// property list have something to show, each item from the story the incident tells:
/// <list type="bullet">
/// <item>the laptop taken in the car break-in, with its serial number and its owner;</item>
/// <item>the pickup truck taken from the storage lot, with its VIN and its owner;</item>
/// <item>the cash taken in the 7-Eleven robbery, stolen and then recovered from the suspect;</item>
/// <item>the marijuana seized in Haggard Park, with its NIBRS drug line;</item>
/// <item>the duffel bag from the burglary footage, kept as evidence.</item>
/// </list>
/// Everything goes through the same commands a user's entry does, so every rule applies. Runs once
/// per jurisdiction: when the index already has an item, it is left as it is, so a visitor's changes
/// are kept and a restart adds nothing twice.
/// </summary>
internal static class DemoProperty
{
    private sealed record Link(string Role, DateTime? On = null, ReportPropertyFactsInput? Facts = null);

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        try
        {
            if (await db.PropertyItems.IgnoreQueryFilters().AnyAsync(p => p.JurisdictionId == jurisdictionId))
                return;

            var sender = sp.GetRequiredService<ISender>();
            // Databases seeded before 1.10 have no property roles or value sources yet (idempotent).
            foreach (var type in new[] { PicklistTypes.PropertyInvolvementRole, PicklistTypes.PropertyValueSource,
                         PicklistTypes.DrugType, PicklistTypes.DrugMeasurement })
                await sender.Send(new SeedDefaultPicklistItemsCommand(type));

            var seeding = new Seeding(sender, db);
            await seeding.RunAsync(logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded property.");
        }
    }

    private sealed class Seeding(ISender sender, AppDbContext db)
    {
        public async Task RunAsync(ILogger logger)
        {
            await TryAsync(logger, "26-004583", "the laptop", async incident =>
            {
                var laptop = await CreateAsync(new PropertyItemDetails
                {
                    PropertyDescriptionCode = "07",
                    Make = "Dell",
                    Model = "Latitude 5440",
                    SerialNumberState = PropertySerialStates.Known,
                    SerialNumber = "7HXQ2T3",
                    Color = "BLK",
                    Description = "Black 14-inch laptop in a black nylon laptop bag."
                });
                await LinkAsync(incident, laptop, new Link("7", Facts: new()
                {
                    Value = 900, ValueSourceId = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId), OwnerNameId = await NameAsync("Alvarez", "Sofia"),
                    Remarks = "Serial number from the purchase receipt."
                }));
            });

            await TryAsync(logger, "26-004595", "the pickup truck", async incident =>
            {
                var truck = await CreateAsync(new PropertyItemDetails
                {
                    PropertyDescriptionCode = "03",
                    Make = "Ford",
                    Model = "F-150",
                    SerialNumberState = PropertySerialStates.Known,
                    SerialNumber = "1FTEW1E50KFA12345",
                    Color = "WHI",
                    Description = "2019 Ford F-150 XLT crew cab, white."
                });
                await LinkAsync(incident, truck, new Link("7", Facts: new()
                {
                    Quantity = 1, Value = 31500, ValueSourceId = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId), OwnerNameId = await NameAsync("Kim", "Jason")
                }));
            });

            await TryAsync(logger, "26-004588", "the robbery cash", async incident =>
            {
                var cash = await CreateAsync(new PropertyItemDetails
                {
                    PropertyDescriptionCode = "20",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Cash from the register."
                });
                // Recovered the same day, from the suspect detained two blocks away.
                var recoveredOn = await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None)
                    ?? DateTime.UtcNow.Date;
                await LinkAsync(incident, cash, new Link("7", Facts: new()
                {
                    Value = 180, ValueSourceId = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId)
                }));
                await LinkAsync(incident, cash, new Link("5", recoveredOn, new()
                {
                    Value = 180, ValueSourceId = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Officer", incident.AgencyId), Remarks = "Recovered from the suspect's jacket."
                }));
            });

            await TryAsync(logger, "26-004102", "the seized marijuana", async incident =>
            {
                var drugs = await CreateAsync(new PropertyItemDetails
                {
                    PropertyDescriptionCode = "10",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Plastic bag of a green leafy substance."
                });
                var marijuana = await PicklistIdAsync(PicklistTypes.DrugType, "E", incident.AgencyId);
                var ounces = await PicklistIdAsync(PicklistTypes.DrugMeasurement, "OZ", incident.AgencyId);
                await LinkAsync(incident, drugs, new Link("6", Facts: new()
                {
                    DrugLines = [new ReportPropertyDrugLineInput(marijuana, 0.6m, ounces)],
                    Remarks = "Field weight. Tagged and submitted to the property room."
                }));
            });

            await TryAsync(logger, "26-004512", "the duffel bag", async incident =>
            {
                var bag = await CreateAsync(new PropertyItemDetails
                {
                    PropertyDescriptionCode = "25",
                    SerialNumberState = PropertySerialStates.None,
                    Color = "BLK",
                    Description = "Black duffel bag matching the one in the store footage."
                });
                await LinkAsync(incident, bag, new Link("EVIDENCE", Facts: new()
                {
                    Remarks = "Seized when the burglary warrant was served."
                }));
            });
        }

        private async Task TryAsync(ILogger logger, string incidentNum, string what, Func<Incident, Task> seed)
        {
            try
            {
                var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(i => i.IncidentNum == incidentNum);
                if (incident is null || incident.IsDeleted || incident.Status == RecordStatus.Voided)
                    return;
                await seed(incident);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add {What} to incident {IncidentNum}.", what, incidentNum);
            }
        }

        private async Task<Guid> CreateAsync(PropertyItemDetails details) =>
            (await sender.Send(new CreatePropertyItemCommand(details))).Id;

        private async Task LinkAsync(Incident incident, Guid itemId, Link link) =>
            await sender.Send(new LinkPropertyInvolvementCommand(
                InvolvementOwnerTypes.Incident, incident.Id, itemId,
                await PicklistIdAsync(PicklistTypes.PropertyInvolvementRole, link.Role, incident.AgencyId),
                link.On, link.Facts));

        private async Task<Guid> PicklistIdAsync(string type, string value, Guid agencyId) =>
            await db.PicklistItems.AsNoTracking()
                .Where(p => p.PicklistType == type && p.Value == value && p.IsActive && p.AgencyId == agencyId)
                .Select(p => p.Id)
                .FirstAsync();

        private async Task<Guid?> NameAsync(string last, string first) =>
            await db.Names.AsNoTracking()
                .Where(n => n.MergedIntoNameId == null)
                .Where(n => n.LastOrBusinessName == last.ToUpper() || n.LastOrBusinessName == last)
                .Where(n => n.FirstName == first.ToUpper() || n.FirstName == first)
                .Select(n => (Guid?)n.Id)
                .FirstOrDefaultAsync();
    }
}

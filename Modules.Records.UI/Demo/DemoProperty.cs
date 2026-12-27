using Modules.Records.Application.PropertyItems;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Property on the seeded incidents (roadmap 1.10), so the property index and the incident's
/// property list have something to show, each item from the story the incident tells:
/// <list type="bullet">
/// <item>the laptop taken in the car break-in, with its serial number and its owner;</item>
/// <item>the pickup truck taken from the storage lot, its VIN on the vehicle record it names, and its owner;</item>
/// <item>the cash taken in the Redbud Corner Store robbery, stolen and then recovered from the suspect;</item>
/// <item>the marijuana seized in Lantern Hill Park, with its NIBRS drug line;</item>
/// <item>the duffel bag from the burglary footage, kept as evidence;</item>
/// <item>the walls painted with graffiti, on the report that waits for a visitor's review;</item>
/// <item>the ring of keys found in the hallway and the expired pepper spray, both handed over at the welfare check, for the property room's
/// return and destruction (<see cref="DemoEvidence"/>).</item>
/// </list>
/// Everything goes through the same commands a user's entry does, so every rule applies. Runs once
/// per jurisdiction: when the index already has an item, it is left as it is, so a visitor's changes
/// are kept and a restart adds nothing twice.
/// <para>
/// With them, the property the NIBRS property rules need (roadmap 1.10N PR 4d), so every seeded Group A incident with a
/// property offense passes them: the cash and medication taken in the Cottonbell Pharmacy burglary, the shoplifted goods stolen and
/// recovered, and the glass pipe seized beside the marijuana. Like the rest, only while the index has no item yet, which
/// in practice is a fresh database, where the reports are still drafts: on one seeded with property before, the reports
/// are approved and would change only in an amendment, which the demo shows none of, so that database gains the
/// property at its next reset (the nightly deploy is followed by one).
/// </para>
/// </summary>
internal static class DemoProperty
{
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
            await seeding.RunNibrsPropertyAsync(logger);
            await seeding.RunHandedOverAsync(logger);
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
            // Each step looks up every picklist item and name it needs before it creates its item,
            // so a missing one leaves nothing half made.
            await TryAsync(logger, "26-004583", "the laptop", async incident =>
            {
                var stolen = await RoleAsync("7", incident);
                var owner = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId);
                var alvarez = await NameAsync("Alvarez", "Sofia");
                var laptop = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "07",
                    IsIdentifiable = true,
                    Make = "Dell",
                    Model = "Latitude 5440",
                    SerialNumberState = PropertySerialStates.Known,
                    SerialNumber = "7HXQ2T3",
                    Color = "BLK",
                    Description = "Black 14-inch laptop in a black nylon laptop bag."
                });
                await LinkAsync(incident, laptop, stolen, null, new()
                {
                    Value = 900, ValueSourceId = owner, OwnerNameId = alvarez,
                    Remarks = "Serial number from the purchase receipt."
                });
            });

            await TryAsync(logger, "26-004595", "the pickup truck", async incident =>
            {
                var stolen = await RoleAsync("7", incident);
                var owner = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId);
                var kim = await NameAsync("Kim", "Jason");
                // A pickup is a truck in NIBRS (37), not an automobile. Its VIN, make and model are on its vehicle record,
                // which the property item names (roadmap 1.9 D24): a stolen vehicle is recorded once.
                // Made after everything else the step needs is found, and reused when a step that failed later made it
                // already, so a retry leaves no second pickup in the vehicle index. Only the vehicle's own description:
                // the vehicle index's demo seed (1.9 PR 4) finds it by this VIN and adds its plate, owner and reports.
                const string pickupVin = "1FTEW1E56KFA12345";
                var pickup = await db.Vehicles.IgnoreQueryFilters().AsNoTracking()
                    .Where(v => v.JurisdictionId == incident.JurisdictionId && !v.IsDeleted && v.Vin == pickupVin)
                    .Select(v => (Guid?)v.Id)
                    .FirstOrDefaultAsync()
                    ?? (await sender.Send(new CreateVehicleCommand(new VehicleDetailsInput
                {
                    VinState = VehicleVinStates.Known,
                    Vin = pickupVin,
                    ModelYear = 2019,
                    MakeCode = "FORD",
                    Model = "F-150",
                    StyleCode = "PK",
                    PrimaryColorCode = "WHI"
                }))).Id;
                var truck = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "37",
                    IsIdentifiable = true,
                    SerialNumberState = PropertySerialStates.Unknown,
                    Description = "2019 Ford F-150 XLT crew cab pickup, white.",
                    VehicleId = pickup
                });
                await LinkAsync(incident, truck, stolen, null, new()
                {
                    Quantity = 1, Value = 31500, ValueSourceId = owner, OwnerNameId = kim
                });
            });

            await TryAsync(logger, "26-004588", "the robbery cash", async incident =>
            {
                var stolen = await RoleAsync("7", incident);
                var recovered = await RoleAsync("5", incident);
                var owner = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId);
                var officer = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Officer", incident.AgencyId);
                // Recovered the same day, from the suspect detained two blocks away.
                var recoveredOn = await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None)
                    ?? DateTime.UtcNow.Date;
                var cash = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "20",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Cash from the register."
                });
                await LinkAsync(incident, cash, stolen, null, new() { Value = 180, ValueSourceId = owner });
                await LinkAsync(incident, cash, recovered, recoveredOn, new()
                {
                    Value = 180, ValueSourceId = officer, Remarks = "Recovered from the suspect's jacket."
                });
            });

            await TryAsync(logger, "26-004102", "the seized marijuana", async incident =>
            {
                var seized = await RoleAsync("6", incident);
                var marijuana = await PicklistIdAsync(PicklistTypes.DrugType, "E", incident.AgencyId);
                var ounces = await PicklistIdAsync(PicklistTypes.DrugMeasurement, "OZ", incident.AgencyId);
                var drugs = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "10",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Plastic bag of a green leafy substance."
                });
                await LinkAsync(incident, drugs, seized, null, new()
                {
                    DrugLines = [new ReportPropertyDrugLineInput(marijuana, 0.6m, ounces)],
                    Remarks = "Field weight. Tagged and submitted to the property room."
                });
            });

            await TryAsync(logger, "26-004512", "the duffel bag", async incident =>
            {
                var evidence = await RoleAsync("EVIDENCE", incident);
                var bag = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "25",
                    IsIdentifiable = true,
                    SerialNumberState = PropertySerialStates.None,
                    Color = "BLK",
                    Description = "Black duffel bag."
                });
                // What the bag has to do with the burglary is this report's fact, not the item's (D16).
                await LinkAsync(incident, bag, evidence, null, new()
                {
                    Remarks = "Matches the bag in the store footage. Seized when the burglary warrant was served."
                });
            });
        }

        /// <summary>What the resident handed over at the welfare check (roadmap 1.11 PR 5b-2): no crime's, so NIBRS takes neither.</summary>
        public async Task RunHandedOverAsync(ILogger logger)
        {
            await TryAsync(logger, "26-004298", "the found keys", async incident =>
            {
                var found = await RoleAsync("FOUND", incident);
                var brooks = await NameAsync("Brooks", "Hannah");
                var keys = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "77",
                    IsIdentifiable = true,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Ring of four house keys with a name tag."
                });
                await LinkAsync(incident, keys, found, null, new()
                {
                    OwnerNameId = brooks, Remarks = "Found in the hallway by the resident. The name on the tag is the owner's."
                });
            });

            await TryAsync(logger, "26-004298", "the pepper spray", async incident =>
            {
                var kept = await RoleAsync("SAFEKEEPING", incident);
                var whitaker = await NameAsync("Whitaker", "Eleanor");
                var spray = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "77",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Expired canister of pepper spray."
                });
                await LinkAsync(incident, spray, kept, null, new()
                {
                    OwnerNameId = whitaker, Remarks = "The owner gave it up to be destroyed."
                });

            // Not handed over, but last too, so the items before it keep their numbers: what the graffiti was painted on.
            await TryAsync(logger, "26-004590", "the painted walls", async incident =>
            {
                var damaged = await RoleAsync("4", incident);
                var owner = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId);
                var walls = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "33",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Restroom building, north and east walls."
                });
                await LinkAsync(incident, walls, damaged, null, new()
                {
                    Value = 350, ValueSourceId = owner, Remarks = "The parks department's estimate of the cleanup."
                });
            });
            });
        }

        /// <summary>The property the NIBRS property rules need (roadmap 1.10N PR 4d), each item from the narrative.</summary>
        public async Task RunNibrsPropertyAsync(ILogger logger)
        {
            await TryAsync(logger, "26-004512", "the burglary's stolen property", async incident =>
            {
                var stolen = await RoleAsync("7", incident);
                var owner = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId);
                var cash = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "20",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Cash from the register drawer."
                });
                // Over-the-counter drugs are 10 Drugs/Narcotics (DE 15 guidance); stolen, not seized, so no drug line.
                var boxes = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "10",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Boxes of over-the-counter medication from the shelves."
                });
                await LinkAsync(incident, cash, stolen, null, new()
                {
                    Value = 240, ValueSourceId = owner, Remarks = "The manager's count of the drawer at closing."
                });
                await LinkAsync(incident, boxes, stolen, null, new()
                {
                    Value = 150, ValueSourceId = owner, Remarks = "The store's cost, from its shelf inventory."
                });
            });

            await TryAsync(logger, "26-004571", "the shoplifted goods", async incident =>
            {
                var stolen = await RoleAsync("7", incident);
                var recovered = await RoleAsync("5", incident);
                var owner = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Owner", incident.AgencyId);
                var officer = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Officer", incident.AgencyId);
                // Recovered undamaged the same day, by loss prevention.
                var recoveredOn = await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None)
                    ?? DateTime.UtcNow.Date;
                // Cosmetics are grooming products (08 Consumable Goods); a phone case has no more specific value than
                // 19 Merchandise (DE 15 guidance). Valued at the store's cost, not the $64.18 retail price: goods taken
                // from a retailer are worth what they cost the merchant (FBI valuation guideline 7), in whole dollars.
                foreach (var (code, description, quantity, value) in new[] { ("08", "Two cosmetics items.", 2, 20L), ("19", "Phone case.", 1, 12L) })
                {
                    var item = await CreateAsync(new PropertyItemDetailsInput
                    {
                        PropertyDescriptionCode = code,
                        IsIdentifiable = false,
                        SerialNumberState = PropertySerialStates.None,
                        Description = description
                    });
                    await LinkAsync(incident, item, stolen, null, new()
                    {
                        Quantity = quantity, Value = value, ValueSourceId = owner, Remarks = "The store's cost; $64.18 at retail."
                    });
                    await LinkAsync(incident, item, recovered, recoveredOn, new()
                    {
                        Quantity = quantity, Value = value, ValueSourceId = officer,
                        Remarks = "Recovered undamaged from the subject's purse by loss prevention."
                    });
                }
            });

            await TryAsync(logger, "26-004102", "the seized pipe", async incident =>
            {
                var seized = await RoleAsync("6", incident);
                var officer = await PicklistIdAsync(PicklistTypes.PropertyValueSource, "Officer", incident.AgencyId);
                var item = await CreateAsync(new PropertyItemDetailsInput
                {
                    PropertyDescriptionCode = "11",
                    IsIdentifiable = false,
                    SerialNumberState = PropertySerialStates.None,
                    Description = "Glass pipe."
                });
                // Seized equipment carries a value (error 301), unlike the drugs themselves in a drug case: $1, the value NIBRS
                // takes for one not known (DE 16), which the FBI's data quality check 1318 then flags on the accepted report
                // (the demo's first submission, DemoNibrsSubmissions).
                await LinkAsync(incident, item, seized, null, new()
                {
                    Value = 1, ValueSourceId = officer, Remarks = "Found with the marijuana. Value not known. Tagged and submitted to the property room."
                });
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

        private async Task<Guid> CreateAsync(PropertyItemDetailsInput details) =>
            (await sender.Send(new CreatePropertyItemCommand(details))).Id;

        private Task<Guid> RoleAsync(string value, Incident incident) =>
            PicklistIdAsync(PicklistTypes.PropertyInvolvementRole, value, incident.AgencyId);

        private async Task LinkAsync(Incident incident, Guid itemId, Guid roleId, DateTime? on, ReportPropertyFactsInput facts) =>
            await sender.Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident.Id, itemId, roleId, on, facts));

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
                .OrderBy(n => n.RecordNumber) // the seeded person, not a visitor's later namesake
                .Select(n => (Guid?)n.Id)
                .FirstOrDefaultAsync();
    }
}

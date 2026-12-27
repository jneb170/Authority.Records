using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The vehicle index's demo data (roadmap 1.9, spec "Data"), each vehicle from the story its incident tells:
/// <list type="bullet">
/// <item>the stolen pickup <see cref="DemoProperty"/> made, with its plate, its registered owner and a Stolen status;</item>
/// <item>the two cars in the collision at 15th St and K Ave, each with its driver and damage, one of them with a plate
/// that changed (the old one ended, the new one current and seen on the report);</item>
/// <item>the Honda Civic broken into at Alder Flats Apartments, the victim vehicle;</item>
/// <item>the car towed from Lantern Hill Park after its driver's arrest, with its registered owner and a Towed status.</item>
/// </list>
/// The demo agency gets the NIEM vehicle make, style and plate type tables loaded (the colours have defaults), as an agency
/// would load them from the picklist page. Everything goes through the same commands a user's entry does, so every rule
/// applies. Runs once per jurisdiction: when a report already has a vehicle, nothing is added, so a visitor's changes are
/// kept and a restart adds nothing twice. Run beside the property, while the seeded reports are still drafts.
/// </summary>
internal static class DemoVehicles
{
    private const string PickupVin = "1FTEW1E56KFA12345";

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        try
        {
            if (await db.VehicleInvolvements.IgnoreQueryFilters().AnyAsync(v => v.JurisdictionId == jurisdictionId))
                return;

            var sender = sp.GetRequiredService<ISender>();
            // Databases seeded before 1.9 have none of these lists yet (idempotent).
            foreach (var type in new[] { PicklistTypes.VehicleInvolvementRole, PicklistTypes.VehicleStatus, PicklistTypes.VehiclePersonRole })
                await sender.Send(new SeedDefaultPicklistItemsCommand(type));
            foreach (var type in new[] { PicklistTypes.VehicleMake, PicklistTypes.VehicleStyle, PicklistTypes.PlateType })
            {
                try
                {
                    await sender.Send(new ImportNcicCodeTableCommand(type));
                }
                catch (Exception ex)
                {
                    // The embedded NIEM table stands in for one the agency has not loaded (D3), so the vehicles still go in.
                    logger.LogWarning(ex, "Demo dataset: could not load the NCIC {Type} table.", type);
                }
            }

            await new Seeding(sender, db).RunAsync(logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded vehicles.");
        }
    }

    private sealed class Seeding(ISender sender, AppDbContext db)
    {
        public async Task RunAsync(ILogger logger)
        {
            await TryAsync(logger, "26-004595", "the stolen pickup's plate, owner and status", async incident =>
            {
                var pickup = await db.Vehicles.AsNoTracking().Include(v => v.Plates)
                    .FirstOrDefaultAsync(v => v.JurisdictionId == incident.JurisdictionId && v.Vin == PickupVin);
                if (pickup is null || pickup.Plates.Count > 0)
                    return;
                var kim = await NameAsync("Kim", "Jason");
                var stolen = await PicklistIdAsync(PicklistTypes.VehicleStatus, "Stolen", incident.AgencyId);
                await sender.Send(new RecordVehiclePlateCommand(pickup.Id, Plate("BXR4518", new DateTime(2019, 6, 14))));
                if (kim is { } owner)
                    await sender.Send(new LinkVehiclePersonCommand(pickup.Id, owner, VehiclePersonRoles.RegisteredOwner,
                        VehiclePersonBases.Registration, new DateTime(2019, 6, 14)));
                // The theft is the report's property entry (D24); the status is the agency's own history of the truck.
                await sender.Send(new RecordVehicleStatusCommand(pickup.Id, stolen, await IncidentDateAsync(incident),
                    InvolvementOwnerTypes.Incident, incident.Id, "Entered in NCIC as stolen."));
            });

            await TryAsync(logger, "26-004377", "the two cars in the collision", async incident =>
            {
                var crash = await RoleAsync("CrashInvolved", incident);
                var nguyen = await NameAsync("Nguyen", "Daniel");
                var brooks = await NameAsync("Brooks", "Hannah");
                var on = await IncidentDateAsync(incident);

                // Vehicle 1: its plate changed last year, so the vehicle has an ended plate and the one seen on the report.
                var camry = await CreateAsync(new VehicleDetailsInput
                {
                    ModelYear = 2016, MakeCode = "TOYT", Model = "Camry", StyleCode = "4D",
                    PrimaryColorCode = "SIL", VehicleTypeCode = "Automobile"
                }, Plate("GHT7731", new DateTime(2016, 3, 2)));
                var oldPlate = (await db.VehiclePlates.AsNoTracking().FirstAsync(p => p.VehicleId == camry)).Id;
                await sender.Send(new EndVehiclePlateCommand(camry, oldPlate, new DateTime(2025, 6, 30)));
                await sender.Send(new RecordVehiclePlateCommand(camry, Plate("KPX2290", new DateTime(2025, 7, 1))));
                await OwnedByAsync(camry, nguyen, new DateTime(2016, 3, 2));
                await LinkAsync(incident, camry, crash, on, new ReportVehicleFactsInput
                {
                    DriverNameId = nguyen, OwnerNameId = nguyen,
                    Damage = "Front bumper scraped and pushed in on the passenger side."
                });

                // Vehicle 2: turning left, failed to yield.
                var accord = await CreateAsync(new VehicleDetailsInput
                {
                    ModelYear = 2012, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
                    PrimaryColorCode = "BLU", VehicleTypeCode = "Automobile"
                }, Plate("DRW5518", new DateTime(2022, 9, 20)));
                await OwnedByAsync(accord, brooks, new DateTime(2022, 9, 20));
                await LinkAsync(incident, accord, crash, on, new ReportVehicleFactsInput
                {
                    DriverNameId = brooks, OwnerNameId = brooks,
                    Damage = "Front passenger door dented.",
                    Remarks = "Driver could not show proof of financial responsibility; cited."
                });
            });

            await TryAsync(logger, "26-004583", "the car broken into", async incident =>
            {
                var victim = await RoleAsync("VictimVehicle", incident);
                var alvarez = await NameAsync("Alvarez", "Sofia");
                var civic = await CreateAsync(new VehicleDetailsInput
                {
                    ModelYear = 2017, MakeCode = "HOND", Model = "Civic", StyleCode = "4D",
                    PrimaryColorCode = "GRY", VehicleTypeCode = "Automobile"
                }, Plate("JVB3307", new DateTime(2020, 2, 11)));
                await OwnedByAsync(civic, alvarez, new DateTime(2020, 2, 11));
                await LinkAsync(incident, civic, victim, await IncidentDateAsync(incident), new ReportVehicleFactsInput
                {
                    OwnerNameId = alvarez,
                    Damage = "Front passenger window broken out."
                });
            });

            await TryAsync(logger, "26-004102", "the car towed from the park", async incident =>
            {
                var towed = await RoleAsync("Towed", incident);
                var towedStatus = await PicklistIdAsync(PicklistTypes.VehicleStatus, "Towed", incident.AgencyId);
                var simmons = await NameAsync("Simmons", "Tyler");
                var on = await IncidentDateAsync(incident);
                var impala = await CreateAsync(new VehicleDetailsInput
                {
                    ModelYear = 2009, MakeCode = "CHEV", Model = "Impala", StyleCode = "4D",
                    PrimaryColorCode = "BLK", VehicleTypeCode = "Automobile"
                }, Plate("FTR6604", new DateTime(2021, 11, 5)));
                await OwnedByAsync(impala, simmons, new DateTime(2021, 11, 5));
                await LinkAsync(incident, impala, towed, on, new ReportVehicleFactsInput
                {
                    DriverNameId = simmons, OwnerNameId = simmons,
                    Remarks = "Towed after the driver's arrest; the inventory is on the tow sheet."
                });
                await sender.Send(new RecordVehicleStatusCommand(impala, towedStatus, on,
                    InvolvementOwnerTypes.Incident, incident.Id, "Towed to the city lot."));
            });
        }

        private async Task TryAsync(ILogger logger, string incidentNum, string what, Func<Incident, Task> seed)
        {
            try
            {
                var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(i => i.IncidentNum == incidentNum);
                // A report waiting for review or approved refuses a new vehicle (the review freeze), as on a database seeded
                // before 1.9: the vehicles are not created either, so a restart does not add them again each time.
                if (incident is null || incident.IsDeleted || incident.Status == RecordStatus.Voided
                    || incident.ReviewStatus is ReviewStatuses.Pending or ReviewStatuses.Approved)
                    return;
                await seed(incident);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add {What} to incident {IncidentNum}.", what, incidentNum);
            }
        }

        private static VehiclePlateInput Plate(string number, DateTime from) =>
            new(number, "TX", StateUnknown: false, ExpiryYear: DateTime.UtcNow.Year + 1, IsNonExpiring: false, PlateTypeCode: "PC",
                FromDate: from, ToDate: null, SourceOwnerType: null, SourceOwnerId: null);

        private async Task<Guid> CreateAsync(VehicleDetailsInput details, VehiclePlateInput plate) =>
            (await sender.Send(new CreateVehicleCommand(details, plate))).Id;

        private async Task OwnedByAsync(Guid vehicleId, Guid? nameId, DateTime from)
        {
            if (nameId is { } owner)
                await sender.Send(new LinkVehiclePersonCommand(vehicleId, owner, VehiclePersonRoles.RegisteredOwner,
                    VehiclePersonBases.Registration, from));
        }

        private async Task LinkAsync(Incident incident, Guid vehicleId, Guid roleId, DateTime? on, ReportVehicleFactsInput facts) =>
            await sender.Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incident.Id, vehicleId, roleId, on, facts));

        private async Task<DateTime> IncidentDateAsync(Incident incident) =>
            await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None) ?? DateTime.UtcNow.Date;

        private Task<Guid> RoleAsync(string value, Incident incident) =>
            PicklistIdAsync(PicklistTypes.VehicleInvolvementRole, value, incident.AgencyId);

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

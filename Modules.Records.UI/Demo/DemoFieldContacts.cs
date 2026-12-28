using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Field contacts of the demo's patrol officers (roadmap 1.17, PR 4b), one of each case a reader meets, dated from the seeding
/// day:
/// <list type="bullet">
/// <item>a consensual encounter with a person of the name index;</item>
/// <item>a detention of two people with a frisk, waiting for a supervisor's review;</item>
/// <item>a contact with a juvenile nobody identified, which the estimated age restricts;</item>
/// <item>the motor vehicle stop the seeded stop sign citation was written on, linked to it, with its stop data;</item>
/// <item>two encounters of more than three years ago, past the default retention period (PR 6a): one expired, on the retention queue alone,
/// and one the records clerk keeps on hold.</item>
/// </list>
/// Each is submitted by its reporting officer, so a supervisor who signs in can review the one that waits. Built with the domain
/// factory and the aggregate's methods, as the warrants are, so the seed runs also where the module is switched off
/// (<c>Demo:DisabledModules</c>). Everyone in them is synthetic. Runs once per agency.
/// </summary>
internal static class DemoFieldContacts
{
    private static readonly string[] ActionsNeedingBasis =
        [FieldContactActions.Frisk, FieldContactActions.SearchPerson, FieldContactActions.SearchVehicle];

    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The permission the demo agency's Supervisor role gains, so that a visitor can try the retention queue, holds and a proposal to
    /// dispose of an expired contact (roadmap 1.17 PR 8b). Given with the seeded contacts alone, so an administrator's later change to
    /// the role is kept. A visitor confirms no disposal: that would remove a contact for everybody else who tries the demo.
    /// </summary>
    internal static readonly string[] SupervisorGains = [Permissions.FieldContactManage];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await db.FieldContacts.IgnoreQueryFilters().AnyAsync(c => c.AgencyId == agencyId))
                return;
            await DemoRelease.GrantSupervisorAsync(sp, db, jurisdictionId, agencyId, SupervisorGains);

            var sender = sp.GetRequiredService<ISender>();
            foreach (var type in new[] { PicklistTypes.FieldContactReason, PicklistTypes.FieldContactPersonRole, PicklistTypes.FieldContactAction })
                await sender.Send(new SeedDefaultPicklistItemsCommand(type));

            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var officers = await DemoOfficers.FindAsync(users);
            var clerk = Guid.TryParse((await users.FindByEmailAsync(DemoRelease.Clerk.Email))?.Id, out var id) ? id : (Guid?)null;
            await new Seeding(db, jurisdictionId, agencyId, officers, clerk).RunAsync(logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded field contacts.");
        }
    }

    private sealed class Seeding(AppDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyDictionary<string, Guid> officers, Guid? clerkId)
    {
        private static readonly TimeZoneInfo Zone = AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId);

        public async Task RunAsync(ILogger logger)
        {
            await TryAsync(logger, "the consensual encounter", DemoOfficers.Ramirez, async officerId => new FieldContactDetails
            {
                Kind = FieldContactKind.Consensual,
                ReasonId = await PicklistAsync(PicklistTypes.FieldContactReason, "SuspiciousPerson"),
                ContactedAt = DaysAgo(3, 21, 10),
                LocationId = await PlaceAsync("Cedar Elm Library"),
                LocationDetail = "Bench by the north entrance",
                Narrative = "Library security asked for a check of a person sitting outside after closing. She said she was waiting for a ride, " +
                            "gave her name and was free to leave throughout. Her ride arrived at 2125 hrs.",
                Persons = [await PersonAsync(FieldContactPersonRole.Contacted, "Patel", "Priya", officerId, "Dark green jacket, blue jeans, gray backpack")],
                Actions = [await ActionAsync("Released")],
            });
            await TryAsync(logger, "the detention", DemoOfficers.Chen, async officerId => new FieldContactDetails
            {
                Kind = FieldContactKind.Detention,
                ReasonId = await PicklistAsync(PicklistTypes.FieldContactReason, "FollowUpToCall"),
                ContactedAt = DaysAgo(2, 23, 40),
                EndedAtUtc = DaysAgo(2, 23, 58).Utc,
                LocationId = await PlaceAsync("Redbud Corner Store"),
                LocationDetail = "East side of the building, by the air pump",
                LegalBasis = "The clerk reported two men looking into parked cars and trying door handles. Both matched the descriptions given and " +
                             "walked away quickly as I pulled in.",
                Narrative = "Both men were identified or described below, and the cars on the lot were checked with the clerk: none had been entered. " +
                            "Released at the scene.",
                Persons =
                [
                    await PersonAsync(FieldContactPersonRole.Contacted, "Reyes", "Anthony", officerId, "Black hooded sweatshirt, tan work pants"),
                    new FieldContactPersonInput
                    {
                        Role = FieldContactPersonRole.Companion,
                        EstimatedAgeLow = 25,
                        EstimatedAgeHigh = 30,
                        DescriptionAtTime = "Male, about 5'10\", red ball cap, white T-shirt.",
                    },
                ],
                Actions =
                [
                    await ActionAsync(FieldContactActions.Frisk, "Reyes had a heavy, bulging object in the front pocket of his sweatshirt and kept his hand over it. It was a flashlight."),
                    await ActionAsync("Released"),
                ],
            });
            await TryAsync(logger, "the contact with a juvenile", DemoOfficers.Ramirez, async _ => new FieldContactDetails
            {
                Kind = FieldContactKind.Consensual,
                ReasonId = await PicklistAsync(PicklistTypes.FieldContactReason, "CommunityContact"),
                ContactedAt = DaysAgo(4, 22, 20),
                LocationId = await PlaceAsync("Lantern Hill Park"),
                LocationDetail = "Pavilion",
                Narrative = "A teenager was sitting alone at the pavilion after posted hours. He said his brother was on the way. " +
                            "I waited with him until the brother arrived.",
                Persons =
                [
                    new FieldContactPersonInput
                    {
                        Role = FieldContactPersonRole.Contacted,
                        EstimatedAgeLow = 14,
                        EstimatedAgeHigh = 15,
                        DescriptionAtTime = "Male, slim, gray school sweatshirt, black shorts",
                    },
                ],
                Actions = [await ActionAsync("Released")],
            });
            await TryAsync(logger, "the motor vehicle stop", DemoOfficers.Chen, StopAsync, StopCitationAsync);
            await TryAsync(logger, "the expired encounter", DemoOfficers.Chen, _ => OldEncounterAsync(1160,
                "A man was photographing the pavilion after dark. He said he was a student working on a class project and went on his way.",
                "Male, about 6'0\", navy windbreaker, camera on a tripod"));
            await TryAsync(logger, "the encounter on hold", DemoOfficers.Ramirez, _ => OldEncounterAsync(1200,
                "A woman was walking between parked cars with a flashlight. She said she had dropped her keys, and found them while I was there.",
                "Female, short gray hair, red raincoat"), hold: "The parked car burglaries of that month are being looked at again. Ask investigations before this goes.");
        }

        /// <summary>A consensual encounter longer ago than contacts are kept for by default, with somebody nobody identified.</summary>
        private async Task<FieldContactDetails> OldEncounterAsync(int daysAgo, string narrative, string description) => new()
        {
            Kind = FieldContactKind.Consensual,
            ReasonId = await PicklistAsync(PicklistTypes.FieldContactReason, "SuspiciousPerson"),
            ContactedAt = DaysAgo(daysAgo, 21, 35),
            LocationId = await PlaceAsync("Lantern Hill Park"),
            Narrative = narrative,
            Persons =
            [
                new FieldContactPersonInput
                {
                    Role = FieldContactPersonRole.Contacted, EstimatedAgeLow = 30, EstimatedAgeHigh = 40, DescriptionAtTime = description,
                },
            ],
            Actions = [await ActionAsync("Released")],
        };

        /// <summary>The stop the seeded stop sign citation was written on: its time and place, its defendant driving.</summary>
        private async Task<FieldContactDetails> StopAsync(Guid officerId)
        {
            var citation = await StopCitationAsync();
            return new FieldContactDetails
            {
                Kind = FieldContactKind.MotorVehicleStop,
                ContactedAt = AgencyLocalTime.FromUtc(citation.IssuedAtUtc!.Value.AddMinutes(-15), Zone),
                EndedAtUtc = citation.IssuedAtUtc.Value.AddMinutes(5),
                LocationId = citation.LocationId!.Value,
                Narrative = "The driver went through the stop sign without slowing. See the linked citation.",
                Persons = [(await PersonAsync(FieldContactPersonRole.Driver, "Morales", "Luis", officerId, "Gray polo shirt")) with { VehicleNumber = 1 }],
                Vehicles = [new FieldContactVehicleInput { Description = "Silver four-door sedan, dent in the left rear door" }],
                Actions = [await ActionAsync("Citation")],
            };
        }

        /// <summary>That stop's data, in Texas's codes: the demo agency's state asks for it (roadmap 1.17 PR 5).</summary>
        private static readonly FieldContactStopData StopData = new()
        {
            PlaceKind = "CityStreet",
            RaceOrEthnicityKnownBefore = false,
            RaceOrEthnicity = "HispanicOrLatino",
            RaceOrEthnicitySource = "Stated",
            Gender = "Male",
            Reason = "MovingTrafficViolation",
            Searched = false,
            Result = "Citation",
            ForceUsed = false,
        };

        private async Task<Citation> StopCitationAsync()
        {
            var driver = await NameAsync("Morales", "Luis");
            return await db.Citations.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && c.DefendantNameId == driver.Id && c.IssuedAtUtc != null && c.LocationId != null)
                .OrderBy(c => c.RecordNumber)
                .FirstAsync();
        }

        /// <summary>
        /// Enters, links and submits one contact as its officer would, and names them its reporting officer. With <paramref name="hold"/>, why,
        /// the records clerk keeps it for another ninety days.
        /// </summary>
        private async Task TryAsync(ILogger logger, string what, DemoOfficers.Officer officer, Func<Guid, Task<FieldContactDetails>> build,
            Func<Task<Citation>>? citation = null, string? hold = null)
        {
            try
            {
                if (!officers.TryGetValue(officer.Key, out var officerId))
                    throw new InvalidOperationException($"The demo officer {officer.Key} has no account.");
                var context = new UserModificationContext(officerId);
                var contact = new FieldContactFactory().Create(jurisdictionId, agencyId, await build(officerId), officerId);
                contact.AcquireLock(context, LockTimeout);
                var rules = new FieldContactSubmitRules([FieldContactKind.Detention, FieldContactKind.MotorVehicleStop], await ActionsNeedingBasisAsync())
                {
                    StopCodes = StateProfile.Texas.StopDataCodes,
                };
                if (citation is not null)
                {
                    contact.AddLink(InvolvementOwnerTypes.Citation, (await citation()).Id, reason: null, context);
                    contact.RecordStopData(StopData, rules, reason: null, context);
                }
                contact.Submit(rules, context);
                contact.ReleaseLock(context);

                db.FieldContacts.Add(contact);
                db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(contact), OfficerOfRecordRoles.Reporting, officerId,
                    $"{officer.FirstName} {officer.LastName}", officer.Badge, position: 0, officerId, DateTime.UtcNow));
                if (hold is not null)
                {
                    var today = DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(DateTime.UtcNow, Zone));
                    db.FieldContactHolds.Add(contact.PlaceHold(hold, today.AddDays(90), today,
                        new UserModificationContext(clerkId ?? throw new InvalidOperationException("The demo records clerk has no account."))));
                }
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                logger.LogWarning(ex, "Demo dataset: could not add {FieldContact}.", what);
            }
        }

        private static AgencyLocalTime DaysAgo(int days, int hour, int minute) => AgencyLocalTime.FromLocal(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone).Date.AddDays(-days).AddHours(hour).AddMinutes(minute), Zone);

        private async Task<FieldContactPersonInput> PersonAsync(
            FieldContactPersonRole role, string last, string first, Guid officerId, string description)
        {
            var name = await NameAsync(last, first);
            var address = name.PrimaryLocationId is { } home
                ? await db.Locations.AsNoTracking().Where(l => l.Id == home).Select(l => l.Address).FirstOrDefaultAsync()
                : null;
            return new FieldContactPersonInput
            {
                Role = role,
                NameId = name.Id,
                Snapshot = ReportPersonSnapshot.Of(name, address, officerId),
                DescriptionAtTime = description,
            };
        }

        private async Task<Name> NameAsync(string last, string first) =>
            await db.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
                .Where(n => n.LastOrBusinessName == last.ToUpper() || n.LastOrBusinessName == last)
                .Where(n => n.FirstName == first.ToUpper() || n.FirstName == first)
                .OrderBy(n => n.RecordNumber) // the seeded person, not a visitor's later namesake
                .FirstOrDefaultAsync()
            ?? throw new InvalidOperationException($"The seeded name {last}, {first} is missing.");

        private async Task<Guid> PlaceAsync(string placeName)
        {
            var names = DemoPlaces.NamesOf(placeName);
            return await db.Locations.AsNoTracking()
                .Where(l => l.JurisdictionId == jurisdictionId && names.Contains(l.CommonPlaceName!))
                .OrderBy(l => l.RecordNumber)
                .Select(l => l.Id)
                .FirstAsync();
        }

        private async Task<FieldContactActionInput> ActionAsync(string value, string? basis = null) =>
            new(await PicklistAsync(PicklistTypes.FieldContactAction, value), basis);

        private async Task<HashSet<Guid>> ActionsNeedingBasisAsync() =>
            [.. await db.PicklistItems.AsNoTracking()
                .Where(p => p.PicklistType == PicklistTypes.FieldContactAction && p.AgencyId == agencyId && ActionsNeedingBasis.Contains(p.Value))
                .Select(p => p.Id)
                .ToListAsync()];

        private async Task<Guid> PicklistAsync(string type, string value) =>
            await db.PicklistItems.AsNoTracking()
                .Where(p => p.PicklistType == type && p.Value == value && p.IsActive && p.AgencyId == agencyId)
                .Select(p => p.Id)
                .FirstAsync();
    }
}

using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// One family violence report (post-MVP item 7), so the demo shows the section with something still to do: a spouse grabbed by the neck the
/// evening before the seeding, the officer's answers filled in but for the written notice, and the marks not yet photographed. It stays a
/// draft that cannot be submitted until the notice is answered. Its people are synthetic. Seeded after the weeks' records and the juvenile's
/// arrest, whose record numbers the demo's guides name. Runs once per agency.
/// </summary>
internal static class DemoFamilyViolence
{
    /// <summary>The CAD number that marks the report, so a later start finds it rather than making another.</summary>
    internal const string Cfs = "CFS-26-019377";

    private const string LastName = "Corbin";
    private const string VictimFirstName = "Lena";
    private const string SuspectFirstName = "Derek";

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (!await db.Incidents.IgnoreQueryFilters().AnyAsync(i => i.AgencyId == agencyId && i.CFSNum == Cfs))
                await ReportAsync(sp, db, jurisdictionId, agencyId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded family violence report.");
        }
        finally
        {
            // A half-written record must not be saved by a later step.
            db.ChangeTracker.Clear();
        }
    }

    private static async Task ReportAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        // Written by its reporting officer.
        await using var scope = await DemoOfficers.SignedInAsync(sp, DemoOfficers.Ramirez.Email);
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var zone = AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId);
        // 9:20 PM yesterday on the agency's clock, an hour no clock change skips or repeats.
        var occurredOn = TimeZoneInfo.ConvertTimeToUtc(
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date.AddDays(-1).AddHours(21).AddMinutes(20), zone);
        var details = new IncidentDetails
        {
            IncidentNum = string.Empty, // the agency's next number
            LocalNum = string.Empty,
            Description = "Family violence assault at Alder Flats Apartments: a resident reports that her husband grabbed her by the neck. He had left before officers arrived.",
            CFSNum = Cfs,
        };
        var recordNumber = await sender.Send(new CreateIncidentCommand(details, ReportedOn: occurredOn.AddMinutes(9)));
        var incident = await db.Incidents.AsNoTracking().Where(i => i.RecordNumber == recordNumber && i.AgencyId == agencyId)
            .Select(i => new { i.Id, i.IncidentNum, i.ContentVersion }).SingleAsync();

        var homes = DemoPlaces.NamesOf("Alder Flats Apartments");
        var home = await db.Locations.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId && homes.Contains(l.CommonPlaceName!))
            .OrderBy(l => l.RecordNumber).Select(l => (Guid?)l.Id).FirstOrDefaultAsync();
        var charge = await db.Charges.AsNoTracking()
            .Where(c => c.DpsListVersion != null && c.StatuteCode == "PC" && c.StatuteCitation == "22.01(b)(2)(B)")
            .OrderBy(c => c.OffenseName).Select(c => c.Id).Take(1).ToListAsync();
        // The time first: naming another user the reporting officer waits for a save that keeps it.
        details = details with { IncidentNum = incident.IncidentNum };
        await sender.Send(new SaveIncidentPageCommand(
            incident.Id, details,
            LocationId: home,
            OccurredOn: occurredOn,
            ChargeIdsToAdd: charge,
            ExpectedVersion: incident.ContentVersion));
        var officers = await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>());
        if (DemoOfficers.Choices(officers, (OfficerOfRecordRoles.Reporting, DemoOfficers.Ramirez.Key)) is { } reporting)
            await sender.Send(new SaveIncidentPageCommand(
                incident.Id, details,
                LocationId: home,
                OccurredOn: occurredOn,
                ExpectedVersion: await db.Incidents.AsNoTracking().Where(i => i.Id == incident.Id).Select(i => i.ContentVersion).SingleAsync(),
                Officers: reporting));

        await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Initial report",
            $"I (Ofc. J. Ramirez #214) was sent to Alder Flats Apartments for a disturbance. {VictimFirstName} {LastName} met me at the door. She said that her " +
            $"husband, {SuspectFirstName} {LastName}, came home angry, pushed her against the kitchen wall and held her by the neck with one hand for " +
            "several seconds. She said she could not breathe while he did. I saw red marks on both sides of her neck. She refused medical care.\n\n" +
            $"Their son, 6, was in the next room and heard it. {SuspectFirstName} {LastName} left on foot before I arrived and was not found in the area. " +
            $"{VictimFirstName} {LastName} said that he had pushed her once before, last spring, and that she did not report it.",
            KindId: await DemoNarrativeKinds.ForAsync(db, NarrativeOwnerTypes.Incident, incident.Id)));

        var victimName = await DemoRelease.NameAsync(sender, db, jurisdictionId, agencyId, LastName, VictimFirstName, "Joy", "F", new DateTime(1991, 2, 8), null);
        var suspectName = await DemoRelease.NameAsync(sender, db, jurisdictionId, agencyId, LastName, SuspectFirstName, "Alan", "M", new DateTime(1989, 10, 27), null);
        await LinkAsync(victimName, "Victim");
        await LinkAsync(suspectName, "Suspect");
        db.ChangeTracker.Clear();
        await DemoNibrs.ApplyAsync(db, jurisdictionId, sp.GetRequiredService<ITenantProvider>().GetUserId(), new(
            incident.IncidentNum,
            [("13A", DemoNibrs.Offense(location: "20", weapons: ["85"]))],
            [new("I", ["13A"], new(LastName, VictimFirstName), Injuries: ["M"], Circumstances: ["01"], Relationship: "SE", Resident: "R")],
            [new(LastName, SuspectFirstName)]));

        var victim = await db.NameInvolvements.AsNoTracking()
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incident.Id && x.NameId == victimName)
            .Select(x => x.Id).SingleAsync();
        await sender.Send(new SaveFamilyViolenceCommand(incident.Id, ExpectedVersion: null, new(
            FamilyViolenceAnswers.Yes,
            ChildrenPresent: true,
            DeadlyWeapon: false,
            EarlierViolence: FamilyViolenceHistory.Yes,
            OrderRequestedBy: EmergencyOrderRequesters.NotRequested,
            FosterHome: false,
            SuspectMilitary: false,
            Victims: [new(victim, BreathingImpeded: true, Injury: FamilyViolenceInjuries.Visible)])));

        async Task LinkAsync(Guid nameId, string role) => await sender.Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident.Id, nameId, await DemoRelease.RoleAsync(db, agencyId, role)));
    }
}

using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// One juvenile's arrest (post-MVP item 6), so the demo shows a juvenile's custody record with its clocks live: brought to the processing
/// office three hours before the seeding, no parent told yet, the case not referred. The person is synthetic. It is taken on a directive of
/// the juvenile court, so no incident goes with it, and seeded after the weeks' arrests, whose record numbers the demo's guides name.
/// Runs once per agency, with the two lists of a juvenile's places, which have no defaults.
/// </summary>
internal static class DemoJuvenileCustody
{
    internal const string LastName = "Whitlock";
    private const string FirstName = "Tyler";
    private const string Office = "DemoStation";

    private static readonly (string Type, string Value, string Label)[] Places =
    [
        (PicklistTypes.JuvenileProcessingOffice, Office, "Demo PD Juvenile Office, Room 114"),
        (PicklistTypes.JuvenileFacility, "CollinCountyJuvenile", "Collin County Juvenile Detention Center"),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            var sender = sp.GetRequiredService<ISender>();
            foreach (var (type, value, label) in Places)
                if (!await db.PicklistItems.IgnoreQueryFilters().AnyAsync(p => p.AgencyId == agencyId && p.PicklistType == type))
                    await sender.Send(new CreatePicklistItemCommand(type, value, label, 1));

            if (await db.Names.IgnoreQueryFilters().AnyAsync(n =>
                    n.JurisdictionId == jurisdictionId && n.LastOrBusinessName == LastName && n.FirstName == FirstName))
                return;
            var arrestId = await ArrestAsync(sender, db, agencyId, await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>()));
            // The weeks' arrests had their NIBRS arrestee fields before this one existed, so it takes its own here.
            db.ChangeTracker.Clear();
            await DemoNibrs.ApplyArresteeAsync(db, arrestId, sp.GetRequiredService<ITenantProvider>().GetUserId());
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded juvenile's arrest or its NIBRS arrestee fields.");
        }
        finally
        {
            // As after each arrest in DemoNibrs: a half-written one must not be saved by a later step.
            db.ChangeTracker.Clear();
        }
    }

    private static async Task<Guid> ArrestAsync(ISender sender, AppDbContext db, Guid agencyId, IReadOnlyDictionary<string, Guid> officers)
    {
        var zone = AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId);
        var zoneId = AgencyTimeZone.IanaId(zone);
        var arrestedUtc = DateTime.UtcNow - TimeSpan.FromHours(3);
        AgencyLocalTime After(double hours) => AgencyLocalTime.FromUtc(arrestedUtc.AddHours(hours), zone);
        async Task<Guid?> PickAsync(string type, string value) =>
            await db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == agencyId && p.PicklistType == type && p.Value == value)
                .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();

        var name = await sender.Send(new CreateNameCommand(
            NameType: NameTypes.Person, LastOrBusinessName: LastName, FirstName: FirstName, MiddleName: null,
            SexId: await PickAsync(PicklistTypes.Sex, "M"), RaceId: await PickAsync(PicklistTypes.Race, "W"),
            // Fifteen whenever the demo is seeded.
            DateOfBirth: arrestedUtc.Date.AddYears(-15).AddMonths(-4),
            DriversLicenseNumber: null, DriversLicenseStateId: null, HeightInches: 67, WeightLbs: 135,
            HairColorId: await PickAsync(PicklistTypes.HairColor, "BRO"), EyeColorId: await PickAsync(PicklistTypes.EyeColor, "BLU"),
            SuffixId: null, PlaceOfBirth: null, FbiNumber: null, LocalNumber: null, SocialSecurityNumber: null, IsCitizen: true,
            DeceasedDate: null, PrimaryPhone: null, EthnicityId: null));
        var nameId = await db.Names.AsNoTracking().Where(n => n.RecordNumber == name.RecordNumber).Select(n => n.Id).SingleAsync();
        var place = await db.Locations.AsNoTracking().Where(l => l.CommonPlaceName == "Haggard Park").Select(l => (Guid?)l.Id).FirstOrDefaultAsync();

        var at = After(0);
        var recordNumber = await sender.Send(new CreateArrestCommand(
            NameId: nameId, ArrestedAt: at.Local, IncidentRecordNumbers: [], PrimaryIncidentId: null, LocationId: place,
            EntryTimeZoneId: zoneId, ArrestedAtChoice: at.ChoiceIn(zone)));
        var arrest = await db.Arrests.AsNoTracking().Where(a => a.RecordNumber == recordNumber)
            .Select(a => new { a.Id, a.ArrestNum, a.ContentVersion }).SingleAsync();
        var charge = await db.Charges.AsNoTracking().Where(c => c.DpsListVersion == null && c.OffenseName == "Criminal Trespass").Select(c => c.Id).ToListAsync();
        await sender.Send(new SaveArrestPageCommand(
            arrest.Id, nameId, at.Local,
            ArrestTypeId: await PickAsync(PicklistTypes.ArrestType, "Warrant"),
            ArrestNum: arrest.ArrestNum ?? string.Empty,
            LocationId: place,
            ChargeIdsToAdd: [.. charge.Take(1)],
            ExpectedVersion: arrest.ContentVersion,
            Officers: DemoOfficers.Choices(officers, (OfficerOfRecordRoles.Arresting, DemoOfficers.Ramirez.Key))));
        await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative",
            "Taken into custody at Haggard Park on a directive to apprehend issued by the juvenile court for a criminal trespass. He was brought " +
            "to the juvenile processing office. His mother did not answer the first call; a message was left."));

        await sender.Send(new SaveArrestCustodyCommand(
            arrest.Id, ExpectedVersion: null, ArrestCustodyAnswers.ProcessingOffice, ForeignNational: false, EntryTimeZoneId: zoneId,
            Juvenile: new(
                ProcessingOfficeId: await PickAsync(PicklistTypes.JuvenileProcessingOffice, Office),
                ProcessingInAt: Time(After(0.4)),
                ParentName: $"Dana {LastName}",
                ParentRelation: JuvenileAdults.Parent,
                ParentNote: "Called twice, no answer. Message left with the station's number.",
                CourtOfficeToldAt: Time(After(0.6)))));
        await sender.Send(new OpenArrestCommand(arrest.Id));
        return arrest.Id;

        CustodyTime Time(AgencyLocalTime time) => new(time.Local, time.ChoiceIn(zone));
    }
}

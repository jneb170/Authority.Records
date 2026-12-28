using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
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

    private static readonly DemoWarrantArrest Arrest = new(
        of => new CreateNameCommand(
            NameType: NameTypes.Person, LastOrBusinessName: LastName, FirstName: FirstName, MiddleName: null,
            SexId: of.Pick(PicklistTypes.Sex, "M"), RaceId: of.Pick(PicklistTypes.Race, "W"),
            // Fifteen whenever the demo is seeded.
            DateOfBirth: of.ArrestedUtc.Date.AddYears(-15).AddMonths(-4),
            DriversLicenseNumber: null, DriversLicenseStateId: null, HeightInches: 67, WeightLbs: 135,
            HairColorId: of.Pick(PicklistTypes.HairColor, "BRO"), EyeColorId: of.Pick(PicklistTypes.EyeColor, "BLU"),
            SuffixId: null, PlaceOfBirth: null, FbiNumber: null, LocalNumber: null, SocialSecurityNumber: null, IsCitizen: true,
            DeceasedDate: null, PrimaryPhone: null, EthnicityId: null),
        HoursAgo: 3, "Criminal Trespass", DemoOfficers.Ramirez,
        "Taken into custody at Lantern Hill Park on a directive to apprehend issued by the juvenile court for a criminal trespass. He was brought " +
        "to the juvenile processing office. His mother did not answer the first call; a message was left.",
        (arrestId, of) => new SaveArrestCustodyCommand(
            arrestId, ExpectedVersion: null, ArrestCustodyAnswers.ProcessingOffice, ForeignNational: false, EntryTimeZoneId: of.ZoneId,
            Juvenile: new(
                ProcessingOfficeId: of.Pick(PicklistTypes.JuvenileProcessingOffice, Office),
                ProcessingInAt: of.At(0.4),
                ParentName: $"Dana {LastName}",
                ParentRelation: JuvenileAdults.Parent,
                ParentNote: "Called twice, no answer. Message left with the station's number.",
                CourtOfficeToldAt: of.At(0.6))));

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
            var arrestId = await Arrest.SeedAsync(sender, db, agencyId, await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>()));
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
}

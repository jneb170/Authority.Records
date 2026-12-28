using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// One arrest at Lantern Hill Park of a person nobody else in the demo knows, on a paper another officer was given, so no incident goes with
/// it: seeded through the commands a user's screens send, after the weeks' arrests, whose record numbers the demo's guides name.
/// </summary>
/// <param name="Name">The person, from the agency's picks.</param>
/// <param name="HoursAgo">How long before the seeding the person was arrested.</param>
/// <param name="Offense">A charge of the demo's own list.</param>
/// <param name="Custody">Where the person was taken, from the arrest and the agency's picks.</param>
internal sealed record DemoWarrantArrest(
    Func<DemoWarrantArrest.Picks, CreateNameCommand> Name, double HoursAgo, string Offense, DemoOfficers.Officer Officer, string Narrative,
    Func<Guid, DemoWarrantArrest.Picks, SaveArrestCustodyCommand> Custody)
{
    /// <summary>What a seed picks from: the agency's lists, read before, and the hours after the arrest.</summary>
    internal sealed record Picks(IReadOnlyDictionary<(string Type, string Value), Guid> Lists, DateTime ArrestedUtc, TimeZoneInfo Zone)
    {
        public string ZoneId => AgencyTimeZone.IanaId(Zone);

        public Guid? Pick(string type, string value) => Lists.TryGetValue((type, value), out var id) ? id : null;

        public AgencyLocalTime After(double hours) => AgencyLocalTime.FromUtc(ArrestedUtc.AddHours(hours), Zone);

        public CustodyTime At(double hours) => new(After(hours).Local, After(hours).ChoiceIn(Zone));
    }

    /// <summary>Makes the person and the arrest, and opens it. Returns the arrest's id.</summary>
    public async Task<Guid> SeedAsync(ISender sender, AppDbContext db, Guid agencyId, IReadOnlyDictionary<string, Guid> officers)
    {
        var lists = await db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == agencyId)
            .Select(p => new { p.PicklistType, p.Value, p.Id }).ToListAsync();
        var picks = new Picks(
            lists.GroupBy(p => (p.PicklistType, p.Value)).ToDictionary(g => g.Key, g => g.First().Id),
            DateTime.UtcNow - TimeSpan.FromHours(HoursAgo), AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId));

        var name = await sender.Send(Name(picks));
        var nameId = await db.Names.AsNoTracking().Where(n => n.RecordNumber == name.RecordNumber).Select(n => n.Id).SingleAsync();
        var parks = DemoPlaces.NamesOf("Lantern Hill Park");
        var place = await db.Locations.AsNoTracking().Where(l => parks.Contains(l.CommonPlaceName!)).Select(l => (Guid?)l.Id).FirstOrDefaultAsync();

        var at = picks.After(0);
        var recordNumber = await sender.Send(new CreateArrestCommand(
            NameId: nameId, ArrestedAt: at.Local, IncidentRecordNumbers: [], PrimaryIncidentId: null, LocationId: place,
            EntryTimeZoneId: picks.ZoneId, ArrestedAtChoice: at.ChoiceIn(picks.Zone)));
        var arrest = await db.Arrests.AsNoTracking().Where(a => a.RecordNumber == recordNumber)
            .Select(a => new { a.Id, a.ArrestNum, a.ContentVersion }).SingleAsync();
        var charge = await db.Charges.AsNoTracking().Where(c => c.DpsListVersion == null && c.OffenseName == Offense).Select(c => c.Id).ToListAsync();
        await sender.Send(new SaveArrestPageCommand(
            arrest.Id, nameId, at.Local,
            ArrestTypeId: picks.Pick(PicklistTypes.ArrestType, "Warrant"),
            ArrestNum: arrest.ArrestNum ?? string.Empty,
            LocationId: place,
            ChargeIdsToAdd: [.. charge.Take(1)],
            ExpectedVersion: arrest.ContentVersion,
            Officers: DemoOfficers.Choices(officers, (OfficerOfRecordRoles.Arresting, Officer.Key))));
        await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", Narrative,
            KindId: await DemoNarrativeKinds.ForAsync(db, NarrativeOwnerTypes.Arrest, arrest.Id)));
        await sender.Send(Custody(arrest.Id, picks));
        await sender.Send(new OpenArrestCommand(arrest.Id));
        return arrest.Id;
    }
}

using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.FieldContacts.Commands;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Field contacts whose period runs out (roadmap 1.17, D17, D19 and D20): the clerk who answers for how long they are kept, the days the contacts
/// of 14 July 2026 last, the retention queue and holds, and every surface a contact can be found on.
/// </summary>
public abstract class FieldContactRetentionHarness : FieldContactHarness
{
    protected static readonly Guid Clerk = Guid.NewGuid();
    protected static readonly DateOnly LastDay = new(2029, 7, 14);
    protected static readonly DateOnly JuvenileLastDay = new(2027, 7, 14);

    protected FieldContactRetentionHarness()
    {
        UserNames[Clerk] = "Rita Records";
        UserAgencies[Clerk] = AgencyA;
        UserRoles[Clerk] = RoleNames.Records;
    }

    /// <summary>Makes it noon on <paramref name="day"/> in the agency's time zone.</summary>
    protected void ItIs(DateOnly day) => ContactsJudgedAtUtc = day.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc);

    protected Task<FieldContactDto?> ViewAsync(Guid id) => Send(new GetFieldContactByIdQuery(id));

    protected async Task<FieldContactRetentionQueueDto> QueueAsync(FieldContactRetentionView view = FieldContactRetentionView.Expired, int page = 1, int size = 25) =>
        await Send(new GetFieldContactRetentionQueueQuery(view, page, size));

    protected async Task<List<Guid>> QueuedAsync(FieldContactRetentionView view = FieldContactRetentionView.Expired) =>
        (await QueueAsync(view)).Contacts.Items.Select(r => r.Contact.Id).ToList();

    protected Task<FieldContactHoldSavedDto> HoldAsync(Guid contactId, DateOnly reviewOn, string reason = "Named in an open appeal") =>
        Send(new PlaceFieldContactHoldCommand(contactId, reason, reviewOn));

    protected async Task<bool> IsShownAsync(Guid id) => await ViewAsync(id) is not null;

    protected async Task SetPeriodAsync(string key, int months)
    {
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(key, months.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>A detention of a named person with a vehicle, submitted and not reviewed, and another of the same person that stays.</summary>
    protected async Task<(FieldContactSavedDto Contact, Guid Person, Guid Namesake, Guid Vehicle, Guid Place)> ContactAsync()
    {
        As(Officer);
        var person = await CreateNameAsync("Sample", "Jordan", dob: new DateTime(1988, 2, 2));
        var namesake = await CreateNameAsync("Sample", "Jordana", dob: new DateTime(1991, 3, 3));
        var vehicle = await VehicleAsync();
        var entry = await EntryAsync(FieldContactKind.Detention, Basis, Named(person)) with { Vehicles = [new() { VehicleId = vehicle }] };
        return (await SubmittedAsync(entry), person, namesake, vehicle, entry.LocationId!.Value);
    }

    /// <summary>Where the contact is found by the user acting, by the name of each surface that has it; the ones they may not ask are left out.</summary>
    protected async Task<List<string>> SurfacesAsync(FieldContactSavedDto contact, Guid person, Guid namesake, Guid vehicle, Guid place)
    {
        var found = new List<string>();
        async Task Ask(string surface, Func<Task<bool>> has)
        {
            try
            {
                if (await has())
                    found.Add(surface);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        // Whether they may see the people or not: a disposal can close a name with the contact.
        static Task<long> NumberAsync(Shared.Infrastructure.Persistence.AppDbContext db, Guid name) => db.Names.IgnoreQueryFilters().Where(n => n.Id == name).Select(n => n.RecordNumber).SingleAsync();
        long first, second;
        await using (var db = CreateDb())
            (first, second) = (await NumberAsync(db, person), await NumberAsync(db, namesake));

        await Ask("view", () => IsShownAsync(contact.Id));
        await Ask("by number", async () => await Send(new GetFieldContactByRecordNumberQuery(contact.RecordNumber)) is not null);
        await Ask("lock", async () => await Send(new GetFieldContactLockQuery(contact.Id)) is not null);
        await Ask("list", async () => (await Send(new GetFieldContactsPageQuery())).TotalCount > 0);
        await Ask("review queue", async () => (await Send(new GetFieldContactReviewQueueQuery())).TotalCount > 0);
        await Ask("export", async () => Encoding.UTF8.GetString(
            (await Send(new ExportFieldContactListCommand(new GetFieldContactsPageQuery()))).Content).Contains("Sample", StringComparison.Ordinal));
        foreach (var (surface, query) in new (string, SearchFieldContactsQuery)[]
                 {
                     ("search by person", new(NameId: person)), ("search by name", new(Name: "Sample")), ("search by plate", new(PlatePattern: "ABC1234")),
                     ("search by vehicle", new(VehicleId: vehicle)), ("search by place", new(LocationId: place)), ("search by address", new(AddressContains: "Main")),
                     ("search by name and day", new(Name: "Sample", From: new DateOnly(2026, 7, 14), To: new DateOnly(2026, 7, 14))),
                 })
            await Ask(surface, async () => (await Send(query)).TotalCount > 0);
        await Ask("name's section", async () => (await Send(new GetFieldContactsForNameQuery(person))) is { } s && (s.Contacts.TotalCount > 0 || s.Withheld));
        await Ask("vehicle's section", async () => (await Send(new GetFieldContactsForVehicleQuery(vehicle)))!.TotalCount > 0);
        await Ask("place's section", async () => (await Send(new GetFieldContactsForLocationQuery(place)))!.TotalCount > 0);
        await Ask("search box", async () => (await Send(new SearchAllQuery(contact.RecordNumber.ToString(CultureInfo.InvariantCulture))))
            .Groups.Any(g => g.Kind == SearchKinds.FieldContact));
        await Ask("name's links", async () => (await Send(new GetNameLinksQuery(person))).Any(l => l.RecordType == NameLinkRecordTypes.FieldContactPerson));
        await Ask("merge preview", async () => (await Send(new GetNameMergePreviewQuery(first, second)))?.First.FieldContacts is > 0);
        return found;
    }

    /// <summary>What the user acting finds of a name: by its id, in the index, and the contacts on its page.</summary>
    protected async Task<(bool ById, bool Listed, bool Contacts)> NameSeenAsync(Guid nameId) =>
        (await Send(new GetNameByIdQuery(nameId)) is not null,
         (await Send(new GetNamesPageQuery(PageSize: 200))).Items.Any(n => n.Id == nameId),
         await Send(new GetFieldContactsForNameQuery(nameId)) is not null);
}

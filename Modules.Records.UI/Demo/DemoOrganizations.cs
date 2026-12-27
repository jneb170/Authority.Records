using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo's organizations (roadmap 1.13, "How the demo keeps working"): the businesses its reports already name, each at
/// its seeded place, and one of each kind the organization type is for, so the Names list's type filter, a closed store and
/// the "type not recorded" review list all have something to show.
/// <list type="bullet">
/// <item>Cottonbell Pharmacy, the burglary victim, Redbud Corner Store, the robbery victim, and Harvest Lane Market, the shoplifting victim:
/// businesses, each with its store as premises (its primary location); the pharmacy also with its legal name and a trade name
/// (PR 3a, D6);</item>
/// <item>the city's public library at Cedar Elm Library (government), a community bank, a high school and a church, with no premises seeded;</item>
/// <item>a video store that closed last year;</item>
/// <item>a credit union whose type is not recorded, the review list's row, which the list suggests is a financial
/// institution (D20) and nothing records until a person saves it.</item>
/// </list>
/// Each goes through the create command a user's entry does (and a closed date through the organization save), so every rule
/// applies. Each is added only when the jurisdiction has no organization of that name, or of the name an older demo database gave it
/// (<see cref="DemoPlaces"/>), so a visitor's changes are kept and a
/// restart adds nothing twice. Runs before the NIBRS segments, while the reports are drafts, so a later step can link a
/// business victim to its organization (PR 6). The pharmacy also has a key holder, reviewed today, and an emergency contact
/// recorded fourteen months ago and never reviewed, so its people view and its store's "Organizations here" show one due for
/// review (PR 4, D11, D13).
/// </summary>
internal static class DemoOrganizations
{
    /// <param name="OtherNames">Names it also goes by, each an alias of the agency's alias type with that value (D6).</param>
    private sealed record OrganizationSeed(
        string Name, string? Type, string? PremisesPlace, string? Phone = null, bool ClosedLastYear = false,
        (string AliasType, string Name, DateTime? FromDate)[]? OtherNames = null);

    private static readonly OrganizationSeed[] Seeds =
    [
        new("Cottonbell Pharmacy", OrganizationTypes.Business, "Cottonbell Pharmacy", "972-555-0180",
            OtherNames: [(AliasTypes.LegalName, "Cottonbell Pharmacy Co.", null), (AliasTypes.TradeName, "Cottonbell Drugs", new DateTime(2012, 4, 1))]),
        new("Redbud Corner Store", OrganizationTypes.Business, "Redbud Corner Store", "972-555-0181"),
        new("Harvest Lane Market", OrganizationTypes.Business, "Harvest Lane Market", "972-555-0182"),
        new("Cedar Elm Public Library", OrganizationTypes.Government, "Cedar Elm Library", "972-555-0183"),
        new("Prairie Creek Community Bank", OrganizationTypes.FinancialInstitution, null, "972-555-0184"),
        new("Prairie Creek High School", OrganizationTypes.School, null, "972-555-0185"),
        new("Grace Fellowship Church", OrganizationTypes.Religious, null),
        new("Downtown Plano Video", OrganizationTypes.Business, null, ClosedLastYear: true),
        new("Cedar Elm Credit Union", null, null),
    ];

    /// <summary>A contact of the pharmacy: a new adult person, the role, since when, and the after-hours phone.</summary>
    /// <param name="RecordedMonthsAgo">0: recorded and reviewed today; more: recorded that long ago and never reviewed.</param>
    private sealed record ContactSeed(
        string Last, string First, string Middle, string Sex, DateTime DateOfBirth, string Phone,
        string Role, DateTime FromDate, string? AfterHoursPhone, int RecordedMonthsAgo);

    private const string ContactsOrganization = "Cottonbell Pharmacy";

    private static readonly ContactSeed[] Contacts =
    [
        new("Ybarra", "Marisol", "Elena", "F", new DateTime(1984, 6, 14), "972-555-0190",
            OrganizationContactRoles.KeyHolder, new DateTime(2021, 3, 1), "972-555-0191", RecordedMonthsAgo: 0),
        new("Hutchins", "Glen", "Arthur", "M", new DateTime(1971, 2, 3), "469-555-0192",
            OrganizationContactRoles.EmergencyContact, new DateTime(2019, 9, 16), null, RecordedMonthsAgo: 14),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        var sender = sp.GetRequiredService<ISender>();
        var today = DateOnly.FromDateTime(sp.GetRequiredService<IAgencyWallClock>().Now);
        foreach (var seed in Seeds)
        {
            try
            {
                var names = DemoPlaces.NamesOf(seed.Name);
                if (await db.Names.IgnoreQueryFilters().AsNoTracking().AnyAsync(n =>
                        n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business && names.Contains(n.LastOrBusinessName)))
                    continue;

                var places = seed.PremisesPlace is null ? [] : DemoPlaces.NamesOf(seed.PremisesPlace);
                Guid? premises = places.Length == 0
                    ? null
                    : await db.Locations.AsNoTracking()
                        .Where(l => l.JurisdictionId == jurisdictionId && places.Contains(l.CommonPlaceName!))
                        .OrderBy(l => l.CreatedAt)
                        .Select(l => (Guid?)l.Id)
                        .FirstOrDefaultAsync();

                var created = await sender.Send(new CreateNameCommand(
                    NameTypes.Business, seed.Name, null, null, null, null, null, null, null, null, null, null, null, null,
                    null, null, null, null, false, null,
                    PrimaryPhone: seed.Phone,
                    OrganizationType: seed.Type,
                    PremisesLocationId: premises));

                if (seed.ClosedLastYear)
                {
                    var name = await db.Names.AsNoTracking()
                        .Where(n => n.JurisdictionId == jurisdictionId && n.RecordNumber == created.RecordNumber)
                        .Select(n => new { n.Id, n.ContentVersion })
                        .SingleAsync();
                    await sender.Send(new SaveOrganizationDetailsCommand(
                        name.Id, seed.Type, new DateOnly(today.Year - 1, 8, 31), name.ContentVersion));
                }

                if (seed.OtherNames is { Length: > 0 } otherNames)
                    await AddOtherNamesAsync(sp, sender, db, jurisdictionId, created.RecordNumber, otherNames, logger);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the organization {Organization}.", seed.Name);
            }
        }

        await EnsureContactsAsync(sp, sender, db, jurisdictionId, logger);
    }

    /// <summary>
    /// The pharmacy's key holder and emergency contact, each a person created as a user's entry creates one and a contact
    /// saved through the contact save. A role is added only when the pharmacy has never had a contact in it (a removed one
    /// counts), so a visitor's changes are kept and a restart adds nothing twice.
    /// </summary>
    private static async Task EnsureContactsAsync(IServiceProvider sp, ISender sender, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        var names = DemoPlaces.NamesOf(ContactsOrganization);
        var organizationId = await db.Names.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business && n.MergedIntoNameId == null
                        && names.Contains(n.LastOrBusinessName))
            .OrderBy(n => n.RecordNumber)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync();
        if (organizationId is not { } id)
            return;

        var agencyId = sp.GetRequiredService<ITenantProvider>().GetAgencyId();
        foreach (var seed in Contacts)
        {
            try
            {
                if (await db.Names.IgnoreQueryFilters().AsNoTracking()
                        .Where(n => n.Id == id)
                        .SelectMany(n => n.OrganizationContacts)
                        .AnyAsync(c => c.RoleCode == seed.Role))
                    continue;

                var personId = await PersonAsync(sender, db, jurisdictionId, agencyId, seed);
                var itemId = await sender.Send(new SaveNameOrganizationContactCommand(
                    id, null, personId, seed.Role, seed.FromDate, null, seed.AfterHoursPhone));
                if (seed.RecordedMonthsAgo == 0)
                {
                    await sender.Send(new ReviewOrganizationContactCommand(id, itemId));
                }
                else
                {
                    // Recorded long enough ago to be due for review: the contact save records today, so the row is dated back.
                    var recordedAt = DateTime.UtcNow.AddMonths(-seed.RecordedMonthsAgo);
                    await db.Set<NameOrganizationContact>()
                        .Where(c => c.Id == itemId)
                        .ExecuteUpdateAsync(u => u.SetProperty(c => c.RecordedAtUtc, recordedAt));
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the {Role} of {Organization}.", seed.Role, ContactsOrganization);
            }
        }
    }

    /// <summary>The contact's person: one already in the index by that name, else created.</summary>
    private static async Task<Guid> PersonAsync(ISender sender, AppDbContext db, Guid jurisdictionId, Guid agencyId, ContactSeed seed)
    {
        var existing = await db.Names.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Person && n.MergedIntoNameId == null
                        && n.LastOrBusinessName == seed.Last && n.FirstName == seed.First)
            .OrderBy(n => n.RecordNumber)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync();
        if (existing is { } found)
            return found;

        var sexId = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.Sex && p.Value == seed.Sex && p.IsActive)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync();
        var created = await sender.Send(new CreateNameCommand(
            NameTypes.Person, seed.Last, seed.First, seed.Middle, sexId, null, seed.DateOfBirth, null, null, null, null, null, null,
            null, null, null, null, null, IsCitizen: true, DeceasedDate: null, PrimaryPhone: seed.Phone));
        return await db.Names.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.RecordNumber == created.RecordNumber)
            .Select(n => n.Id)
            .SingleAsync();
    }

    /// <summary>
    /// The organization's other names, through the alias save a user's entry sends, each of the agency's alias type with its
    /// value; a type the agency does not hold switched on is left out.
    /// </summary>
    private static async Task AddOtherNamesAsync(
        IServiceProvider sp, ISender sender, AppDbContext db, Guid jurisdictionId, long recordNumber,
        (string AliasType, string Name, DateTime? FromDate)[] otherNames, ILogger logger)
    {
        var agencyId = sp.GetRequiredService<ITenantProvider>().GetAgencyId();
        var nameId = await db.Names.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.RecordNumber == recordNumber)
            .Select(n => n.Id)
            .SingleAsync();
        foreach (var (aliasType, otherName, fromDate) in otherNames)
        {
            var typeId = await db.PicklistItems.AsNoTracking()
                .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.AliasType && p.Value == aliasType && p.IsActive)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync();
            if (typeId is null)
            {
                logger.LogWarning("Demo dataset: the agency has no {AliasType} alias type, so {Name} is left out.", aliasType, otherName);
                continue;
            }

            await sender.Send(new SaveNameAliasCommand(nameId, null, typeId, otherName, null, null,
                Dates: fromDate is null ? null : new AliasDates(fromDate, null)));
        }
    }
}

using System.Security.Cryptography;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo's jail interface (roadmap 1G.0 PR 15): a live connection to the simulated county jail, set up as an administrator sets one up,
/// with a signing secret, a key for the jail to call in with, and a rule that sends each arrest whose person is being taken to the county
/// jail. Then two made-up people are arrested: one is sent, and the jail answers with a booking number and calls back once the person is booked
/// (<see cref="CountyJailSimulator"/>); the other is held back, because nobody knows the date of birth, until a visitor adds it.
/// </summary>
/// <remarks>
/// It comes last of the seeding: a live rule sends every arrest changed after it, so the weeks' arrests, seeded and corrected
/// before, are left alone. Runs on every start until one of the agency's jail connections has been turned on, and what an administrator then
/// renames, pauses, retires or changes in the rule stays so. What a restart takes from the jail (its key), and a secret that ends, are seen
/// to at every start.
/// </remarks>
internal static class DemoCountyJail
{
    internal const string ConnectionName = "County Jail";
    internal const string SentLastName = "Crane", HeldBackLastName = "Teague";

    /// <summary>A secret that ends within this is replaced at a start, so a demo that is not reset goes on sending.</summary>
    internal static readonly TimeSpan SecretRenewedBefore = TimeSpan.FromDays(30);

    /// <summary>What the officer put for the age of the person whose date of birth is not known (NIBRS DE 47, 25 to 35).</summary>
    private const string EstimatedAge = "2535";

    /// <summary>The arrests, with the estimated age of who has no date of birth.</summary>
    private static readonly (string LastName, DemoWarrantArrest Arrest, string? Age)[] Arrests =
    [
        (SentLastName, new DemoWarrantArrest(
            of => Person(of, SentLastName, "Tobias", of.ArrestedUtc.Date.AddYears(-34).AddMonths(-5)),
            HoursAgo: 1, "Evading Arrest on Foot", DemoOfficers.Chen,
            "Arrested at Lantern Hill Park on a warrant for evading arrest. Dispatch confirmed the warrant and he gave his name and date of birth, which match it. " +
            "He was taken to the Collin County Jail without incident.",
            ToTheCountyJail), null),
        (HeldBackLastName, new DemoWarrantArrest(
            of => Person(of, HeldBackLastName, "Roland", dateOfBirth: null),
            HoursAgo: 2, "Criminal Trespass", DemoOfficers.Ramirez,
            "Arrested at Lantern Hill Park on a warrant for criminal trespass, which gives no date of birth. He matched the description on the warrant and answered " +
            "to the name, but had no identification and gave two different dates of birth. He appears to be about thirty. His date of birth is left out " +
            "until it is confirmed. He was taken to the Collin County Jail.",
            ToTheCountyJail), EstimatedAge),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            var on = sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Interfaces);
            var statuses = await Connections(db, agencyId).Select(c => c.Status).ToListAsync();
            if (statuses.Any(s => s is not (InterfaceConnectionStatus.Setup or InterfaceConnectionStatus.Test)))
            {
                if (on)
                {
                    await KeepSendingAsync(sp, db, agencyId);
                    await EnsureRuleAndArrestsAsync(sp, db, agencyId, logger);
                }
                return;
            }
            // Those of the dispatch interface: a database whose connections to it are older than interface.audit gains that here.
            await DemoRelease.GrantSupervisorAsync(sp, db, jurisdictionId, agencyId, DemoInterfaces.SupervisorGains);
            if (!on)
            {
                logger.LogWarning("Demo dataset: the interfaces module is switched off on this database, so the jail connection waits until it is on.");
                return;
            }

            var sender = sp.GetRequiredService<ISender>();
            var id = await Connections(db, agencyId).Where(c => c.Name == ConnectionName).Select(c => (Guid?)c.Id).FirstOrDefaultAsync()
                     ?? await sender.Send(new CreateInterfaceConnectionCommand(CountyJailConnector.ConnectorKey, ConnectionName));
            await StoreSecretAsync(sender, id);
            if ((await ReadAsync(sender, id)).Status == InterfaceConnectionStatus.Setup)
                await sender.Send(new StartTestingInterfaceConnectionCommand(id, (await ReadAsync(sender, id)).Version));
            await sender.Send(new ActivateInterfaceConnectionCommand(id, (await ReadAsync(sender, id)).Version));
            await KeepSendingAsync(sp, db, agencyId);
            await EnsureRuleAndArrestsAsync(sp, db, agencyId, logger);
            logger.LogInformation("Demo dataset: set up the simulated jail connection.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not set up the simulated jail connection.");
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private static IQueryable<InterfaceConnection> Connections(AppDbContext db, Guid agencyId) =>
        db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.ConnectorKey == CountyJailConnector.ConnectorKey);

    private static Task<InterfaceConnectionDto> ReadAsync(ISender sender, Guid id) => sender.Send(new GetInterfaceConnectionQuery(id));

    /// <summary>The jail's key and, for the connection made here, its secret: what a restart or time takes from a demo nobody looks after.</summary>
    private static async Task KeepSendingAsync(IServiceProvider sp, AppDbContext db, Guid agencyId)
    {
        await DemoInterfaces.EnsureKeysAsync(sp, db, agencyId, CountyJailConnector.ConnectorKey, [ConnectionName]);
        var sender = sp.GetRequiredService<ISender>();
        foreach (var id in await Connections(db, agencyId).Where(c => c.Name == ConnectionName && c.Status != InterfaceConnectionStatus.Retired)
                     .Select(c => c.Id).ToListAsync())
        {
            // A need is a secret that is missing, over or cannot be opened, since the simulated jail has no address to approve.
            var sending = await sender.Send(new GetInterfaceSendingQuery(id));
            if (sending.Needs.Count > 0 || sending.SecretEndsUtc <= sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime + SecretRenewedBefore)
                await StoreSecretAsync(sender, id);
        }
    }

    /// <summary>Both ends are in this process, so nobody is told the secret: the jail checks with what the connection signs with.</summary>
    private static Task StoreSecretAsync(ISender sender, Guid id) =>
        sender.Send(new StoreInterfaceSigningSecretCommand(id, RandomNumberGenerator.GetHexString(64, lowercase: true)));

    /// <summary>
    /// The rule of the connection made here, until it has had one live; then the arrests, while nothing was ever due on it and the jail never called. By that
    /// and not by the people's names: a court's order takes a name away, and with an arrest what was due and sent of it; what the jail told us stays.
    /// </summary>
    private static async Task EnsureRuleAndArrestsAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, ILogger logger)
    {
        if (await Connections(db, agencyId).Where(c => c.Name == ConnectionName && c.Status == InterfaceConnectionStatus.Live)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync() is not { } id)
            return;
        var sender = sp.GetRequiredService<ISender>();
        var rules = (await sender.Send(new GetInterfaceRulesQuery(id))).Rules;
        if (rules.All(r => r.WentLiveUtc is null))
        {
            var type = InterfaceMessageTypes.ArrestForBooking;
            if (rules.All(r => r.Status != InterfaceRuleStatus.Draft))
                await sender.Send(new SaveInterfaceRuleDraftCommand(
                    id, type.Key, type.Version, nameof(ArrestForBookingTrigger.Recorded), await CountyJailAsync(sender, db, agencyId), HeldBackFields: [],
                    ExpectedRevision: null));
            var draft = (await sender.Send(new GetInterfaceRulesQuery(id))).Rules.Single(r => r.Status == InterfaceRuleStatus.Draft);
            await sender.Send(new PutInterfaceRuleLiveCommand(id, draft.Id, draft.Revision));
        }
        else if (rules.All(r => r.Status != InterfaceRuleStatus.Live))
            return;
        if (await db.InterfaceSendStates.IgnoreQueryFilters().AnyAsync(s => s.ConnectionId == id)
            || await db.InterfaceLedgerEntries.IgnoreQueryFilters().AnyAsync(e => e.ConnectionId == id)
            || await db.InterfaceMessages.IgnoreQueryFilters().AnyAsync(m => m.ConnectionId == id))
            return;

        var officers = await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>());
        foreach (var (lastName, arrest, age) in Arrests)
        {
            try
            {
                var arrestId = await arrest.SeedAsync(sender, db, agencyId, officers);
                // The weeks' arrests had their NIBRS arrestee fields before these existed, as the juvenile's.
                db.ChangeTracker.Clear();
                await DemoNibrs.ApplyArresteeAsync(db, arrestId, sp.GetRequiredService<ITenantProvider>().GetUserId(), age);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the arrest of {LastName} for the simulated jail.", lastName);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>The county's jail in the agency's list, which a database seeded before custody was recorded has none of.</summary>
    private static async Task<Guid> CountyJailAsync(ISender sender, AppDbContext db, Guid agencyId)
    {
        var jails = db.PicklistItems.AsNoTracking().Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.BookingFacility);
        if (!await jails.AnyAsync())
            foreach (var (value, label, sortOrder) in DemoDataset.Jails)
                await sender.Send(new CreatePicklistItemCommand(PicklistTypes.BookingFacility, value, label, sortOrder));
        return await jails.Where(p => p.Value == DemoDataset.CountyJail).Select(p => p.Id).SingleAsync();
    }

    private static CreateNameCommand Person(DemoWarrantArrest.Picks of, string lastName, string firstName, DateTime? dateOfBirth) => new(
        NameType: NameTypes.Person, LastOrBusinessName: lastName, FirstName: firstName, MiddleName: null,
        SexId: of.Pick(PicklistTypes.Sex, "M"), RaceId: of.Pick(PicklistTypes.Race, "W"), DateOfBirth: dateOfBirth,
        DriversLicenseNumber: null, DriversLicenseStateId: null, HeightInches: 70, WeightLbs: 175,
        HairColorId: of.Pick(PicklistTypes.HairColor, "BRO"), EyeColorId: of.Pick(PicklistTypes.EyeColor, "BRO"),
        SuffixId: null, PlaceOfBirth: null, FbiNumber: null, LocalNumber: null, SocialSecurityNumber: null, IsCitizen: true,
        DeceasedDate: null, PrimaryPhone: null, EthnicityId: null);

    /// <summary>On the way, with nothing yet of the booking: the jail says that.</summary>
    private static SaveArrestCustodyCommand ToTheCountyJail(Guid arrestId, DemoWarrantArrest.Picks of) => new(
        arrestId, ExpectedVersion: null, ArrestCustodyAnswers.Jail, FacilityId: of.Pick(PicklistTypes.BookingFacility, DemoDataset.CountyJail),
        ForeignNational: false, EntryTimeZoneId: of.ZoneId);
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// NIBRS offense, victim and offender segments on the seeded incidents, so the incident page shows
/// what a reported incident looks like. Four are complete and pass the NIBRS check; the robbery is
/// left half-finished (no weapon, no injury) so the check has something to list. Each business victim is linked to its store,
/// the organization <see cref="DemoOrganizations"/> seeds before this runs (roadmap 1.13 PR 6), so the store's linked records
/// list the reports it was a victim on.
/// <para>
/// Runs on every start and is idempotent: an incident that already has an offense, victim or offender is left alone,
/// so a visitor's changes are kept. Several seeded incidents are closed, which no user can edit, so
/// this works on the aggregate with a seeding context that may lock and change closed records, then
/// releases the lock.
/// </para>
/// </summary>
internal static class DemoNibrs
{
    internal sealed record Person(string Last, string First);

    /// <param name="Organization">
    /// For a business, government or other organization victim, the name of the organization <see cref="DemoOrganizations"/>
    /// seeds, linked when it is there (roadmap 1.13 PR 6, D17); left unlinked otherwise.
    /// </param>
    internal sealed record VictimSeed(string Type, string[] Offenses, Person? Name = null, string[]? Injuries = null,
        string[]? Circumstances = null, string? Relationship = null, string? Resident = null, string? Organization = null);

    internal sealed record Script(string IncidentNum, (string Code, IncidentOffenseDetails Details)[] Offenses, VictimSeed[] Victims, Person[] Offenders);

    internal static IncidentOffenseDetails Offense(string location, string[]? weapons = null, string[]? activities = null,
        string? entry = null, string[]? usingCodes = null) => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = usingCodes ?? ["N"],
        BiasMotivations = ["88"],
        LocationType = location,
        Weapons = (weapons ?? []).Select(NibrsWeapon.Parse).ToList(),
        CriminalActivities = activities ?? [],
        MethodOfEntry = entry,
    };

    private static readonly Script[] Scripts =
    [
        // Cottonbell Pharmacy burglary: the store is the victim; Carter was identified from the prints.
        new("26-004512",
            [("220", Offense(location: "09", entry: "F"))],
            [new VictimSeed("B", ["220"], Organization: "Cottonbell Pharmacy")],
            [new Person("Carter", "Marcus")]),

        // Redbud Corner Store robbery, half-finished: the weapon and the clerk's injury are still blank.
        new("26-004588",
            [("120", Offense(location: "07") with { Weapons = [] })],
            [new VictimSeed("I", ["120"], new Person("Patel", "Priya"), Relationship: "ST", Resident: "R"), new VictimSeed("B", ["120"], Organization: "Redbud Corner Store")],
            [new Person("Reyes", "Anthony")]),

        // The Brass Finch Pub fight: a simple assault by a stranger who had been drinking.
        new("26-004530",
            [("13B", Offense(location: "03", weapons: ["40"], usingCodes: ["A"]))],
            [new VictimSeed("I", ["13B"], new Person("Simmons", "Tyler"), Injuries: ["M"], Relationship: "ST", Resident: "R")],
            [new Person("Doyle", "Kevin")]),

        // Lantern Hill Park: marijuana and a pipe, both crimes against society.
        new("26-004102",
            [("35A", Offense(location: "50", activities: ["P"], usingCodes: ["D"])), ("35B", Offense(location: "50", activities: ["P"], usingCodes: ["D"]))],
            [new VictimSeed("S", ["35A", "35B"])],
            [new Person("Simmons", "Tyler")]),

        // The market's shoplifting: the store is the victim.
        new("26-004571",
            [("23C", Offense(location: "12"))],
            [new VictimSeed("B", ["23C"], Organization: "Harvest Lane Market")],
            [new Person("Foster", "Jessica")]),

        // The graffiti at Lantern Hill Park, waiting for a visitor's review: the city is the victim, and nobody was seen.
        new("26-004590",
            [("290", Offense(location: "50"))],
            [new VictimSeed("G", ["290"])],
            []),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        Guid userId;
        try
        {
            userId = sp.GetRequiredService<ITenantProvider>().GetUserId();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: no acting user for the NIBRS segments.");
            return;
        }

        foreach (var script in Scripts)
        {
            try
            {
                await ApplyAsync(db, jurisdictionId, userId, script);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the NIBRS segments to incident {IncidentNum}.", script.IncidentNum);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        // The arrests' Arrestee Segments (roadmap 1.2 PR 8), so the arrest pages and the incidents' Arrestees panels show
        // complete data.
        // Only the dataset's own arrests (made by this seeding user or a demo officer, whom nobody signs in as), and none archived, which no longer change.
        var authors = await DemoOfficers.AuthorsAsync(sp, userId);
        var arrestIds = await db.Arrests
            .Where(a => a.JurisdictionId == jurisdictionId && authors.Contains(a.CreatedBy) && !a.IsDeleted
                        && a.Status != RecordStatus.Voided && a.Status != RecordStatus.Archived)
            .Select(a => a.Id)
            .ToListAsync();
        foreach (var arrestId in arrestIds)
        {
            try
            {
                await ApplyArresteeAsync(db, arrestId, userId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the NIBRS arrestee fields to arrest {ArrestId}.", arrestId);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        // The citations' too (roadmap 1.15 PR 6b), so their Group B Arrest Reports are complete and can be sent: the demo's
        // first submission carries the open-container citation (DemoNibrsSubmissions).
        var citationIds = await db.Citations
            .Where(c => c.JurisdictionId == jurisdictionId && authors.Contains(c.CreatedBy) && !c.IsDeleted
                        && c.Status != RecordStatus.Voided && c.Status != RecordStatus.Archived)
            .Select(c => c.Id)
            .ToListAsync();
        foreach (var citationId in citationIds)
        {
            try
            {
                await ApplyCitationArresteeAsync(db, citationId, userId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the NIBRS arrestee fields to citation {CitationId}.", citationId);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// The year of history's NIBRS segments and its arrests' Arrestee Segments (<c>DemoDataset.History.cs</c>), written while its
    /// reports are drafts, as <see cref="EnsureSafelyAsync"/> writes the seeded weeks'. Only the scripts and arrests it is given.
    /// </summary>
    public static async Task EnsureHistorySafelyAsync(
        IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger, IEnumerable<Script> scripts, IEnumerable<Guid> arrestIds,
        CancellationToken stop = default)
    {
        Guid userId;
        try
        {
            userId = sp.GetRequiredService<ITenantProvider>().GetUserId();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: no acting user for the history's NIBRS segments.");
            return;
        }

        foreach (var script in scripts)
        {
            if (stop.IsCancellationRequested)
                return;
            try
            {
                await ApplyAsync(db, jurisdictionId, userId, script);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the NIBRS segments to incident {IncidentNum}.", script.IncidentNum);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        foreach (var arrestId in arrestIds)
        {
            if (stop.IsCancellationRequested)
                return;
            try
            {
                await ApplyArresteeAsync(db, arrestId, userId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the NIBRS arrestee fields to arrest {ArrestId}.", arrestId);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// The arrest offense (DE 45) the officer chose where the arrest's charges suggest more than one: the most serious, as
    /// DE 45 asks. By the incident the arrest is linked to. The robbery's arrest is left without one, so the check has an
    /// error 601 to list.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> ChosenArrestOffenses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Marijuana and the pipe: the drug violation (35A) over the equipment (35B).
        ["26-004102"] = "35A",
    };

    /// <summary>
    /// A citation's NIBRS arrestee fields, as <see cref="ApplyArresteeAsync"/> fills an arrest's: its suggestions, unarmed
    /// (DE 46 = 01) and a resident (DE 51 = R). A citation whose DE 46, 51 or 52 is already set is the visitor's and is left
    /// alone, as is one being edited.
    /// </summary>
    private static async Task ApplyCitationArresteeAsync(AppDbContext db, Guid citationId, Guid userId)
    {
        var citation = await db.Citations.FirstAsync(c => c.Id == citationId);
        var current = citation.NibrsArrestee;
        if (current.ArmedWith.Count > 0 || current.ResidentStatus is not null || current.JuvenileDisposition is not null || citation.IsLocked)
            return;

        IModificationContext context = new UserModificationContext(userId, canOverrideLocks: true, canModifyClosedRecords: true);
        var needsLock = citation.Status != RecordStatus.Draft;
        if (needsLock)
            citation.AcquireLock(context, TimeSpan.FromSeconds(ConfigurationKeys.DefaultLockTimeoutSeconds));

        var settings = await AgencyNibrsSettings.GetAsync(db, citation.AgencyId, CancellationToken.None);
        var source = await NibrsArresteeSources.ForCitationAsync(db, citation, settings, CancellationToken.None);
        var entered = current with { ArmedWith = [new NibrsWeapon("01")], ResidentStatus = "R" };
        citation.UpdateNibrsArrestee(NibrsArresteeSources.Fill(entered, source), context);

        if (needsLock)
            citation.ReleaseLock(context);

        await db.SaveChangesAsync();
    }

    internal static async Task ApplyAsync(AppDbContext db, Guid jurisdictionId, Guid userId, Script script)
    {
        var incident = await db.Incidents.FirstOrDefaultAsync(i => i.JurisdictionId == jurisdictionId && i.IncidentNum == script.IncidentNum);
        // Anything already entered, even only a victim or an offender, is the visitor's: leave it.
        if (incident is null || incident.IsDeleted || incident.Status == RecordStatus.Voided
            || incident.Offenses.Count > 0 || incident.Victims.Count > 0 || incident.Offenders.Count > 0)
            return;

        // Waiting for review or approved without them, on a database seeded before its script: it changes only in an amendment.
        if (incident.ReviewStatus is ReviewStatuses.Pending or ReviewStatuses.Approved)
            return;

        // Someone is editing it: try again on the next start.
        if (incident.IsLocked)
            return;

        IModificationContext context = new UserModificationContext(userId, canOverrideLocks: true, canModifyClosedRecords: true);
        var needsLock = incident.Status != RecordStatus.Draft;
        if (needsLock)
            incident.AcquireLock(context, TimeSpan.FromSeconds(ConfigurationKeys.DefaultLockTimeoutSeconds));

        foreach (var (code, details) in script.Offenses)
            incident.AddOffense(code, details, context);

        // DE 2A: the demo agency reports cargo theft (the default), and none of these incidents was one.
        if (NibrsOffenseFields.UsesCargoTheft(script.Offenses.Select(o => o.Code)))
            incident.SetCargoTheft(false, context);

        foreach (var person in script.Offenders)
        {
            var nameId = await FindNameAsync(db, person);
            var details = new IncidentOffenderDetails { NameId = nameId };
            details = await IncidentNibrsSupport.PrefillAsync(db, incident, details, CancellationToken.None);
            incident.AddOffender(details, context);
        }

        // Nobody was seen or known: the unknown offender (00), without which the report fails the check (error 075).
        if (script.Offenders.Length == 0)
            incident.AddUnknownOffender(context);

        foreach (var seed in script.Victims)
        {
            var details = new IncidentVictimDetails
            {
                VictimType = seed.Type,
                OffenseCodes = seed.Offenses,
                NameId = seed.Name is not null ? await FindNameAsync(db, seed.Name)
                    : seed.Organization is not null ? await FindOrganizationAsync(db, jurisdictionId, seed.Organization)
                    : null,
                Injuries = seed.Injuries ?? [],
                Circumstances = seed.Circumstances ?? [],
                ResidentStatus = seed.Resident,
                Relationships = seed.Relationship is null ? [] : [new NibrsRelationship(1, seed.Relationship)],
            };
            details = await IncidentNibrsSupport.PrefillAsync(db, incident, details, CancellationToken.None);
            incident.AddVictim(details, context);
        }

        if (needsLock)
            incident.ReleaseLock(context);

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// An arrest's NIBRS arrestee fields: blank ones take the arrest's own suggestions (the type of arrest, the arrest
    /// offense from its charges, the person's descriptors), as a save from the arrest page does, and the arrestee is
    /// recorded as unarmed (DE 46 = 01) and a resident (DE 51 = R). An arrest whose DE 46, 51 or 52 is already set is
    /// the visitor's and is left alone, as is one being edited.
    /// </summary>
    /// <param name="age">The officer's estimate (DE 47) for a person with no date of birth, which suggests none.</param>
    internal static async Task ApplyArresteeAsync(AppDbContext db, Guid arrestId, Guid userId, string? age = null)
    {
        var arrest = await db.Arrests.FirstAsync(a => a.Id == arrestId);
        var current = arrest.NibrsArrestee;
        if (current.ArmedWith.Count > 0 || current.ResidentStatus is not null || current.JuvenileDisposition is not null || arrest.IsLocked)
            return;

        IModificationContext context = new UserModificationContext(userId, canOverrideLocks: true, canModifyClosedRecords: true);
        var needsLock = arrest.Status != RecordStatus.Draft;
        if (needsLock)
            arrest.AcquireLock(context, TimeSpan.FromSeconds(ConfigurationKeys.DefaultLockTimeoutSeconds));

        var settings = await AgencyNibrsSettings.GetAsync(db, arrest.AgencyId, CancellationToken.None);
        var source = await NibrsArresteeSources.ForArrestAsync(db, arrest, settings, CancellationToken.None);
        var entered = current with { ArmedWith = [new NibrsWeapon("01")], ResidentStatus = "R", Age = current.Age ?? age };
        if (source.ArrestOffenseCode is null && current.ArrestOffenseCode is null)
        {
            var incidentNumbers = await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => l.ArrestId == arrest.Id)
                .Join(db.Incidents.AsNoTracking(), l => l.IncidentId, i => i.Id, (_, i) => i.IncidentNum)
                .ToListAsync();
            if (incidentNumbers.Select(n => ChosenArrestOffenses.GetValueOrDefault(n)).OfType<string>().FirstOrDefault() is { } chosen
                && source.ArrestOffenseCandidates.Contains(chosen))
            {
                entered = entered with { ArrestOffenseCode = chosen };
            }
        }
        arrest.UpdateNibrsArrestee(NibrsArresteeSources.Fill(entered, source), context);

        if (needsLock)
            arrest.ReleaseLock(context);

        await db.SaveChangesAsync();
    }

    /// <summary>The seeded organization of that name, the first recorded, not merged away; null when there is none.</summary>
    private static async Task<Guid?> FindOrganizationAsync(AppDbContext db, Guid jurisdictionId, string name)
    {
        var names = DemoPlaces.NamesOf(name);
        return await db.Names.Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business
                                         && n.MergedIntoNameId == null && names.Contains(n.LastOrBusinessName))
            .OrderBy(n => n.RecordNumber)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync();
    }

    private static async Task<Guid?> FindNameAsync(AppDbContext db, Person person) =>
        await db.Names.Where(n => n.LastOrBusinessName == person.Last.ToUpper() || n.LastOrBusinessName == person.Last)
            .Where(n => n.FirstName == person.First.ToUpper() || n.FirstName == person.First)
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync();
}

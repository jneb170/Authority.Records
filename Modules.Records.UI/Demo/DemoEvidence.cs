using MediatR;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Property and evidence custody on the demo (roadmap 1.11 PR 3c, <c>Documents/specs/1.11-evidence-custody.md</c>, "How the demo
/// keeps working"), every person in it made up:
/// <list type="bullet">
/// <item>an evidence technician, Priya Holloway, a patrol officer, Marcus Feld, who witnesses, and the commander over the property
/// room, Renee Alvarado, who holds (accounts with no password: never signed in to, like the demo investigators and the records
/// clerk);</item>
/// <item>five items <see cref="DemoProperty"/> put on the seeded reports, taken in by the property detective, Dana
/// Whitfield, each with its chain recorded by the person whose act it is, through the same commands as anyone's: the
/// marijuana from Haggard Park submitted with a witness, witnessed, accepted into the drug vault, checked out to the crime
/// laboratory and checked back in; the duffel bag from the burglary submitted, accepted onto general shelving and moved to bulk
/// storage; the cash recovered from the 7-Eleven robbery (its recovered entry, not the stolen one) submitted with a witness,
/// witnessed and accepted into the currency safe; the ring of keys and the expired pepper spray from the welfare check submitted
/// and accepted onto general shelving. Each act is dated when it would have happened, before the seeding, so it is
/// an honest late entry with its reason (D8); nothing writes a recorded time by hand. The seeder runs as the system (D19), as
/// every seeding step does, so visibility narrows nothing it reads; permissions, the chain's rules and the save guard apply;</item>
/// <item>one completed inventory of the main property room by the technician (PR 6, D19), with one discrepancy: the duffel bag is
/// scanned on general shelving while the system has it in bulk storage. Counted once, when the seeded items are all the room holds
/// and are where their chains left them;</item>
/// <item>two disposition requests by the technician (PR 5b-2, D14 to D17), which meet the rules of the demo's state, Texas: the keys given back
/// to their owner, asked for, approved by the commander and carried out; and the destruction of the pepper spray its owner gave up, which waits
/// for an approval a visitor may give, since they touched none of it;</item>
/// <item>one hold placed (PR 4a, D11), the prosecutor's request to keep the duffel bag, by the commander, once: whoever lifts it is not
/// overruled by the next start. Every seeded item is also held by its records, as any agency's is while its report is open;</item>
/// <item>the demo agency's Supervisor role, which visitors hold, given every evidence permission the demo lets a visitor use
/// (<see cref="SupervisorGains"/>: custody too, in the demo only, the owner's answer to the spec's question 4), written to the
/// role's row as <see cref="DemoRelease"/> writes its own, since that row no longer follows new defaults. The separation rules
/// still stop a visitor approving what they touched.</item>
/// </list>
/// Runs until every item's chain is recorded and the room is counted; after that, nothing it seeded is touched again (an
/// administrator's change to the role stays), and an item someone else took in is never taken further. While a chain is unfinished, a start also gives the
/// Supervisor role its evidence permissions again, as
/// <see cref="DemoRelease"/> does while its own seeding is unfinished. An item's chain that is a step short (a start that failed part way) is finished by the next start; one someone
/// else has added to is left alone. The evidence module is on for visitors since its screens (PR 9, <see cref="DemoModules"/>), and
/// switched back on before the seeding steps, so a database that was not reset gets its evidence at its next start; only where
/// <c>Demo:DisabledModules</c> lists it is the module off while they run, and then the grants are written and the evidence waits,
/// with a warning.
/// </summary>
internal static class DemoEvidence
{
    internal sealed record Person(string Email, string FirstName, string LastName, string Role);

    internal static readonly Person Technician = new("evidence.tech@demo.authorityrecords.dev", "Priya", "Holloway", RoleNames.EvidenceTechnician);
    internal static readonly Person Witness = new("officer.feld@demo.authorityrecords.dev", "Marcus", "Feld", RoleNames.Officer);
    internal static readonly Person Commander = new("commander.alvarado@demo.authorityrecords.dev", "Renee", "Alvarado", RoleNames.Command);

    /// <summary>The submitter: the property detective <see cref="DemoCases"/> creates.</summary>
    private static string Submitter => DemoCases.PropertyDetective.Email;

    /// <summary>The evidence permissions the demo agency's Supervisor role holds (spec, "The visitor's role").</summary>
    internal static readonly string[] SupervisorGains =
    [
        Permissions.EvidenceRead, Permissions.EvidenceIntake, Permissions.EvidenceHold, Permissions.EvidenceApproveDisposition,
        Permissions.EvidenceCustody,
    ];

    /// <summary>Why each seeded act is a late entry (D8).</summary>
    internal const string LateEntryReason = "Demo data: recorded when the demo was set up.";

    /// <summary>Creates the evidence technician, the witnessing officer and the commander, each in their role, with the demo agency (idempotent).</summary>
    public static async Task EnsureStaffAsync(
        UserManager<ApplicationUser> userMgr, RoleManager<IdentityRole> roleMgr, AuthDbContext authDb, Guid jurisdictionId, Guid agencyId)
    {
        foreach (var person in new[] { Technician, Witness, Commander })
        {
            if (!await roleMgr.RoleExistsAsync(person.Role))
                await roleMgr.CreateAsync(new IdentityRole(person.Role));

            var user = await userMgr.FindByEmailAsync(person.Email);
            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = person.Email,
                    Email = person.Email,
                    EmailConfirmed = true,
                    FirstName = person.FirstName,
                    LastName = person.LastName,
                    IsActive = true,
                    JurisdictionId = jurisdictionId,
                    AgencyId = agencyId,
                };
                var created = await userMgr.CreateAsync(user); // no password: never signed in to
                if (!created.Succeeded)
                    throw new InvalidOperationException(
                        $"Could not create '{person.Email}': {string.Join("; ", created.Errors.Select(e => e.Description))}");
                user = (await userMgr.FindByEmailAsync(person.Email))!;
            }

            // Checked on every start, so an account whose role was not added (a start that failed part way) gets it.
            if (!await userMgr.IsInRoleAsync(user, person.Role))
            {
                var added = await userMgr.AddToRoleAsync(user, person.Role);
                if (!added.Succeeded)
                    throw new InvalidOperationException(
                        $"Could not put '{person.Email}' in {person.Role}: {string.Join("; ", added.Errors.Select(e => e.Description))}");
            }

            if (!await authDb.UserAgencies.AnyAsync(ua => ua.UserId == user.Id && ua.AgencyId == agencyId))
            {
                authDb.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agencyId));
                await authDb.SaveChangesAsync();
            }
        }
    }

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            var submitter = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(Submitter);
            var submitterId = submitter is null ? Guid.Empty : Guid.Parse(submitter.Id);
            var plans = await PlansAsync(db, agencyId, submitterId);
            if (plans.All(p => p.Next is null))
            {
                await ReturnSafelyAsync(sp, db, agencyId, submitterId, logger);
                await CountSafelyAsync(sp, db, agencyId, submitterId, logger);
                await HoldSafelyAsync(sp, db, agencyId, submitterId, logger);
                await ConcludeSafelyAsync(sp, db, agencyId, submitterId, logger);
                await AskToDestroySafelyAsync(sp, db, agencyId, submitterId, logger);
                return;
            }
            await DemoRelease.GrantSupervisorAsync(sp, db, jurisdictionId, agencyId, SupervisorGains);
            if (!sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Evidence))
            {
                logger.LogWarning(
                    "Demo dataset: the evidence module is switched off on this database, so the seeded evidence waits until it is on.");
                return;
            }

            await AsAsync(sp, Technician.Email, scope => scope.GetRequiredService<ISender>().Send(new SeedEvidenceDefaultsCommand()));
            var locations = await db.EvidenceStorageLocations.AsNoTracking()
                .Where(l => l.AgencyId == agencyId)
                .ToDictionaryAsync(l => l.Code, l => l.Id);
            var zone = sp.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(agencyId);
            var settings = await AgencySettings.ReadAsync(db, agencyId, CancellationToken.None);
            var witness = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(Witness.Email)
                ?? throw new InvalidOperationException("The demo's witnessing officer is missing.");
            var facts = new Facts(locations, zone, settings.State, Guid.Parse(witness.Id));
            // Each item on its own: one chain that fails (left a step short for the next start) does not stop the others.
            foreach (var plan in plans)
            {
                try
                {
                    await RecordAsync(sp, db, agencyId, plan, facts, logger);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Demo dataset: could not add the seeded evidence for {Item}.", plan.Label);
                }
            }
            await ReturnSafelyAsync(sp, db, agencyId, submitterId, logger);
            await CountSafelyAsync(sp, db, agencyId, submitterId, logger);
            await HoldSafelyAsync(sp, db, agencyId, submitterId, logger);
            await ConcludeSafelyAsync(sp, db, agencyId, submitterId, logger);
            await AskToDestroySafelyAsync(sp, db, agencyId, submitterId, logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded evidence.");
        }
    }

    // ---- The count of the property room (PR 6) ----

    /// <summary>The seeded items by their label: where each chain leaves its item, and where the count finds it.</summary>
    private static readonly IReadOnlyDictionary<string, (string PlacedIn, string ScannedIn)> Counted =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            [Marijuana] = ("MAIN-DRUG", "MAIN-DRUG"),
            [DuffelBag] = ("MAIN-BULK", "MAIN-GEN"), // the one discrepancy: moved in the system, still on the shelf
            ["the robbery cash"] = ("MAIN-CASH", "MAIN-CASH"),
            [Keys] = ("MAIN-GEN", "MAIN-GEN"), // counted only where its return failed
            [PepperSpray] = ("MAIN-GEN", "MAIN-GEN"),
        };

    /// <summary>
    /// The technician's inventory of the main property room, once: opened, each item scanned and completed through the same commands
    /// as anyone's, or taken up where a start that failed left it. Only while the seeded items are all the room holds and are where
    /// their chains left them, so a visitor's own evidence is never reported missing by it.
    /// </summary>
    private static async Task CountSafelyAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid submitterId, ILogger logger)
    {
        try
        {
            if (await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(Technician.Email) is not { } technician)
                return;
            var technicianId = Guid.Parse(technician.Id);
            var begun = await db.EvidenceInventories.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && c.OpenedByUserId == technicianId)
                .Select(c => new { c.Id, c.Status })
                .ToListAsync();
            if (begun.Any(c => c.Status != EvidenceInventoryStatus.Open) || !sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Evidence))
                return;

            var locations = await db.EvidenceStorageLocations.AsNoTracking().Where(l => l.AgencyId == agencyId)
                .ToDictionaryAsync(l => l.Code, l => new { l.Id, l.Path });
            if (!locations.TryGetValue("MAIN", out var room))
                return;
            var placed = await db.EvidenceItems.AsNoTracking()
                .Where(i => i.AgencyId == agencyId && i.LocationId != null
                    && db.EvidenceStorageLocations.Any(l => l.Id == i.LocationId && l.Path.StartsWith(room.Path)))
                .Select(i => new { i.Id, i.LocationId })
                .ToDictionaryAsync(i => i.Id, i => i.LocationId!.Value);
            // Every entry the reports have must have its item: a database seeded before an entry was added counts without it.
            var plans = (await PlansAsync(db, agencyId, submitterId)).Where(p => p.Entry.IncidentId != Guid.Empty).ToList();
            var items = plans.Where(p => p.Item is { Status: not EvidenceStatus.Disposed }).ToList();
            if (items.Count == 0 || plans.Any(p => p.Item is null) || placed.Count != items.Count || !items.All(p =>
                    locations.TryGetValue(Counted[p.Label].PlacedIn, out var at) && placed.TryGetValue(p.Item!.Id, out var isIn) && isIn == at.Id))
                return;

            var countId = begun.Count > 0 ? begun[0].Id : Guid.Empty;
            await AsAsync(sp, Technician.Email, async scope =>
            {
                var sender = scope.GetRequiredService<ISender>();
                if (countId == Guid.Empty)
                    countId = (await sender.Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, room.Id))).Id;
                foreach (var plan in items)
                    await sender.Send(new RecordInventoryScansCommand(countId, locations[Counted[plan.Label].ScannedIn].Id, [plan.Item!.TagNumber]));
                await sender.Send(new CompleteEvidenceInventoryCommand(countId));
            });
            logger.LogInformation("Demo dataset: counted the main property room, with one discrepancy.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not count the seeded evidence.");
        }
    }

    // ---- The hold (PR 4a) ----

    internal const string HoldNote = "Demo data: the district attorney's office asked us to keep this bag until the burglary is tried.";

    /// <summary>The prosecutor's request to keep the duffel bag, placed once by the commander, whatever became of it since.</summary>
    private static async Task HoldSafelyAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid submitterId, ILogger logger)
    {
        try
        {
            var bag = (await PlansAsync(db, agencyId, submitterId)).SingleOrDefault(p => p.Label == DuffelBag);
            // Only once its chain is recorded, and only on the item the seeder took in: never on one a visitor did.
            if (bag?.Item is not { } item || bag.Next is not null || item.SubmittedByUserId != submitterId || item.Status == EvidenceStatus.Disposed
                || await db.EvidenceHolds.AsNoTracking().AnyAsync(h => h.EvidenceItemId == item.Id && h.Note == HoldNote)
                || !sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Evidence))
                return;
            await AsAsync(sp, Commander.Email, scope => scope.GetRequiredService<ISender>()
                .Send(new PlaceEvidenceHoldCommand(EvidenceHoldReason.Prosecutor, item.Id, Note: HoldNote)));
            logger.LogInformation("Demo dataset: held {Item} ({Tag}) for the prosecutor.", bag.Label, item.TagNumber);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not hold the seeded evidence.");
        }
    }

    // ---- The concluded prosecution (PR 4b) ----

    internal const string ConclusionNote = "Demo data: pleaded no contest; the judgment became final the same day.";

    /// <summary>
    /// How the prosecution of the park arrest ended, recorded once by the commander: the marijuana is then under no hold, and is kept
    /// until its retention has run. Whatever was recorded on that arrest since stands.
    /// </summary>
    private static async Task ConcludeSafelyAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid submitterId, ILogger logger)
    {
        try
        {
            var drugs = (await PlansAsync(db, agencyId, submitterId)).SingleOrDefault(p => p.Label == Marijuana);
            // As with the hold: only on the item the seeder took in, and once its chain is recorded.
            if (drugs?.Item is not { } item || drugs.Next is not null || item.SubmittedByUserId != submitterId || item.Status == EvidenceStatus.Disposed
                || !sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Evidence))
                return;
            var arrests = await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => l.IncidentId == drugs.Entry.IncidentId).Select(l => l.ArrestId).ToListAsync();
            if (arrests.Count != 1
                || await db.EvidenceHoldReleases.AsNoTracking().AnyAsync(r => r.AgencyId == agencyId && r.OwnerId == arrests[0]))
                return;
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.UtcNow, sp.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(agencyId)));
            await AsAsync(sp, Commander.Email, scope => scope.GetRequiredService<ISender>().Send(new ReleaseDerivedHoldCommand(
                EvidenceHoldReleaseKind.ProsecutionConcluded, InvolvementOwnerTypes.Arrest, arrests[0], ConclusionNote,
                "County Court at Law No. 4", "DEMO-26-01874", today.AddDays(-2))));
            logger.LogInformation("Demo dataset: recorded the concluded prosecution behind {Item} ({Tag}).", drugs.Label, item.TagNumber);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not record the concluded prosecution of the seeded evidence.");
        }
    }

    // ---- The two disposition requests (PR 5b-2) ----

    internal const string ReturnReason = "Demo data: the owner described the keys and asked for them back.";
    internal const string DestroyReason = "Demo data: the owner gave the canister up to be destroyed.";

    /// <summary>
    /// The found keys given back to the owner their report names: asked for by the technician, approved by the commander and carried out by the
    /// technician, or taken up where a start that failed left it. Only while nobody else asked for the item.
    /// </summary>
    private static async Task ReturnSafelyAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid submitterId, ILogger logger)
    {
        try
        {
            if (await SeededInStorageAsync(sp, db, agencyId, submitterId, Keys) is not { } item)
                return;
            var asked = await RequestsForAsync(db, agencyId, item.Id);
            if (asked.Count > 1 || asked.Any(r => r.TermsVersion != 1 || r.Terms.Reason != ReturnReason || r.IsClosed))
                return;
            var requestId = asked.SingleOrDefault()?.Id ?? Guid.Empty;
            if (requestId == Guid.Empty)
                await AsAsync(sp, Technician.Email, async scope => requestId = (await scope.GetRequiredService<ISender>()
                    .Send(new RequestEvidenceDispositionCommand(EvidenceDispositionKind.ReturnToOwner, new EvidenceDispositionTerms(ReturnReason), [item.Id]))).Id);
            if (asked.SingleOrDefault()?.Decisions.Count is null or 0)
                await AsAsync(sp, Commander.Email, scope => scope.GetRequiredService<ISender>()
                    .Send(new DecideEvidenceDispositionCommand(requestId, 1, true, [item.Id])));
            await AsAsync(sp, Technician.Email, scope => scope.GetRequiredService<ISender>().Send(new CarryOutEvidenceDispositionCommand(
                requestId, 1, [item.Id], Attestations: [EvidenceAttestation.StolenCheckMade], Identification: EvidenceIdentification.DriverLicense)));
            logger.LogInformation("Demo dataset: gave {Item} ({Tag}) back to their owner.", Keys, item.TagNumber);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not give the seeded evidence back to its owner.");
        }
    }

    /// <summary>The technician's request to destroy the pepper spray, once: it waits for an approval, and nobody signs off what was never evidence.</summary>
    private static async Task AskToDestroySafelyAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid submitterId, ILogger logger)
    {
        try
        {
            if (await SeededInStorageAsync(sp, db, agencyId, submitterId, PepperSpray) is not { } item
                || (await RequestsForAsync(db, agencyId, item.Id)).Count > 0)
                return;
            await AsAsync(sp, Technician.Email, scope => scope.GetRequiredService<ISender>().Send(new RequestEvidenceDispositionCommand(
                EvidenceDispositionKind.Destroy, new EvidenceDispositionTerms(DestroyReason, DestructionMethodCode: "Incineration"), [item.Id])));
            logger.LogInformation("Demo dataset: asked to destroy {Item} ({Tag}).", PepperSpray, item.TagNumber);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not ask for the destruction of the seeded evidence.");
        }
    }

    /// <summary>The item the seeder took in under <paramref name="label"/>, once its chain is recorded and while it is in storage; else null.</summary>
    private static async Task<EvidenceItem?> SeededInStorageAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid submitterId, string label) =>
        (await PlansAsync(db, agencyId, submitterId)).SingleOrDefault(p => p.Label == label) is { Next: null, Item: { Status: EvidenceStatus.InStorage } item }
        && item.SubmittedByUserId == submitterId && sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Evidence)
            ? item : null;

    private static Task<List<EvidenceDispositionRequest>> RequestsForAsync(AppDbContext db, Guid agencyId, Guid itemId) =>
        db.EvidenceDispositionRequests.AsNoTracking().Include(r => r.TermsVersions).Include(r => r.Decisions)
            .Where(r => r.AgencyId == agencyId && r.Items.Any(i => i.EvidenceItemId == itemId)).ToListAsync();

    // ---- The items and their chains ----

    private const string DuffelBag = "the duffel bag";
    private const string Marijuana = "the marijuana";
    private const string Keys = "the found keys";
    private const string PepperSpray = "the pepper spray";

    /// <summary>What every act needs: the agency's storage locations by code, its time zone and state, and the witness's id.</summary>
    private sealed record Facts(IReadOnlyDictionary<string, Guid> Locations, TimeZoneInfo Zone, StateProfile State, Guid WitnessId);

    /// <summary>
    /// One act of a chain: its kind, the seeded person whose act it is, how long before the seeding it happened, and the request
    /// that records it (given the item, null before intake; its occurred time; and the agency's facts).
    /// </summary>
    private sealed record Step(EvidenceCustodyKind Kind, string By, TimeSpan Ago, Func<StepInput, IBaseRequest> Request);

    private sealed record StepInput(EvidenceItem? Item, Entry Entry, DateTime OccurredAtUtc, Facts Facts);

    /// <summary>A seeded report's property entry: the report, the entry and its property item.</summary>
    private sealed record Entry(Guid IncidentId, Guid EntryId, Guid PropertyItemId);

    /// <summary>An item to seed: its entry, its chain, and the step its item is at (null: done, or not ours to finish).</summary>
    private sealed record Plan(string Label, Entry Entry, IReadOnlyList<Step> Steps, EvidenceItem? Item, int? Next);

    private static TimeSpan Days(double d) => TimeSpan.FromDays(d);
    private static TimeSpan Hours(double h) => TimeSpan.FromHours(h);

    /// <summary>
    /// The items, as <see cref="DemoProperty"/> seeds them on their incidents (<see cref="DemoDataset"/>: the park 20 days and
    /// 6 hours before the seeding, the welfare check 15 days and 2 hours, the burglary 6 days and 3 hours, the robbery 7 hours), each act
    /// after the last.
    /// </summary>
    private static IEnumerable<(string Label, string IncidentNum, string RoleValue, string DescriptionCode, Step[] Steps)> Chains() =>
    [
        (Marijuana, "26-004102", "6", "10",
        [
            new(EvidenceCustodyKind.Submitted, Submitter, Days(20) + Hours(4), s => Intake(s, EvidenceCategories.Drugs,
                new EvidenceValuesInput(1, "TamperEvidentBag", "S-041021", GrossWeight: 18.4m, WeightUnit: "g"), witness: true)),
            new(EvidenceCustodyKind.WitnessConfirmed, Witness.Email, Days(20) + Hours(3.9), Confirm),
            new(EvidenceCustodyKind.Accepted, Technician.Email, Days(19) + Hours(14), s => Act(s, EvidenceCustodyKind.Accepted) with
            {
                LocationId = s.Facts.Locations["MAIN-DRUG"], SealIntact = true,
            }),
            new(EvidenceCustodyKind.CheckedOut, Technician.Email, Days(15) + Hours(13), s => Act(s, EvidenceCustodyKind.CheckedOut) with
            {
                Party = new EvidenceOutsidePartyInput("CrimeLaboratory", "T. Brennan, analyst"),
                PurposeCode = "LaboratoryAnalysis",
                DueOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(s.OccurredAtUtc, s.Facts.Zone)).AddDays(30),
                ExternalReference = "LAB-26-0193",
            }),
            new(EvidenceCustodyKind.CheckedIn, Technician.Email, Days(3) + Hours(15), s => Act(s, EvidenceCustodyKind.CheckedIn) with
            {
                LocationId = s.Facts.Locations["MAIN-DRUG"], SealIntact = true,
            }),
        ]),
        (DuffelBag, "26-004512", "EVIDENCE", "25",
        [
            new(EvidenceCustodyKind.Submitted, Submitter, Days(4) + Hours(22), s => Intake(s, EvidenceCategories.GeneralEvidence,
                new EvidenceValuesInput(1, "TaggedLooseItem"), witness: false)),
            new(EvidenceCustodyKind.Accepted, Technician.Email, Days(4) + Hours(6), s => Act(s, EvidenceCustodyKind.Accepted) with
            {
                LocationId = s.Facts.Locations["MAIN-GEN"], SealIntact = true,
            }),
            new(EvidenceCustodyKind.Moved, Technician.Email, Days(1) + Hours(17), s => Act(s, EvidenceCustodyKind.Moved) with
            {
                LocationId = s.Facts.Locations["MAIN-BULK"],
            }),
        ]),
        ("the robbery cash", "26-004588", "5", "20",
        [
            new(EvidenceCustodyKind.Submitted, Submitter, Hours(5), s => Intake(s, EvidenceCategories.Currency,
                new EvidenceValuesInput(1, "TamperEvidentBag", "S-041907", CurrencyAmount: 180.00m), witness: true)),
            new(EvidenceCustodyKind.WitnessConfirmed, Witness.Email, Hours(4.9), Confirm),
            new(EvidenceCustodyKind.Accepted, Technician.Email, Hours(2), s => Act(s, EvidenceCustodyKind.Accepted) with
            {
                LocationId = s.Facts.Locations["MAIN-CASH"], SealIntact = true,
            }),
        ]),
        (Keys, "26-004298", "FOUND", "77", HandedOver(EvidenceCustodyReason.FoundProperty)),
        (PepperSpray, "26-004298", "SAFEKEEPING", "77", HandedOver(EvidenceCustodyReason.ForDestruction)),
    ];

    /// <summary>What the resident of the welfare check handed over: put onto general shelving the same evening.</summary>
    private static Step[] HandedOver(EvidenceCustodyReason reason) =>
    [
        new(EvidenceCustodyKind.Submitted, Submitter, Days(14) + Hours(23), s => Intake(s, EvidenceCategories.GeneralEvidence,
            new EvidenceValuesInput(1, "TaggedLooseItem"), witness: false, reason)),
        new(EvidenceCustodyKind.Accepted, Technician.Email, Days(14) + Hours(20), s => Act(s, EvidenceCustodyKind.Accepted) with
        {
            LocationId = s.Facts.Locations["MAIN-GEN"], SealIntact = true,
        }),
    ];

    private static TakeEvidenceInCommand Intake(StepInput s, string category, EvidenceValuesInput values, bool witness,
        EvidenceCustodyReason reason = EvidenceCustodyReason.Evidence) =>
        new(InvolvementOwnerTypes.Incident, s.Entry.IncidentId, s.Entry.EntryId, reason, category, values,
            DropOffLocationId: s.Facts.Locations["MAIN-DROP"],
            WitnessUserId: witness ? s.Facts.WitnessId : null,
            // The cash is recorded stolen on the robbery report: a state that records it (Texas) asks whether it came from a pawnshop.
            IsFromPawnshop: s.Facts.State.RecordsEvidencePawnshopFlag && category == EvidenceCategories.Currency ? false : null,
            OccurredAtUtc: s.OccurredAtUtc, Reason: LateEntryReason);

    private static IBaseRequest Confirm(StepInput s) =>
        new ConfirmEvidenceActCommand(s.Item!.Id, s.Item.PendingWitnessEventId ?? Guid.Empty, s.OccurredAtUtc, LateEntryReason);

    private static RecordCustodyEventsCommand Act(StepInput s, EvidenceCustodyKind kind) =>
        new(kind, ItemIds: [s.Item!.Id], OccurredAtUtc: s.OccurredAtUtc, Reason: LateEntryReason);

    /// <summary>
    /// Each item's plan: its entry on the seeded report, its item (the agency's latest of that property item) and the next
    /// step its chain is at. A chain that is not the plan's so far is left alone; a missing entry has nothing to seed.
    /// </summary>
    private static async Task<List<Plan>> PlansAsync(AppDbContext db, Guid agencyId, Guid submitterId)
    {
        var plans = new List<Plan>();
        foreach (var (label, incidentNum, roleValue, descriptionCode, steps) in Chains())
        {
            var entry = await (
                    from incident in db.Incidents.AsNoTracking()
                    where incident.AgencyId == agencyId && incident.IncidentNum == incidentNum
                    join p in db.PropertyInvolvements.AsNoTracking() on incident.Id equals p.OwnerId
                    where p.OwnerType == InvolvementOwnerTypes.Incident
                    join role in db.PicklistItems.AsNoTracking() on p.RoleId equals role.Id
                    where role.Value == roleValue
                    join item in db.PropertyItems.AsNoTracking() on p.PropertyItemId equals item.Id
                    where item.PropertyDescriptionCode == descriptionCode
                    orderby p.ItemNumber
                    select new Entry(incident.Id, p.Id, p.PropertyItemId))
                .FirstOrDefaultAsync();
            if (entry is null)
            {
                plans.Add(new Plan(label, new Entry(Guid.Empty, Guid.Empty, Guid.Empty), steps, null, null));
                continue;
            }

            // Its latest item, disposed of or not: one a later step took further (a seeded return, PR 5b-2) is left as it is, never
            // taken in again.
            var held = await db.EvidenceItems.AsNoTracking()
                .Where(i => i.AgencyId == agencyId && i.PropertyItemId == entry.PropertyItemId)
                .OrderByDescending(i => i.SubmittedAtUtc).ThenByDescending(i => i.TagNumber)
                .FirstOrDefaultAsync();
            var kinds = held is null
                ? []
                : await db.EvidenceCustodyEvents.AsNoTracking().Where(e => e.EvidenceItemId == held.Id)
                    .OrderBy(e => e.Sequence).Select(e => e.Kind).ToListAsync();
            // Ours to finish: none yet, or one the seeded detective took in whose chain is the plan's so far (an item someone else
            // took in is theirs, whatever its chain).
            var ours = (held is null || held.SubmittedByUserId == submitterId)
                       && kinds.Count < steps.Length && kinds.SequenceEqual(steps.Take(kinds.Count).Select(s => s.Kind));
            plans.Add(new Plan(label, entry, steps, held, ours ? kinds.Count : null));
        }
        return plans;
    }

    /// <summary>Records the plan's remaining steps, each as its person, reading the item back after each.</summary>
    private static async Task RecordAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Plan plan, Facts facts, ILogger logger)
    {
        if (plan.Next is not { } next)
            return;
        var item = plan.Item;
        var now = DateTime.UtcNow;
        for (var i = next; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var input = new StepInput(item, plan.Entry, now - step.Ago, facts);
            await AsAsync(sp, step.By, scope => scope.GetRequiredService<ISender>().Send(step.Request(input)));
            item = await db.EvidenceItems.AsNoTracking()
                .Where(x => x.AgencyId == agencyId && x.PropertyItemId == plan.Entry.PropertyItemId && x.Status != EvidenceStatus.Disposed)
                .SingleAsync(); // the one active item of the property item (a filtered unique index)
        }
        logger.LogInformation("Demo dataset: recorded the chain of custody of {Item} ({Tag}).", plan.Label, item!.TagNumber);
    }

    /// <summary>Runs <paramref name="work"/> in a scope signed in as the seeded account <paramref name="email"/>.</summary>
    private static async Task AsAsync(IServiceProvider sp, string email, Func<IServiceProvider, Task> work)
    {
        var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userMgr.FindByEmailAsync(email)
            ?? throw new InvalidOperationException($"The demo account {email} is missing.");
        await using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user);
        if (scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>() is not IHostEnvironmentAuthenticationStateProvider hostAuth)
            throw new InvalidOperationException("The authentication state provider does not accept a host-set user.");
        hostAuth.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        await work(scope.ServiceProvider);
    }
}
